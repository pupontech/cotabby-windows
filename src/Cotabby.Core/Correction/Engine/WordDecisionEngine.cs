using System.Globalization;
using Cotabby.Core.Correction.Data;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// Facade over the retype-derived typo engine. It applies the user-facing guards from retype's
/// <c>suggest_minor_typo</c> (non-prose characters, casing, script, apostrophes, elongations,
/// outer punctuation, proper-prefix and other-layout conflicts) before asking the neural noisy
/// channel engine, and returns an immutable decision. It is pure: no OS, hook or UI calls.
/// </summary>
public sealed class WordDecisionEngine
{
    private const string NonProseChars = "0123456789_@=+*&|$#%^~\\<>";
    private const string OuterLeadUs = "([\"{'";
    private const string OuterLeadIl = "([\"{";
    private const string OuterTrailUs = ".,!?;:)]}\"'";
    private const string OuterTrailIl = ".,!?;:)]}\"";

    private readonly Func<string, TypoEngine?> _engineForLayout;
    private readonly Func<string, FrequencyLexicon?> _lexiconForLayout;
    private readonly Func<string, ContextGruLanguageModel?> _contextForLayout;

    /// <param name="contextForLayout">The sentence model, or null to decide each word on its own.</param>
    public WordDecisionEngine(
        Func<string, TypoEngine?> engineForLayout, Func<string, FrequencyLexicon?> lexiconForLayout,
        Func<string, ContextGruLanguageModel?>? contextForLayout = null)
    {
        _engineForLayout = engineForLayout;
        _lexiconForLayout = lexiconForLayout;
        _contextForLayout = contextForLayout ?? (_ => null);
    }

    /// <summary>
    /// Decides what to do with a committed word given the words before it on the same line. Known
    /// phrases come first, then the word on its own, and the sentence model settles what is left.
    /// Retype asks the sentence model before the word, which costs it fixes the word alone gets
    /// right ("latetr"). A <see cref="WordDecision.BackCorrect"/> covers the word before the
    /// committed one too, as "previous word".
    /// </summary>
    /// <param name="preceding">Earlier words, oldest first, each one space before the next.</param>
    public WordDecision DecideInSentence(string layout, IReadOnlyList<string> preceding, string word)
    {
        if (string.IsNullOrEmpty(word) || layout is not ("us" or "il") || preceding.Count == 0
            || _engineForLayout(layout) is not { } engine || _contextForLayout(layout) is not { } contextLm)
        {
            return DecideWord(layout, word);
        }

        string previous = preceding[^1];
        string core = StripOuterPunct(word, layout);
        double otherLayoutZipf = OtherLayoutZipf(core, layout);
        bool isDeliberate = IsElongated(core)
            || (layout == "il" && core.Length >= 3 && SingleWordTypoStages.IsUnmarkedHebrewAcronym(core, engine));
        if (isDeliberate) return DecideWord(layout, word);
        // Editors turn a typed apostrophe into a curly one, which the sentence model does not know.
        var sentence = preceding.Select(text => text.Replace('\u2019', '\'')).ToList();
        if (ContextTypoStages.TryPhraseFix(layout, previous, word, engine) is { } phrase) return ToDecision(phrase);
        if (DecideWord(layout, word) is WordDecision.TypoFix alone) return alone;
        return ContextTypoStages.TryFix(
                layout, sentence.SkipLast(1).ToList(), previous, word, otherLayoutZipf, engine, contextLm) is { } fix
            ? ToDecision(fix)
            : Decide(layout, word, sentence, contextLm);

        WordDecision ToDecision(ContextFix found) => found.ReplacesPrevious
            ? new WordDecision.BackCorrect($"{previous} {word}", $"{found.Text} {word}", found.Reason)
            : new WordDecision.TypoFix(
                layout, word, found.Text, "ctx", found.Reason, found.Zipf,
                PhysicalKeymap.StringToKeys(found.Text, layout) ?? []);
    }

    /// <summary>Decides what to do with one committed word in the given layout ("us" or "il").</summary>
    public WordDecision DecideWord(string layout, string word) => Decide(layout, word, [], null);

    private WordDecision Decide(
        string layout, string word, IReadOnlyList<string> preceding, ContextGruLanguageModel? contextLm)
    {
        if (string.IsNullOrEmpty(word) || layout is not ("us" or "il")) return WordDecision.KeepDecision;
        var engine = _engineForLayout(layout);
        if (engine is null) return WordDecision.KeepDecision;

        // Mirrors the guards retype's suggest_minor_typo applies before its neural stage.
        if (word.Length < 3 || word.Length > 48) return WordDecision.KeepDecision;
        if (word.Any(c => NonProseChars.Contains(c)) || word.StartsWith('-')) return WordDecision.KeepDecision;
        if (layout == "us" && word.StartsWith(':')) return WordDecision.KeepDecision;

        string lang = layout == "us" ? "en" : "he";
        string core = StripOuterPunct(word, layout);
        if (!IsCleanScriptToken(core, lang)) return WordDecision.KeepDecision;
        if (core.Contains('-') || core.Contains('"')) return WordDecision.KeepDecision;

        // Apostrophe/contraction handling is a separate retype stage; the neural layer abstains.
        if (core.Contains('\'')) return WordDecision.KeepDecision;

        // Dotted identifiers/file names and URLs are not prose for the neural layer.
        if (word.TrimEnd('.', '!', '?', ',', ';', ':', '\'', '"', ')').Contains('.'))
        {
            return WordDecision.KeepDecision;
        }

        // Preserve intentional 4+ trailing elongations ("noooo", "חחחח").
        if (IsElongated(core)) return WordDecision.KeepDecision;

        bool isTitle = false;
        bool strictlyLower = false;
        string low;
        if (layout == "us")
        {
            isTitle = core.Length > 0 && char.IsUpper(core[0]) && IsPythonLower(core[1..]);
            strictlyLower = IsPythonLower(core);
            if (!(strictlyLower || isTitle)) return WordDecision.KeepDecision;
            low = isTitle ? core.ToLowerInvariant() : core;
        }
        else
        {
            // Hebrew has no letter case and Python's islower() is false for it; retype's earlier
            // stages handle Hebrew, and the neural layer accepts it the same way.
            if (core.Any(char.IsUpper)) return WordDecision.KeepDecision;
            strictlyLower = true;
            low = core;
        }

        if (!IsCleanScriptToken(low, lang)) return WordDecision.KeepDecision;
        if (layout == "il" && SingleWordTypoStages.IsUnmarkedHebrewAcronym(low, engine)) return WordDecision.KeepDecision;
        double curZipf = engine.Lexicon.SingleTokenZipf(low);

        // Retype's deterministic stages (curated misspellings, repetition, transposition and
        // omission) run before the neural gate and fix the ordinary typos the gate abstains on.
        bool attested = curZipf >= 3.05;
        bool ambiguous = false;
        if (!attested && !(layout == "il" && curZipf >= 2.0)
            && DeterministicTypoStages.TryFix(layout, core, low, isTitle, curZipf, engine, out ambiguous) is { } staged)
        {
            return BuildFix(layout, word, core, staged);
        }

        // Newer retype rules for the words those stages did not recognize. Keys that spell a word on
        // the other layout are a layout mistake unless the fix is a far more common word.
        double otherLayoutZipf = OtherLayoutZipf(core, layout);
        double minFixZipf = otherLayoutZipf < 2.5 ? 0.0 : otherLayoutZipf + 2.5;
        bool tryNewerRules = !attested && !ambiguous;
        if (tryNewerRules && SingleWordTypoStages.TryFix(layout, low, isTitle, curZipf, engine) is { } single
            && single.Zipf >= minFixZipf)
        {
            return BuildFix(layout, word, core, single);
        }

        // The neural noisy-channel layer only runs on strictly lowercase cores; Title-case
        // fixes come from the deterministic stages above.
        if (!strictlyLower) return WordDecision.KeepDecision;
        if (low.Length < 4) return InSentence();

        bool isProperPrefix = engine.Lexicon.IsCommonPrefix(low);
        var pred = curZipf < 2.2 ? engine.Suggest(low, curZipf, isProperPrefix, otherLayoutZipf) : null;
        if (pred is null || pred.Target == low)
        {
            return tryNewerRules && SingleWordTypoStages.TryNeuralFix(layout, low, curZipf, engine) is { } wrongKey
                && wrongKey.Zipf >= minFixZipf
                ? BuildFix(layout, word, core, wrongKey)
                : InSentence();
        }

        double curLm = engine.CharLm.MeanLogProb(low);
        double candLm = engine.CharLm.MeanLogProb(pred.Target);
        double deltaLm = candLm - curLm;
        string kind = pred.Align.DelCnt > 0 && pred.Align.DlOps == pred.Align.DelCnt ? "omit" : "ml";
        string reason = string.Create(CultureInfo.InvariantCulture,
            $"typo:{kind}(z:{curZipf:0.0}->{pred.TargetZipf:0.0}, Δlm:{deltaLm:+0.00;-0.00;0.00})");
        return BuildFix(layout, word, core, new DeterministicTypoStages.Fix(pred.Target, kind, reason, pred.TargetZipf));

        // The word alone settled nothing, so its fit with the words before it decides.
        WordDecision InSentence()
        {
            if (contextLm is null) return WordDecision.KeepDecision;
            var fix = ContextTypoStages.TryBorderlineFix(layout, low, curZipf, preceding, engine, contextLm)
                ?? ContextTypoStages.TryRealWordFix(layout, low, curZipf, preceding, engine, contextLm);
            return fix is { } found && found.Zipf >= minFixZipf
                ? BuildFix(layout, word, core, found)
                : WordDecision.KeepDecision;
        }
    }

    /// <summary>Swaps the core of <paramref name="word"/> for a fix, keeping outer punctuation.</summary>
    private static WordDecision BuildFix(
        string layout, string word, string core, DeterministicTypoStages.Fix fix)
    {
        int coreIndex = word.IndexOf(core, StringComparison.Ordinal);
        if (coreIndex < 0) return WordDecision.KeepDecision;
        string fixedWord = string.Concat(word.AsSpan(0, coreIndex), fix.CorrectedCore, word.AsSpan(coreIndex + core.Length));
        if (fixedWord == word) return WordDecision.KeepDecision;
        var fixedKeys = PhysicalKeymap.StringToKeys(fixedWord, layout) ?? [];
        return new WordDecision.TypoFix(layout, word, fixedWord, fix.Kind, fix.Reason, fix.Zipf, fixedKeys);
    }

    private double OtherLayoutZipf(string core, string layout)
    {
        if (PhysicalKeymap.StringToKeys(core, layout) is not { } keys) return 0.0;
        string otherLayout = layout == "us" ? "il" : "us";
        string rendered = PhysicalKeymap.Render(keys, otherLayout);
        if (rendered.Length == 0) return 0.0;
        string otherCore = StripOuterPunct(rendered, otherLayout);
        if (otherCore.Length == 0) return 0.0;
        var otherLexicon = _lexiconForLayout(otherLayout);
        if (otherLexicon is null) return 0.0;
        string lookup = otherLayout == "us" ? otherCore.ToLowerInvariant() : otherCore;
        return otherLexicon.SingleTokenZipf(lookup);
    }

    private static bool IsElongated(string core) =>
        core.Length >= 4 && core[^4..].All(c => char.ToLowerInvariant(c) == char.ToLowerInvariant(core[^1]));

    internal static string StripOuterPunct(string text, string layout)
    {
        string lead = layout == "us" ? OuterLeadUs : OuterLeadIl;
        string trail = layout == "us" ? OuterTrailUs : OuterTrailIl;
        int start = 0;
        int end = text.Length;
        while (start < end && lead.Contains(text[start])) start++;
        while (end > start && trail.Contains(text[end - 1])) end--;
        return text[start..end];
    }

    internal static bool IsCleanScriptToken(string core, string lang)
    {
        if (core.Length == 0) return false;
        if (lang == "en")
        {
            if (core.StartsWith('\'') || core.StartsWith('-') || core.EndsWith('-')) return false;
            foreach (char c in core)
            {
                char lower = char.ToLowerInvariant(c);
                if (!((lower >= 'a' && lower <= 'z') || c == '\'' || c == '-')) return false;
            }
            return true;
        }
        if (lang == "he")
        {
            if (core.StartsWith('\'') || core.StartsWith('"') || core.StartsWith('-') || core.EndsWith('-')) return false;
            foreach (char c in core)
            {
                if (!((c >= '\u05d0' && c <= '\u05ea') || c == '\'' || c == '"' || c == '-')) return false;
            }
            return true;
        }
        return true;
    }

    internal static bool IsPythonLower(string text)
    {
        bool hasCased = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsUpper(rune)) return false;
            if (System.Text.Rune.IsLower(rune)) hasCased = true;
        }
        return hasCased;
    }
}
