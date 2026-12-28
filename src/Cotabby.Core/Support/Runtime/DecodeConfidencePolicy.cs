using System.Buffers;
using System.Text;

namespace Cotabby.Core.Support;

/// <summary>
/// Log-probability thresholds used during local constrained decoding to suppress blind first-token
/// guesses and stop a continuation early once the model becomes uncertain.
/// </summary>
public readonly record struct DecodeConfidenceThresholds(
    float? MinFirstTokenLogProb,
    float? MinHealingTokenLogProb,
    float? MinContinueLogProb)
{
    public static DecodeConfidenceThresholds Disabled => default;

    /// <summary>
    /// Defaults tuned for small base models (350M-2B):
    /// <list type="bullet">
    /// <item>First word-start token: -1.6 (~20% probability) suppresses blind guesses while keeping suggestions responsive.</item>
    /// <item>Mid-word healed token: -1.6 (~20% conditional probability among tokens matching the typed prefix).</item>
    /// <item>Continuation past a completed word: -1.8 (~16.5% probability) stops before uncertain trailing words, cutting both noise and decode time.</item>
    /// </list>
    /// </summary>
    public static DecodeConfidenceThresholds Default => new(
        MinFirstTokenLogProb: -1.6f,
        MinHealingTokenLogProb: -1.6f,
        MinContinueLogProb: -1.8f);

    public bool IsEnabled =>
        MinFirstTokenLogProb.HasValue
        || MinHealingTokenLogProb.HasValue
        || MinContinueLogProb.HasValue;
}

/// <summary>Decision for a single candidate token during constrained decoding.</summary>
public enum DecodeConfidenceVerdict
{
    Accept,
    RejectFirstToken,
    StopContinuation,
}

/// <summary>
/// Pure log-probability calculation and confidence gating policy for local decoding.
/// </summary>
public static class DecodeConfidencePolicy
{
    /// <summary>
    /// Logit margin below the maximum below which exp(logit - max) is negligible (&lt; 1.4e-11).
    /// Skipping those terms avoids calling Exp on ~98% of a large vocabulary while keeping the
    /// log-probability accurate to better than 1e-5.
    /// </summary>
    private const float ExpCutoff = -25f;

    /// <summary>
    /// Log-probability of <paramref name="chosenIndex"/> under the softmax over <paramref name="logits"/>.
    /// Returns <see cref="float.NegativeInfinity"/> if the index or logits are invalid.
    /// </summary>
    public static float TokenLogProb(ReadOnlySpan<float> logits, int chosenIndex)
    {
        if ((uint)chosenIndex >= (uint)logits.Length) return float.NegativeInfinity;
        float chosen = logits[chosenIndex];
        if (!float.IsFinite(chosen)) return float.NegativeInfinity;

        float max = float.NegativeInfinity;
        for (int i = 0; i < logits.Length; i++)
        {
            float v = logits[i];
            if (v > max) max = v;
        }
        if (!float.IsFinite(max)) return float.NegativeInfinity;

        double sumExp = 0.0;
        for (int i = 0; i < logits.Length; i++)
        {
            float diff = logits[i] - max;
            if (diff > ExpCutoff) sumExp += Math.Exp(diff);
        }
        if (sumExp <= 0.0 || !double.IsFinite(sumExp)) return float.NegativeInfinity;

        return (float)((chosen - max) - Math.Log(sumExp));
    }

    /// <summary>
    /// Conditional log-probability of <paramref name="chosenLogit"/> over a subset of candidate
    /// logits (for example, vocabulary tokens that match a healed word prefix).
    /// </summary>
    public static float ConditionalLogProb(ReadOnlySpan<float> candidateLogits, float chosenLogit)
    {
        if (candidateLogits.Length == 0 || !float.IsFinite(chosenLogit)) return float.NegativeInfinity;

        float max = float.NegativeInfinity;
        for (int i = 0; i < candidateLogits.Length; i++)
        {
            float v = candidateLogits[i];
            if (v > max) max = v;
        }
        if (!float.IsFinite(max)) return float.NegativeInfinity;

        double sumExp = 0.0;
        for (int i = 0; i < candidateLogits.Length; i++)
        {
            float diff = candidateLogits[i] - max;
            if (diff > ExpCutoff) sumExp += Math.Exp(diff);
        }
        if (sumExp <= 0.0 || !double.IsFinite(sumExp)) return float.NegativeInfinity;

        return (float)((chosenLogit - max) - Math.Log(sumExp));
    }

    /// <summary>
    /// Decides whether to emit a candidate token with <paramref name="logProb"/>.
    /// </summary>
    /// <param name="accumulatedText">Visible text already accepted before this token.</param>
    /// <param name="candidatePiece">UTF-8 bytes of the visible text this token would add.</param>
    /// <param name="logProb">Log-probability of the chosen token (conditional over healing matches when <paramref name="wasHealing"/> is true).</param>
    /// <param name="wasHealing">True when this token came from mid-word token healing.</param>
    /// <param name="thresholds">Configured log-probability cutoffs.</param>
    public static DecodeConfidenceVerdict Evaluate(
        string accumulatedText,
        ReadOnlySpan<byte> candidatePiece,
        float logProb,
        bool wasHealing,
        DecodeConfidenceThresholds thresholds)
    {
        if (!thresholds.IsEnabled) return DecodeConfidenceVerdict.Accept;

        // Until non-whitespace content appears, gate against the first-token threshold.
        // A leading space token after a finished word passes so the first actual word is gated.
        if (string.IsNullOrWhiteSpace(accumulatedText))
        {
            if (IsAsciiWhitespaceOnly(candidatePiece)) return DecodeConfidenceVerdict.Accept;

            float? threshold = wasHealing ? thresholds.MinHealingTokenLogProb : thresholds.MinFirstTokenLogProb;
            return threshold.HasValue && logProb < threshold.Value
                ? DecodeConfidenceVerdict.RejectFirstToken
                : DecodeConfidenceVerdict.Accept;
        }

        if (!thresholds.MinContinueLogProb.HasValue) return DecodeConfidenceVerdict.Accept;

        // Let an already-started word in a space-delimited script finish rather than chopping it
        // mid-subword; the confidence gate fires again at the next word boundary.
        if (IsMidWordContinuation(accumulatedText, candidatePiece))
        {
            return DecodeConfidenceVerdict.Accept;
        }

        return logProb < thresholds.MinContinueLogProb.Value
            ? DecodeConfidenceVerdict.StopContinuation
            : DecodeConfidenceVerdict.Accept;
    }

    /// <summary>
    /// True when <paramref name="accumulatedText"/> ends with a word-forming character in a
    /// space-delimited script and <paramref name="nextPiece"/> continues it without leading
    /// whitespace or punctuation.
    /// </summary>
    public static bool IsMidWordContinuation(string accumulatedText, ReadOnlySpan<byte> nextPiece)
    {
        if (accumulatedText.Length == 0 || nextPiece.Length == 0) return false;

        byte first = nextPiece[0];
        if (first < 0x80)
        {
            return IsAsciiWordByte(first) && IsSpaceDelimitedWordRune(LastRune(accumulatedText));
        }

        if (Rune.DecodeFromUtf8(nextPiece, out var nextRune, out _) != OperationStatus.Done)
        {
            return false;
        }
        return IsSpaceDelimitedWordRune(nextRune) && IsSpaceDelimitedWordRune(LastRune(accumulatedText));
    }

    private static bool IsAsciiWhitespaceOnly(ReadOnlySpan<byte> piece)
    {
        if (piece.Length == 0) return true;
        foreach (byte b in piece)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return false;
        }
        return true;
    }

    private static bool IsAsciiWordByte(byte b) =>
        (b >= (byte)'a' && b <= (byte)'z')
        || (b >= (byte)'A' && b <= (byte)'Z')
        || (b >= (byte)'0' && b <= (byte)'9')
        || b == (byte)'_'
        || b == (byte)'\'';

    private static Rune LastRune(string text)
    {
        int i = text.Length - 1;
        if (i > 0 && char.IsLowSurrogate(text[i]) && char.IsHighSurrogate(text[i - 1]))
        {
            return new Rune(text[i - 1], text[i]);
        }
        return new Rune(text[i]);
    }

    private static bool IsSpaceDelimitedWordRune(Rune rune)
    {
        int v = rune.Value;
        // Scripts without inter-word spaces have clean boundaries at every token.
        if ((v >= 0x3040 && v <= 0x30FF)
            || (v >= 0x3400 && v <= 0x9FFF)
            || (v >= 0xAC00 && v <= 0xD7AF)
            || (v >= 0x0E00 && v <= 0x0EFF)
            || (v >= 0x1000 && v <= 0x109F)
            || (v >= 0x1780 && v <= 0x17FF)
            || (v >= 0xF900 && v <= 0xFAFF)
            || (v >= 0x20000 && v <= 0x2FA1F))
        {
            return false;
        }
        return Rune.IsLetterOrDigit(rune) || v == '_' || v == '\'' || v == '\u2019';
    }
}
