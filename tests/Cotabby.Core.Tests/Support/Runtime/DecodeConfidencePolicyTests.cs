using System.Text;
using Cotabby.Core.Support;

namespace Cotabby.Core.Tests;

public class DecodeConfidencePolicyTests
{
    [Fact]
    public void TokenLogProb_MatchesExactSoftmax()
    {
        // Two equal logits -> probability 0.5 -> logprob = -ln(2)
        float[] equal = [4.0f, 4.0f];
        Assert.InRange(DecodeConfidencePolicy.TokenLogProb(equal, 0), -MathF.Log(2f) - 1e-5f, -MathF.Log(2f) + 1e-5f);

        // Dominant logit -> probability ~1.0 -> logprob ~0.0
        float[] dominant = [100.0f, 0.0f, -50.0f];
        Assert.InRange(DecodeConfidencePolicy.TokenLogProb(dominant, 0), -1e-5f, 0f);

        // Extreme negative logits far below max are skipped without changing the result.
        float[] withNoise = [10.0f, 10.0f, -100.0f, -200.0f];
        Assert.InRange(DecodeConfidencePolicy.TokenLogProb(withNoise, 1), -MathF.Log(2f) - 1e-5f, -MathF.Log(2f) + 1e-5f);
    }

    [Fact]
    public void TokenLogProb_HandlesInvalidInput()
    {
        Assert.Equal(float.NegativeInfinity, DecodeConfidencePolicy.TokenLogProb([], 0));
        Assert.Equal(float.NegativeInfinity, DecodeConfidencePolicy.TokenLogProb([1.0f], 3));
        Assert.Equal(float.NegativeInfinity, DecodeConfidencePolicy.TokenLogProb([float.NaN, 1.0f], 0));
    }

    [Fact]
    public void ConditionalLogProb_NormalizesOnlyOverCandidates()
    {
        // Single matching candidate -> 100% conditional probability -> 0.0
        Assert.InRange(DecodeConfidencePolicy.ConditionalLogProb([-5.0f], -5.0f), -1e-5f, 0f);

        // Four equal candidates -> probability 0.25 -> -ln(4)
        float[] candidates = [2.0f, 2.0f, 2.0f, 2.0f];
        Assert.InRange(
            DecodeConfidencePolicy.ConditionalLogProb(candidates, 2.0f),
            -MathF.Log(4f) - 1e-5f,
            -MathF.Log(4f) + 1e-5f);
    }

    [Fact]
    public void DisabledThresholds_AlwaysAccept()
    {
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate("", " hello"u8, -10f, false, DecodeConfidenceThresholds.Disabled));
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate("hello", " world"u8, -10f, false, DecodeConfidenceThresholds.Disabled));
    }

    [Fact]
    public void FirstToken_RejectsBelowThreshold_AcceptsAtOrAbove()
    {
        var thresholds = new DecodeConfidenceThresholds(-1.5f, -1.2f, -1.8f);

        Assert.Equal(
            DecodeConfidenceVerdict.RejectFirstToken,
            DecodeConfidencePolicy.Evaluate("", " maybe"u8, -1.51f, wasHealing: false, thresholds));
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate("", " maybe"u8, -1.50f, wasHealing: false, thresholds));

        // Healing uses its own threshold.
        Assert.Equal(
            DecodeConfidenceVerdict.RejectFirstToken,
            DecodeConfidencePolicy.Evaluate("", "nment"u8, -1.21f, wasHealing: true, thresholds));
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate("", "nment"u8, -1.20f, wasHealing: true, thresholds));
    }

    [Fact]
    public void LeadingSpacePasses_ThenFirstContentWordIsGatedAsFirstToken()
    {
        var thresholds = new DecodeConfidenceThresholds(-1.5f, -1.5f, -2.5f);

        // Lone space passes even if below threshold so the actual word is judged.
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate("", " "u8, -2.0f, wasHealing: false, thresholds));

        // After only whitespace has accumulated, the first word still uses MinFirstTokenLogProb (-1.5),
        // not MinContinueLogProb (-2.5).
        Assert.Equal(
            DecodeConfidenceVerdict.RejectFirstToken,
            DecodeConfidencePolicy.Evaluate(" ", "zebra"u8, -2.0f, wasHealing: false, thresholds));
    }

    [Fact]
    public void Continuation_StopsAtWordBoundary_ButFinishesMidWordSubword()
    {
        var thresholds = new DecodeConfidenceThresholds(-1.5f, -1.5f, -1.8f);

        // Word boundary (leading space): low confidence stops early.
        Assert.Equal(
            DecodeConfidenceVerdict.StopContinuation,
            DecodeConfidencePolicy.Evaluate("tomorrow", " morning"u8, -2.1f, wasHealing: false, thresholds));

        // Word boundary (punctuation): low confidence stops early.
        Assert.Equal(
            DecodeConfidenceVerdict.StopContinuation,
            DecodeConfidencePolicy.Evaluate("tomorrow", ","u8, -2.1f, wasHealing: false, thresholds));

        // Mid-word subword continuation in Latin script: allowed to finish the word.
        Assert.Equal(
            DecodeConfidenceVerdict.Accept,
            DecodeConfidencePolicy.Evaluate(" implem", "entation"u8, -2.1f, wasHealing: false, thresholds));

        // Non-space-delimited script (CJK): stops cleanly without needing a space.
        Assert.Equal(
            DecodeConfidenceVerdict.StopContinuation,
            DecodeConfidencePolicy.Evaluate("今日", Encoding.UTF8.GetBytes("は"), -2.1f, wasHealing: false, thresholds));
    }
}
