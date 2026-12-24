using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Correction;

/// <summary>
/// Outcome of checking the text just before the caret with the Rust <c>retype</c> engine.
/// </summary>
public readonly record struct RetypeAdvice(
    TypoGateDecision Decision,
    TypoCorrectionReplacement? Replacement = null,
    string? SwitchToLayout = null)
{
    public static RetypeAdvice Proceed => new(TypoGateDecision.Proceed);
}

/// <summary>
/// Adapts <see cref="IRetypeEngine"/> (Rust <c>uriva/retype</c> v0.3.9) to Cotabby's coordinator
/// pipeline. Handles English/Hebrew minor typos, missing-space splits, space-shift merges,
/// contextual real-word fixes, and optional automatic English/Hebrew keyboard layout switching.
/// </summary>
/// <remarks>
/// The engine is the only source of typo fixes, its table of common misspellings included. A word
/// it leaves alone stays as typed. A dictionary is never asked, because it takes every name, brand,
/// technical term and foreign word it does not list for a typo and rewrites it.
/// </remarks>
/// <param name="retypeApp">Whether the separate Retype app runs. While it does, nothing is fixed here.</param>
public sealed class RetypeCorrectionAdvisor(
    IRetypeEngine engine, IKeyboardLayoutService? layouts = null, RetypeAppPresence? retypeApp = null)
{
    public bool IsReady => engine.IsReady;

    /// <summary>True while the separate Retype app does the correcting. Not for the keyboard hook's callback.</summary>
    public bool StepsAside => retypeApp?.IsRunning == true;

    /// <summary>What <see cref="StepsAside"/> last said, without looking again, so the keyboard hook's callback may ask.</summary>
    public bool StoodAside => retypeApp?.WasRunning == true;

    /// <summary>
    /// Evaluates a committed word (trailing space or punctuation) in <paramref name="precedingText"/>.
    /// </summary>
    public RetypeAdvice Advise(string precedingText, SuggestionSettings settings)
    {
        if (!settings.RetypeEnabled || !engine.IsReady) return RetypeAdvice.Proceed;
        if (CaretWordContext.CommittedWordIn(precedingText) is not { } current) return RetypeAdvice.Proceed;
        if (StepsAside) return RetypeAdvice.Proceed;

        int wordStart = precedingText.Length - current.Word.Length - current.Delimiter.Length;
        // Extract up to 6 preceding words on the same line for ContextGRU-LM & two-word fixes.
        var (prevWord, prevContext) = ExtractContext(precedingText, wordStart);
        bool trailingSpace = current.Delimiter is " " or "\u00A0";

        IReadOnlyList<string> enabledLayouts = ResolveEnabledLayouts(settings);
        bool allowSwitch = settings.AutoSwitchKeyboardLayout && enabledLayouts.Count >= 2 && trailingSpace;
        bool allowTypos = settings.Typos.SuppressCompletionsOnTypo;
        string? activeLayout = layouts?.GetActiveLayoutCode();
        // The Hebrew layout types no lowercase Latin letters, so the user already switched to it after
        // the word. The engine reads a word as keys of the layout it is given, and would find none.
        if (activeLayout == "il" && current.Word.Any(char.IsAsciiLetterLower))
        {
            activeLayout = "us";
            allowSwitch = false;
        }
        if (!allowSwitch && !allowTypos) return RetypeAdvice.Proceed;
        // A short word is too ambiguous to switch by itself. Once the word after it is switched,
        // the engine says whether it was typed in the wrong layout as well.
        IReadOnlyList<string> shortWords =
            allowSwitch && activeLayout is not null ? ShortWordsBefore(precedingText, wordStart) : [];

        var decision = engine.Evaluate(new RetypeEvaluationRequest
        {
            Mode = "committed",
            Word = current.Word,
            // Editors turn a typed apostrophe into a curly one, which the engine does not know.
            PrevWord = prevWord?.Replace('\u2019', '\''),
            PrevContext = [.. prevContext.Select(word => word.Replace('\u2019', '\''))],
            Layout = activeLayout,
            EnabledLayouts = enabledLayouts,
            AllowTypoCorrection = allowTypos,
            AllowContextAndSpaceFixes = allowTypos && trailingSpace,
            AllowLayoutSwitch = allowSwitch,
            PrevAmbigWords = [.. shortWords.Select(word => new RetypeAmbigWord(word, activeLayout!))],
        });

        if (decision.Action == RetypeAction.Switch && decision.ToText.Length > 0)
        {
            int earlier = Math.Min(decision.BackCorrectWords.Count, shortWords.Count);
            if (earlier > 0)
            {
                var withEarlier = Plan(
                    TypoGateDecision.ApplyCorrection(
                        string.Join(' ', shortWords.TakeLast(earlier).Append(current.Word)),
                        string.Join(' ', decision.BackCorrectWords.TakeLast(earlier).Append(decision.ToText))),
                    precedingText, decision.ToLayout);
                if (withEarlier.Replacement is not null) return withEarlier;
            }
            return Plan(
                TypoGateDecision.ApplyCorrection(current.Word, decision.ToText), precedingText, decision.ToLayout);
        }

        if (decision.Action != RetypeAction.Typo || decision.ToText.Length == 0) return RetypeAdvice.Proceed;
        // A space-shift, merge or contextual fix covers the word before as well.
        string typo = decision.ReplacesPrevWord && prevWord is not null ? prevWord + " " + current.Word : current.Word;
        string corrected = decision.ToText;
        if (corrected == typo) return RetypeAdvice.Proceed;

        if (trailingSpace && settings.Typos.AutomaticallyFixTypos)
        {
            return Plan(TypoGateDecision.ApplyCorrection(typo, corrected), precedingText);
        }
        return settings.Typos.OfferTypoCorrections
            ? Plan(TypoGateDecision.OfferCorrection(typo, corrected), precedingText)
            : new RetypeAdvice(TypoGateDecision.Suppress);
    }

    /// <summary>The advice with its edit, or nothing to do when the text does not end in the words to replace.</summary>
    private static RetypeAdvice Plan(TypoGateDecision decision, string precedingText, string? switchToLayout = null) =>
        TypoCorrectionReplacementPlanner.Plan(
            precedingText, decision.Word!, decision.CorrectedWord!,
            requiresTrailingSpace: decision.Action == TypoGateAction.ApplyCorrection) is { } replacement
            ? new RetypeAdvice(decision, replacement, switchToLayout)
            : RetypeAdvice.Proceed;

    /// <summary>Up to two words of at most three letters, each followed by one space, ending at <paramref name="wordStart"/>.</summary>
    internal static IReadOnlyList<string> ShortWordsBefore(string precedingText, int wordStart)
    {
        var words = new List<string>(2);
        int end = wordStart;
        while (words.Count < 2 && end >= 2 && precedingText[end - 1] == ' ')
        {
            int start = end - 1;
            while (start > 0 && !char.IsWhiteSpace(precedingText[start - 1])) start--;
            if (end - 1 - start is 0 or > 3) break;
            words.Insert(0, precedingText[start..(end - 1)]);
            end = start;
        }
        return words;
    }

    internal static (string? PrevWord, IReadOnlyList<string> PrevContext) ExtractContext(
        string precedingText, int wordStart)
    {
        if (wordStart <= 0) return (null, []);
        int lineStart = precedingText.LastIndexOfAny(['\r', '\n'], wordStart - 1) + 1;
        string before = SuggestionSessionReconciler.SpaceNormalized(precedingText[lineStart..wordStart]);
        if (string.IsNullOrWhiteSpace(before)) return (null, []);

        var tokens = before.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return (null, []);

        // Two-word fixes (space-shift, space-merge, contextual lookahead) only apply when separated
        // by a single space with no extra punctuation/breaks between them.
        bool singleSpaceSeparated = before.EndsWith(' ') && (before.Length < 2 || before[^2] != ' ');
        string? prevWord = singleSpaceSeparated ? tokens[^1] : null;

        int skip = Math.Max(0, tokens.Length - 6);
        var context = new List<string>(tokens.Length - skip);
        for (int i = skip; i < tokens.Length; i++) context.Add(tokens[i]);
        return (prevWord, context);
    }

    private IReadOnlyList<string> ResolveEnabledLayouts(SuggestionSettings settings)
    {
        if (layouts is not null)
        {
            return layouts.GetInstalledLayoutCodes();
        }
        var codes = new List<string>(2);
        foreach (string dict in settings.SpellingDictionaries)
        {
            string? layout = dict.ToLowerInvariant() switch
            {
                "en" => "us",
                "he" => "il",
                _ => null,
            };
            if (layout is not null && !codes.Contains(layout)) codes.Add(layout);
        }
        return codes.Count > 0 ? codes : ["us"];
    }
}
