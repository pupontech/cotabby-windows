using System.Globalization;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>One fix that needed the surrounding words.</summary>
/// <param name="Text">The corrected word, with the outer punctuation it was typed with.</param>
/// <param name="ReplacesPrevious">True when it corrects the word before the committed one.</param>
internal readonly record struct ContextFix(string Text, bool ReplacesPrevious, string Reason, double Zipf);

/// <summary>
/// Retype's sentence-context rules, ported from v0.3.9 (<c>suggest_context_typo</c> in
/// <c>detector_space_ctx.rs</c> and the context fallbacks in <c>detector_typo.rs</c>). They read the
/// words before the committed one, and can also correct the word before it once the committed word
/// shows what was meant ("where ware you").
/// Rules that need key timing, spacing or abbreviation punctuation are not ported.
/// </summary>
internal static class ContextTypoStages
{
    private const string NonProseChars = "0123456789_@=+*&|$#%^~\\<>";
    private const string ClausePunctuation = ".!?;:,";
    private const string SentencePunctuation = ".!?;:";
    private const int MaxWordLength = 24;

    /// <summary>
    /// How much better a neighbour must fit before an uncommon real word is replaced. Retype uses
    /// 5.5, which also rewrites correct words ("rook" to "room", "trough" to "through").
    /// </summary>
    private const double UncommonWordMinGain = 10.0;

    /// <summary>Endings after which an apostrophe-s is not simply a possessive slip.</summary>
    private static readonly string[] NonPossessiveEndings = ["ss", "us", "is", "os", "as", "xs", "zs", "chs", "shs"];

    private static readonly HashSet<string> SingularDeterminers =
        new(["this", "a", "an", "each", "every", "one", "another"], StringComparer.Ordinal);

    /// <summary>Runs the curated two-word rules, which need no model.</summary>
    /// <param name="previousText">The word one space before the committed one.</param>
    /// <param name="wordText">The committed word.</param>
    public static ContextFix? TryPhraseFix(string layout, string previousText, string wordText, TypoEngine engine)
    {
        if (!TryReadPair(layout, previousText, wordText, out var previous, out var word, out _)) return null;
        return layout == "us" ? Curated(previous, word, engine) : CuratedHebrew(previous, word, engine);
    }

    /// <summary>
    /// Asks the sentence model about the committed word, then about the word before it. Returns
    /// null when the sentence does not settle anything.
    /// </summary>
    /// <param name="earlier">The words before <paramref name="previousText"/>, oldest first.</param>
    /// <param name="previousText">The word one space before the committed one.</param>
    /// <param name="wordText">The committed word.</param>
    /// <param name="otherLayoutZipf">How common the same keys are on the other keyboard layout.</param>
    public static ContextFix? TryFix(
        string layout, IReadOnlyList<string> earlier, string previousText, string wordText,
        double otherLayoutZipf, TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        if (!TryReadPair(layout, previousText, wordText, out var previous, out var word, out bool previousIsNumber)) return null;
        if (!word.IsClean || (!previous.IsClean && !previousIsNumber)) return null;
        var context = Clean(earlier, layout);
        var fix = UnknownWord(layout, context, previous, word, previousIsNumber, otherLayoutZipf, engine, contextLm);
        if (fix is not null) return fix;

        // The remaining rules rewrite the previous word, so it must be plain lowercase prose.
        if (!previous.IsClean || !previous.IsBare || word.Lead.Length > 0) return null;
        if (layout == "us" && !(previous.IsLower && word.IsLower)) return null;
        bool followsCleanWord = earlier.Count == 0 || new Token(earlier[^1], layout).IsPlainWord;
        var pick = ContextWordResolver.ResolvePrevious(
            layout, context, followsCleanWord, previous.Low, word.Low, engine, contextLm);
        return pick is { } found
            ? new ContextFix(found.Target, true, Reason("before", found), found.Zipf)
            : null;
    }

    /// <summary>
    /// A real or rare word that does not fit the sentence where a one-edit neighbour clearly does
    /// ("i'd like tot"). Runs only on words the single-word rules left alone.
    /// </summary>
    public static DeterministicTypoStages.Fix? TryRealWordFix(
        string layout, string low, double curZipf, IReadOnlyList<string> preceding, TypoEngine engine,
        ContextGruLanguageModel contextLm)
    {
        if (preceding.Count == 0 || low.Length < 3 || curZipf >= 5.2) return null;
        bool rare = curZipf <= 2.0;
        if (layout == "us")
        {
            bool rareAttested = rare && curZipf > 0.0
                && !TypoFeatureExtractor.IsValidMorphForm(low, layout, engine.Index.WordToZipf);
            if (!rareAttested && curZipf < 3.05) return null;
        }
        else if (curZipf < 2.0)
        {
            return null;
        }

        bool shortReal = !rare && low.Length == 3;
        double minZipfLead = curZipf >= 3.5 || rare || shortReal ? 2.5 : 1.8;
        var (minGain, minLogProb) = shortReal ? (10.0, -3.0)
            : curZipf >= 3.5 ? (11.0, -5.0)
            : rare ? (7.5, -8.0)
            : (UncommonWordMinGain, -7.5);
        var candidates = engine.RetrieveAndAlign(low, 8).Where(c =>
            c.Align.DlOps == 1 && c.Align.Cost <= 0.90 && c.Zipf >= curZipf + minZipfLead
            && (!rare || (c.Align.SubAdj == 0 && c.Align.SubFar == 0 && c.Zipf >= 5.0))
            && !TypoFeatureExtractor.IsUsUkSpellingTwin(low, c.Word)).ToList();
        if (candidates.Count == 0) return null;

        double[] scores = contextLm.ScoreCandidates(preceding, [low, .. candidates.Select(c => c.Word)]);
        int best = 1;
        for (int i = 2; i < scores.Length; i++) if (scores[i] > scores[best]) best = i;
        double second = scores.Where((_, i) => i > 0 && i != best).DefaultIfEmpty(-30.0).Max();
        double gain = scores[best] - scores[0];
        if (gain < minGain || scores[best] < minLogProb || (rare && scores[best] - second < 3.0)) return null;
        var target = candidates[best - 1];
        if (rare && engine.CharLm.MeanLogProb(target.Word) - engine.CharLm.MeanLogProb(low) < 0.15) return null;
        return Fix(target.Word, target.Zipf, "real-word", scores[best], gain);
    }

    /// <summary>Accepts the typo model's best candidate at a lower score when the sentence supports it.</summary>
    public static DeterministicTypoStages.Fix? TryBorderlineFix(
        string layout, string low, double curZipf, IReadOnlyList<string> preceding, TypoEngine engine,
        ContextGruLanguageModel contextLm)
    {
        if (preceding.Count == 0 || curZipf != 0.0 || low.Length < 4) return null;
        if (engine.Predict(low, curZipf) is not { } pred || pred.Target == low) return null;
        if (pred.Prob < 0.45 || pred.Align.Cost > 1.2) return null;
        if (TypoFeatureExtractor.IsUsUkSpellingTwin(low, pred.Target)) return null;
        var wordToZipf = engine.Index.WordToZipf;
        if (pred.Prob < 0.985 && TypoFeatureExtractor.IsValidMorphForm(low, layout, wordToZipf)) return null;
        if (pred.Prob < 0.98 && TypoFeatureExtractor.BestMissingSpaceSplitZipf(low, wordToZipf) >= 4.4) return null;
        double[] scores = contextLm.ScoreCandidates(preceding, [low, pred.Target]);
        double gain = scores[1] - scores[0];
        return gain >= 3.5 && scores[1] >= -10.5
            ? Fix(pred.Target, pred.TargetZipf, "borderline", scores[1], gain)
            : null;
    }

    /// <summary>False when either word is empty, very long, or holds characters prose does not.</summary>
    private static bool TryReadPair(
        string layout, string previousText, string wordText, out Token previous, out Token word, out bool previousIsNumber)
    {
        previous = new Token(previousText, layout);
        word = new Token(wordText, layout);
        previousIsNumber = layout == "us" && previousText.Length is > 0 and <= 4 && previousText.All(char.IsAsciiDigit);
        return previousText.Length <= MaxWordLength && wordText.Length <= MaxWordLength
            && previous.Core.Length > 0 && word.Core.Length > 0
            && (previousIsNumber || !HasNonProse(previousText)) && !HasNonProse(wordText);
    }

    private static ContextFix? Curated(Token previous, Token word, TypoEngine engine)
    {
        if (Possessive(previous, word, engine) is { } possessive) return possessive;

        if ((word.IsLower || (word.IsTitle && !ContextPhraseTables.LowercaseOnlyAfter.Contains(word.Low)))
            && !(word.Low is "ware" or "emila" && EndsWithAny(previous.Text, ClausePunctuation))
            && ContextPhraseTables.EnglishFixAfter(previous.Low, word.Low) is { } after)
        {
            return Phrase(word, after, replacesPrevious: false, engine);
        }

        if ((previous.IsLower || (previous.IsTitle && !ContextPhraseTables.LowercaseOnlyBefore.Contains(previous.Low)))
            && !EndsWithAny(previous.Text, SentencePunctuation)
            && ContextPhraseTables.EnglishFixBefore(previous.Low, word.Low) is { } before)
        {
            return Phrase(previous, before, replacesPrevious: true, engine);
        }
        return null;
    }

    private static ContextFix? CuratedHebrew(Token previous, Token word, TypoEngine engine)
    {
        if (!EndsWithAny(previous.Text, ClausePunctuation)
            && ContextPhraseTables.HebrewFixAfter(previous.Low, word.Low) is { } after)
        {
            return Phrase(word, after, replacesPrevious: false, engine);
        }

        // 'במאת' is a real word before an amount, and a swapped 'באמת' before anything else.
        if (previous.Low == "במאת" && word.IsClean && !word.Low.Contains('-') && !word.Low.Contains('"')
            && !ContextPhraseTables.HebrewQuantityWords.Contains(word.Low)
            && !word.Low.EndsWith("ים", StringComparison.Ordinal) && !word.Low.EndsWith("ות", StringComparison.Ordinal)
            && engine.Lexicon.SingleTokenZipf(word.Low) >= 3.5)
        {
            return Phrase(previous, "באמת", replacesPrevious: true, engine);
        }
        return null;
    }

    /// <summary>"this dogs' tail": the apostrophe and the s were typed in the wrong order.</summary>
    private static ContextFix? Possessive(Token previous, Token word, TypoEngine engine)
    {
        if (word.Trail != "'" || word.Core.Length < 4 || !word.Low.EndsWith('s') || !word.Low.All(char.IsAsciiLetter)
            || !(word.IsLower || word.IsTitle) || !SingularDeterminers.Contains(previous.Low)
            || NonPossessiveEndings.Any(ending => word.Low.EndsWith(ending, StringComparison.Ordinal)))
        {
            return null;
        }
        string owner = word.Low[..^1];
        double zipf = engine.Lexicon.SingleTokenZipf(owner + "'s");
        if (engine.Lexicon.SingleTokenZipf(owner) < 3.8 || zipf < 2.0) return null;
        return new ContextFix($"{word.Lead}{word.Cased(owner)}'s", false, "typo:ctx(possessive)", zipf);
    }

    /// <summary>A word no dictionary knows, settled by how well each candidate continues the sentence.</summary>
    private static ContextFix? UnknownWord(
        string layout, List<string> context, Token previous, Token word, bool previousIsNumber,
        double otherLayoutZipf, TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        // Both spellings of a compound are fine ("north-east"), so a hyphenated word is left alone.
        if (word.Low.Length < 4 || word.Low.Contains('-') || EndsWithAny(previous.Text, ClausePunctuation)) return null;
        if (layout == "us" && !word.IsLower) return null;
        if (previousIsNumber && context.Count == 0) return null;
        List<string> preceding = [.. context.TakeLast(3), previous.Low];

        if (ContextWordResolver.ResolveUnknown(layout, preceding, word.Low, otherLayoutZipf, engine, contextLm) is { } pick)
        {
            return new ContextFix(word.With(pick.Target), false, Reason("after", pick), pick.Zipf);
        }
        return layout == "us" && otherLayoutZipf < 2.0
            ? EchoedPastTense(preceding, previous, word, engine, contextLm)
            : null;
    }

    /// <summary>"we sfinished": a later letter struck early, before a past-tense verb.</summary>
    private static ContextFix? EchoedPastTense(
        List<string> preceding, Token previous, Token word, TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        string low = word.Low;
        if (low.Length < 7 || !low.EndsWith("ed", StringComparison.Ordinal) || word.Lead.Length > 0
            || word.Trail.Length > 1 || engine.Lexicon.SingleTokenZipf(low) != 0.0
            || engine.Lexicon.IsCommonPrefix(low)
            || !ContextPhraseTables.EchoedPastTensePrevious.Contains(previous.Low))
        {
            return null;
        }
        string target = low[1..];
        double zipf = engine.Lexicon.SingleTokenZipf(target);
        if (zipf < 4.0 || low[0] == target[0] || !target[1..].Contains(low[0])) return null;
        for (int i = 1; i < low.Length; i++)
        {
            string rival = low.Remove(i, 1);
            if (rival != target && engine.Lexicon.SingleTokenZipf(rival) >= zipf - 1.0) return null;
        }
        double logProb = contextLm.ScoreCandidates(preceding, [target])[0];
        return logProb >= -14.0
            ? new ContextFix(word.With(target), false, "typo:ctx(echo-ed)", zipf)
            : null;
    }

    private static ContextFix? Phrase(Token token, string target, bool replacesPrevious, TypoEngine engine)
    {
        string text = token.With(token.Cased(target));
        return text == token.Text
            ? null
            : new ContextFix(text, replacesPrevious, "typo:ctx(phrase)", engine.Lexicon.SingleTokenZipf(target));
    }

    private static List<string> Clean(IReadOnlyList<string> words, string layout) =>
        words.Select(text => new Token(text, layout)).Where(token => token.IsPlainWord)
            .Select(token => token.Low).ToList();

    private static bool HasNonProse(string text) => text.Any(c => NonProseChars.Contains(c));

    private static bool EndsWithAny(string text, string endings) => text.Length > 0 && endings.Contains(text[^1]);

    private static string Reason(string side, ContextPick pick) => string.Create(CultureInfo.InvariantCulture,
        $"typo:ctx({side}, lp:{pick.LogProb:0.0}, gain:{pick.Gain:+0.0;-0.0}, m:{pick.Margin:+0.0;-0.0})");

    private static DeterministicTypoStages.Fix Fix(
        string target, double zipf, string rule, double logProb, double gain) =>
        new(target, "ctx", string.Create(CultureInfo.InvariantCulture,
            $"typo:ctx({rule}, lp:{logProb:0.0}, gain:{gain:+0.0;-0.0})"), zipf);

    /// <summary>One space-delimited token, split into outer punctuation and its core.</summary>
    private readonly struct Token
    {
        private readonly string _layout;

        public Token(string text, string layout)
        {
            _layout = layout;
            Text = text;
            // Editors turn a typed apostrophe into a curly one. The tables and models know the plain one.
            string plain = text.Replace('\u2019', '\'');
            Core = WordDecisionEngine.StripOuterPunct(plain, layout);
            int start = Core.Length == 0 ? 0 : plain.IndexOf(Core, StringComparison.Ordinal);
            Lead = text[..start];
            Trail = text[(start + Core.Length)..];
            Low = layout == "us" ? Core.ToLowerInvariant() : Core;
        }

        public string Text { get; }
        public string Lead { get; }
        public string Core { get; }
        public string Trail { get; }
        public string Low { get; }

        public bool IsBare => Core.Length == Text.Length;
        public bool IsLower => WordDecisionEngine.IsPythonLower(Core);
        public bool IsTitle => Core.Length > 1 && char.IsUpper(Core[0]) && WordDecisionEngine.IsPythonLower(Core[1..]);
        public bool IsClean => WordDecisionEngine.IsCleanScriptToken(Low, _layout == "us" ? "en" : "he");

        /// <summary>
        /// A word usable as context. One that carries punctuation is left out, as in retype, which
        /// keeps the end of the previous clause from counting as part of this one.
        /// </summary>
        public bool IsPlainWord => IsBare && IsClean;

        public string With(string core) => Lead + core + Trail;

        public string Cased(string lower) => IsTitle ? char.ToUpperInvariant(lower[0]) + lower[1..] : lower;
    }
}
