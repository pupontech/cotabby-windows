using System.Globalization;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// The single-word rules retype added after the commit this port was first pinned to, ported from
/// retype v0.3.9 (<c>suggest_minor_typo</c> in <c>detector_typo.rs</c>): stray neighbouring keys,
/// the extra transposition and omission tiers, silent-e and "-ficable" spellings, shifted doubles,
/// three-key rollovers, and wrong-key substitutions accepted through the typo MLP.
/// They run after <see cref="DeterministicTypoStages"/>, only on words those stages left undecided.
/// Rules that need the surrounding words, contractions and spacing are not part of this class.
/// </summary>
public static class SingleWordTypoStages
{
    private const string EnAlphabet = "abcdefghijklmnopqrstuvwxyz";
    private const string HeAlphabet = "אבגדהוזחטיכךלמםנןסעפףצץקרשת";
    private const string HebrewProcliticDoubles = "בהלמוש";
    private const string HebrewFinalForms = "ךםןףץ";
    private const string HebrewFormsWithFinals = "כמנפצ";

    /// <summary>First letters that often prefix a real word in code ("fopen"), so never dropped on a weak score.</summary>
    private const string ProtectedLeadLetters = "acdfgkmpqrsvx";

    /// <summary>Endings that make a real word or name, so never treated as a stray last key.</summary>
    private const string PlausibleTrailingLetters = "suaionymz";

    private static readonly string[] TechSuffixes =
        ["db", "js", "sql", "api", "cli", "sdk", "gpu", "cpu", "llm", "mcp"];

    /// <summary>Runs the ported rules on one word core. Returns null when the word must be left alone.</summary>
    /// <param name="low">The core for scoring: lowercase for US, unchanged for Hebrew.</param>
    public static DeterministicTypoStages.Fix? TryFix(
        string layout, string low, bool isTitle, double curZipf, TypoEngine engine)
    {
        if (layout is not ("us" or "il") || low.Length is < 3 or > 22) return null;

        var word = new Word(layout, low, isTitle, curZipf, engine);
        if (low.Length == 3) return ShortWord(word);
        if (!word.IsUs && !word.HasFinalFormError && curZipf >= 2.0) return null;

        if (LeadingNeighbourKey(word) is { } lead) return lead;
        if (Transposition(word, out bool ambiguous) is { } swap) return swap;
        if (ambiguous) return null;
        return Omission(word)
            ?? StrayKey(word)
            ?? SpellingPattern(word)
            ?? StrayKeyInFourLetterWord(word)
            ?? ShiftedDouble(word)
            ?? Rollover(word)
            ?? TranspositionPlusOmission(word);
    }

    /// <summary>
    /// The wrong-key stage: accepts the engine's best candidate either on the MLP probability or on
    /// one of retype's strong single-edit patterns, for example a neighbouring-key substitution.
    /// </summary>
    public static DeterministicTypoStages.Fix? TryNeuralFix(
        string layout, string low, double curZipf, TypoEngine engine)
    {
        if (layout is not ("us" or "il") || low.Length is < 4 or > 22 || engine.Scorer is not { } scorer) return null;
        var word = new Word(layout, low, isTitle: false, curZipf, engine);
        if (!word.IsUs && !word.HasFinalFormError && curZipf >= 2.0) return null;
        if (engine.Predict(low, curZipf) is not { } pred || pred.Target == low) return null;
        if (word.IsUs && TypoFeatureExtractor.IsUsUkSpellingTwin(low, pred.Target)) return null;
        if (word.IsMorph && pred.Prob < 0.985) return null;
        if (word.SplitZipf >= 4.4 && pred.Prob < 0.98) return null;
        if (pred.TargetZipf < curZipf + 1.4) return null;

        var align = pred.Align;
        double threshold = Math.Max(scorer.Threshold, 0.82);
        double deltaLm = word.Lm(pred.Target) - word.CurLm;
        bool firstMatch = low[0] == pred.Target[0];
        double zipfLead = pred.TargetZipf - pred.RunnerUpZipf;
        double costLead = pred.RunnerUpAlign is { } runnerUp ? runnerUp.Cost - align.Cost : double.PositiveInfinity;
        int swaps = align.SwapXhand + align.SwapShand;

        // A dropped first letter below the threshold is as likely a code prefix as a slip.
        if (word.IsUs && !firstMatch && align.DlOps == 1 && pred.Target.Length + 1 == low.Length
            && ProtectedLeadLetters.Contains(low[0]) && pred.Prob < threshold)
        {
            return null;
        }

        bool strongSingleEdit = curZipf == 0.0 && firstMatch && align.DlOps == 1 && align.Cost <= 0.85
            && pred.TargetZipf >= 4.0 && deltaLm >= 0.65 && pred.Prob >= 0.65
            && (costLead >= 0.30 || zipfLead >= 1.5);
        bool strongSwapOrDouble = curZipf == 0.0 && firstMatch && align.Cost <= 0.90
            && (swaps > 0 || align.InsDblAdj + align.InsEcho + align.DelDbl > 0)
            && pred.TargetZipf >= 4.2 && deltaLm >= 0.70 && pred.Prob >= 0.60;
        bool strongRollover = curZipf == 0.0 && low.Length >= 6 && firstMatch && align.Rot3Cnt == 1
            && align.DlOps == 2 && align.Cost <= 0.95 && pred.TargetZipf >= 3.0 && deltaLm >= 0.75
            && pred.Prob >= 0.85 && costLead >= 0.50;
        bool strongMissingDouble = curZipf <= 2.8 && firstMatch && align.DlOps == 1 && align.DelDbl == 1
            && pred.TargetZipf >= 5.0 && pred.TargetZipf >= curZipf + 2.6 && deltaLm >= 0.35
            && (costLead >= 0.25 || zipfLead >= 1.5);
        if (pred.Prob < threshold
            && !(strongSingleEdit || strongSwapOrDouble || strongRollover || strongMissingDouble))
        {
            return null;
        }

        string kind = swaps > 0 ? "swap"
            : align.DlOps >= 2 ? "edit2"
            : align.DelCnt > 0 ? "omit"
            : align.InsDblAdj + align.InsAdj + align.InsEcho > 0 ? "insert"
            : "sub";
        return word.Fix(kind, new Pick(pred.Target, pred.TargetZipf, deltaLm));
    }

    /// <summary>Three-letter words: a swap, or a neighbouring key grazed inside or after a two-letter word.</summary>
    private static DeterministicTypoStages.Fix? ShortWord(Word w)
    {
        if (w.CurZipf <= 3.1 && w.Swapped.Count > 0)
        {
            var best = w.Swapped.MaxBy(c => c.Zipf);
            if (best.Zipf >= 5.5 && best.Zipf >= w.CurZipf + 2.8)
            {
                return w.Fix("swap", new Pick(best.Text, best.Zipf, w.Lm(best.Text) - w.CurLm));
            }
        }
        if (!w.IsUs || w.IsTitle) return null;

        string low = w.Low;
        // 'myt' -> 'my'
        if (w.CurZipf <= 1.8 && w.Adjacent(low[2], low[1])
            && Graze(low[..2], low[1..], $"{low[0]}{low[2]}", maxCurLm: -3.30, minDeltaLm: 0.70) is { } trailing)
        {
            return trailing;
        }
        // 'mty' -> 'my'
        if (w.CurZipf <= 1.55 && (w.Adjacent(low[1], low[0]) || w.Adjacent(low[1], low[2])))
        {
            return Graze($"{low[0]}{low[2]}", low[..2], low[1..], maxCurLm: -4.20, minDeltaLm: 1.40);
        }
        return null;

        DeterministicTypoStages.Fix? Graze(
            string target, string rivalA, string rivalB, double maxCurLm, double minDeltaLm)
        {
            double zipf = w.Zipf(target);
            if (zipf < 6.4 || zipf - w.CurZipf < 4.5) return null;
            if (zipf - Math.Max(w.Zipf(rivalA), w.Zipf(rivalB)) < 1.2 || w.CurLm > maxCurLm) return null;
            double deltaLm = w.Lm(target) - w.CurLm;
            return deltaLm >= minDeltaLm ? w.Fix("insert", new Pick(target, zipf, deltaLm)) : null;
        }
    }

    /// <summary>
    /// A neighbouring key grazed before the first letter: 'wearly' -> 'early'. Retype also drops letters
    /// that prefix code names, which would turn 'fclose' into 'close', so those are left alone here.
    /// </summary>
    private static DeterministicTypoStages.Fix? LeadingNeighbourKey(Word w)
    {
        if (!w.IsUs || w.CurZipf != 0.0 || w.Length < 5 || ProtectedLeadLetters.Contains(w.Low[0])) return null;
        if (KeyboardAligner.KeyDistance(w.Low[0], w.Low[1], w.Layout) > 1.45) return null;
        string tail = w.Low[1..];
        double zipf = w.Zipf(tail);
        if (zipf < 4.5 || w.IsMorphIgnoringCodePrefix) return null;
        double deltaLm = w.Lm(tail) - w.CurLm;
        return deltaLm >= 0.45 ? w.Fix("insert", new Pick(tail, zipf, deltaLm)) : null;
    }

    private static DeterministicTypoStages.Fix? Transposition(Word w, out bool ambiguous)
    {
        ambiguous = false;
        double cur = w.CurZipf;
        int n = w.Length;
        bool oov = cur == 0.0;

        if (!w.IsStrongCompound && !w.IsMorph && RepeatOrSwap(w) is { } general)
        {
            bool repeat = w.Repeated.Any(c => c.Text == general.Text);
            // 'fomr' could be 'form' or 'from', so leave it for a rule that can see the sentence.
            if (!repeat && w.IsUs && n == 4 && oov && HasDoubleSwapRival(w, general.Zipf))
            {
                ambiguous = true;
                return null;
            }
            return w.Fix(repeat ? "repeat" : "swap", general);
        }
        if (w.Swapped.Count == 0) return null;

        if (w.IsUs && !w.IsStrongCompound && oov && n >= 5
            && w.Best(w.Swapped, 5.0, 1.0, 3.0, 0.25) is { } frequent)
        {
            double floor = Math.Max(3.5, frequent.Zipf - 1.0);
            if (!w.SingleEditPool.Any(c => c.Text != frequent.Text && c.Zipf >= floor)) return w.Fix("swap", frequent);
        }
        if (w.IsMorph && !(w.IsUs && !oov)) return null;

        if (!w.IsUs)
        {
            return oov && n >= 8
                && (w.Best(w.Swapped, 3.0, 1.0, 2.6, 0.45) ?? w.Best(w.Swapped, 3.5, 1.0, 2.6, 0.30)) is { } hebrew
                ? w.Fix("swap", hebrew)
                : null;
        }
        if (oov && n == 5)
        {
            return w.CurLm <= -3.00 && w.Best(w.Swapped, 3.6, 1.0, 2.6, 0.85) is { } five ? w.Fix("swap", five) : null;
        }
        if (oov && n >= 6) return LongTransposition(w);

        // 'godo' -> 'good', 'liek' -> 'like': rare attested strings one swap from a top word.
        if (!oov && !w.IsTitle && n == 4)
        {
            var pick = w.Best(w.Swapped, 6.2, 1.5, 4.2, 0.80, -1.75);
            if (pick is null && cur <= 1.70 && w.CurLm <= -2.75) pick = w.Best(w.Swapped, 5.9, 1.5, 4.4, 0.45, -2.35);
            if (pick is null && cur <= 1.85 && w.CurLm <= -2.60) pick = w.Best(w.Swapped, 6.05, 1.5, 4.2, 0.70, -1.95);
            if (pick is { } four) return w.Fix("swap", four);
        }
        return null;
    }

    private static Pick? RepeatOrSwap(Word w)
    {
        double cur = w.CurZipf;
        int n = w.Length;
        bool oov = cur == 0.0;
        bool hasTriple = false;
        for (int i = 0; i < n - 2; i++) hasTriple |= w.Low[i] == w.Low[i + 1] && w.Low[i + 1] == w.Low[i + 2];
        bool tripleOk = hasTriple && cur <= 1.6;

        double minZipf = oov && n >= 8 ? 2.4
            : oov && n == 7 ? 2.95
            : w.IsUs && oov && n == 4 ? 5.0
            : w.IsUs && oov && n == 5 ? 4.7
            : 3.5;
        double minOver = 2.6;
        double minDeltaLm = !(oov || tripleOk) ? 0.45
            : w.IsUs && oov && !hasTriple && n == 4 ? 1.00
            : w.IsUs && oov && !hasTriple && n == 5 ? 0.48
            : Math.Max(0.08, 0.70 / n);
        if (w.IsUs && !oov && !tripleOk)
        {
            bool isShort = n <= 6;
            minZipf = Math.Max(minZipf, isShort ? 6.0 : 4.7);
            minOver = isShort ? 4.0 : 3.5;
            minDeltaLm = Math.Max(minDeltaLm, isShort ? 1.35 : 0.50);
        }
        if (!w.IsUs && !w.HasFinalFormError)
        {
            minZipf = Math.Max(minZipf, 3.7);
            minDeltaLm = Math.Max(minDeltaLm, oov ? 0.38 : 0.50);
        }
        return w.Best(w.RepeatedOrSwapped, minZipf, 1.0, minOver, minDeltaLm);
    }

    /// <summary>Six letters and longer, where the swap may land on a less common word: 'stravation' -> 'starvation'.</summary>
    private static DeterministicTypoStages.Fix? LongTransposition(Word w)
    {
        int n = w.Length;
        if (w.CurLm <= -2.50 && w.Best(w.Swapped, 3.6, 1.2, 3.0, -0.50) is { } six) return w.Fix("swap", six);
        if (w.IsTitle || n < 9) return null;

        if (w.CompoundZipf < 3.0)
        {
            if (w.CurLm <= -2.50 && w.Best(w.Swapped, 1.7, 1.0, 1.7, 0.60, -2.10) is { } rare
                && rare.Zipf - BestOther(w.Swapped, rare.Text) >= 1.0)
            {
                return w.Fix("swap", rare);
            }
            if (w.Best(w.Swapped, 3.4, 1.5, 3.0, -0.35, -1.80) is { } smooth
                && smooth.Zipf - BestOther(w.Swapped, smooth.Text) >= 1.5)
            {
                return w.Fix("swap", smooth);
            }
        }
        if (n >= 10 && w.CurLm <= -1.95 && w.SplitZipf < 3.0
            && w.Best(w.Swapped, 3.0, 1.0, 2.6, -0.05) is { } flat)
        {
            double floor = Math.Max(2.0, flat.Zipf - 1.3);
            if (!w.Repeated.Concat(w.Omitted).Concat(w.Deleted).Any(c => c.Text != flat.Text && c.Zipf >= floor))
            {
                return w.Fix("swap", flat);
            }
        }
        return null;
    }

    /// <summary>One missing letter: 'unque' -> 'unique', 'autnomously' -> 'autonomously'.</summary>
    private static DeterministicTypoStages.Fix? Omission(Word w)
    {
        if (w.Omitted.Count == 0 || w.IsStrongCompound || w.IsMorph) return null;
        int n = w.Length;
        bool oov = w.CurZipf == 0.0;
        double minZipf = !w.IsUs ? (n >= 7 ? 4.2 : 4.9)
            : !oov ? 5.8
            : n switch { >= 8 => 3.1, 7 => 3.5, 6 => 4.3, 5 => 4.8, _ => 5.8 };
        double minDeltaLm = !oov ? 0.55 : n >= 7 ? Math.Max(0.10, 0.90 / n) : n == 6 ? 0.35 : 0.45;
        if (w.Best(w.Omitted, minZipf, 1.3, oov ? 2.8 : 3.5, minDeltaLm) is { } general
            && BestOther(w.RepeatedOrSwapped, general.Text) < Math.Max(3.5, general.Zipf - 0.5))
        {
            return w.Fix("omit", general);
        }
        if (!w.IsUs || w.IsTitle || !oov) return null;

        if (n >= 10 && w.SplitZipf < 3.0 && w.CurLm <= -1.95)
        {
            var inner = w.Omitted.Where(c => c.Text[0] == w.Low[0]
                && c.Text.EndsWith(w.Low[^3..], StringComparison.Ordinal)).ToList();
            if (w.Best(inner, 2.5, 1.3, 2.5, 0.25) is { } deep
                && !w.HasSingleEditRival(deep.Text, Math.Max(1.5, deep.Zipf - 1.3)))
            {
                return w.Fix("omit", deep);
            }
        }
        if (n == 5 && w.CompoundZipf < 3.0 && !(w.Low[^1] == 's' && w.Zipf(w.Low[..^1]) >= 2.0) && w.CurLm <= -2.30)
        {
            var inner = w.Omitted.Where(c => c.Text[0] == w.Low[0] && c.Text[^1] == w.Low[^1]).ToList();
            if (w.Best(inner, 4.70, 1.5, 2.8, 0.45, -2.10) is { } five
                && !w.HasSingleEditRival(five.Text, Math.Max(2.5, five.Zipf - 1.3)))
            {
                return w.Fix("omit", five);
            }
        }
        return null;
    }

    /// <summary>One extra letter, usually from a neighbouring key: 'prioroitized' -> 'prioritized'.</summary>
    private static DeterministicTypoStages.Fix? StrayKey(Word w)
    {
        if (w.CurZipf != 0.0 || w.IsMorph) return null;
        int n = w.Length;
        if (!w.IsUs)
        {
            if (n >= 6 && w.CurLm <= -3.75)
            {
                var deep = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 2; i < n - 1; i++)
                {
                    if (w.Adjacent(w.Low[i], w.Low[i - 1]) || w.Adjacent(w.Low[i], w.Low[i + 1])) deep.Add(w.Low.Remove(i, 1));
                }
                var pool = w.NeighbourInserted.Where(c => deep.Contains(c.Text)).ToList();
                if (w.Best(pool, 3.0, 1.3, 3.0, 0.35) is { } hebrew) return w.Fix("insert", hebrew);
            }
        }
        else if (!w.IsStrongCompound)
        {
            double minZipf = n switch { >= 8 => 2.9, 7 => 2.95, 5 => 5.0, _ => 3.8 };
            double minDeltaLm = n == 7 ? 0.28 : Math.Max(0.10, 0.90 / n);
            if (w.Best(w.NeighbourInserted, minZipf, 1.3, 3.0, minDeltaLm) is { } general) return w.Fix("insert", general);
            if (!w.IsTitle && n >= 10 && w.SplitZipf < 3.0 && w.CurLm <= -2.15
                && w.Best(w.NeighbourInserted, 2.7, 1.5, 3.0, 0.35, -2.00) is { } rare
                && rare.Zipf - BestOther(w.Deleted, rare.Text) >= 1.5)
            {
                return w.Fix("insert", rare);
            }
        }
        if (StrayLastKey(w) is { } trailing) return trailing;
        return !w.IsStrongCompound
            && w.Best(w.FarInserted, 2.9, 1.3, 3.0, Math.Max(0.10, 1.50 / n)) is { } far
            ? w.Fix("insert", far)
            : null;
    }

    /// <summary>An unrelated key after a long, very common word: 'somethinge' -> 'something'.</summary>
    private static DeterministicTypoStages.Fix? StrayLastKey(Word w)
    {
        string low = w.Low;
        if (!w.IsUs || w.IsTitle || w.Length < 8 || w.SplitZipf >= 3.5) return null;
        if (low[^1] == low[^2] || PlausibleTrailingLetters.Contains(low[^1]) || w.Adjacent(low[^1], low[^2])) return null;
        string stem = low[..^1];
        double zipf = w.Zipf(stem);
        if (zipf < 5.25 || w.CurLm > -1.80) return null;
        if (zipf - BestOther(w.Deleted, stem) < 1.3) return null;
        foreach (char key in EnAlphabet)
        {
            if (w.Adjacent(key, low[^1]) && zipf - w.Zipf(stem + key) < 1.3) return null;
        }
        double stemLm = w.Lm(stem);
        double deltaLm = stemLm - w.CurLm;
        return stemLm >= -1.90 && deltaLm >= 0.48 ? w.Fix("insert", new Pick(stem, zipf, deltaLm)) : null;
    }

    /// <summary>Productive misspellings: 'modificable' -> 'modifiable' and 'updateing' -> 'updating'.</summary>
    private static DeterministicTypoStages.Fix? SpellingPattern(Word w)
    {
        string low = w.Low;
        if (!w.IsUs || w.IsTitle) return null;
        if (w.CurZipf == 0.0 && w.Length >= 9 && low.EndsWith("ficable", StringComparison.Ordinal))
        {
            string target = low[..^7] + "fiable";
            double zipf = w.Zipf(target);
            if (zipf >= 2.5 && !w.HasSingleEditRival(target, Math.Max(2.0, zipf - 1.0)))
            {
                return w.Fix("spell", new Pick(target, zipf, w.Lm(target) - w.CurLm));
            }
        }
        if (w.CurZipf < 2.2 && w.Length >= 6 && low.EndsWith("eing", StringComparison.Ordinal))
        {
            string target = low[..^4] + "ing";
            double zipf = w.Zipf(target);
            if (w.Zipf(low[..^3]) >= 3.5 && zipf >= 3.5 && zipf - w.CurZipf >= 2.8
                && !w.HasSingleEditRival(target, Math.Max(2.5, zipf - 1.0)))
            {
                return w.Fix("spell", new Pick(target, zipf, w.Lm(target) - w.CurLm));
            }
        }
        return null;
    }

    /// <summary>One extra letter inside a top four-letter word: 'whajt' -> 'what'.</summary>
    private static DeterministicTypoStages.Fix? StrayKeyInFourLetterWord(Word w)
    {
        if (!w.IsUs || w.IsTitle || w.Length != 5 || w.CurZipf >= 2.6 || w.IsMorph) return null;
        var pool = w.Score(Enumerable.Range(1, 3).Select(i => w.Low.Remove(i, 1)));
        var pick = w.Best(pool, 6.5, 1.3, 3.9, 0.40);
        if (pick is null && w.CurZipf == 0.0 && w.CurLm <= -3.50) pick = w.Best(pool, 6.0, 1.3, 6.0, 1.50);
        return pick is { } best ? w.Fix("insert", best) : null;
    }

    /// <summary>The wrong one of two neighbouring keys was doubled: 'scrool' -> 'scroll'.</summary>
    private static DeterministicTypoStages.Fix? ShiftedDouble(Word w)
    {
        if (!w.IsUs || w.CurZipf != 0.0 || w.Length < 6 || w.IsMorph) return null;
        var candidates = new List<string>();
        for (int i = 0; i < w.Length - 2; i++)
        {
            char a = w.Low[i], b = w.Low[i + 1], c = w.Low[i + 2];
            if (a == c || (a != b && b != c) || !w.Adjacent(a, c)) continue;
            candidates.Add(w.Low[..(i + 1)] + (a == b ? c : a) + w.Low[(i + 2)..]);
        }
        var ranked = w.Score(candidates).Where(c => c.Zipf >= 3.5).OrderByDescending(c => c.Zipf).ToList();
        if (ranked.Count == 0 || (ranked.Count > 1 && ranked[0].Zipf - ranked[1].Zipf < 1.0)) return null;
        double targetLm = w.Lm(ranked[0].Text);
        return targetLm >= -2.30
            ? w.Fix("sub", new Pick(ranked[0].Text, ranked[0].Zipf, targetLm - w.CurLm))
            : null;
    }

    /// <summary>Three keys pressed out of order: 'btho' -> 'both', 'ohsuld' -> 'should'.</summary>
    private static DeterministicTypoStages.Fix? Rollover(Word w)
    {
        if (!w.IsUs || w.CurZipf != 0.0 || w.IsMorph) return null;
        string low = w.Low;
        int n = w.Length;
        if (n <= 6 && w.CurLm <= -3.10)
        {
            var rotated = new List<string>();
            for (int i = 1; i < n - 2; i++)
            {
                rotated.Add($"{low[..i]}{low[i + 1]}{low[i + 2]}{low[i]}{low[(i + 3)..]}");
                rotated.Add($"{low[..i]}{low[i + 2]}{low[i]}{low[i + 1]}{low[(i + 3)..]}");
            }
            if (w.Best(w.Score(rotated), 4.8, 1.2, 3.0, 1.35, -2.30) is { } rotation) return w.Fix("rollover", rotation);
        }
        if (w.IsTitle || n < 5 || w.SplitZipf >= 3.3) return null;

        var (minZipf, minDeltaLm, minTargetLm, maxCurLm) = n switch
        {
            5 => (5.2, 1.40, -2.00, -3.50),
            6 => (4.5, 1.10, -2.10, -3.15),
            _ => (4.5, 0.95, -2.10, -2.95),
        };
        if (w.CurLm > maxCurLm) return null;
        var reversed = Enumerable.Range(0, n - 2)
            .Select(i => $"{low[..i]}{low[i + 2]}{low[i + 1]}{low[i]}{low[(i + 3)..]}");
        return w.Best(w.Score(reversed), minZipf, 1.2, minZipf, minDeltaLm, minTargetLm) is { } reversal
            && !w.HasSingleEditRival(reversal.Text, 2.5)
            ? w.Fix("rollover", reversal)
            : null;
    }

    /// <summary>A swap and a missing letter in a word whose ending collapsed: 'referh' -> 'refresh'.</summary>
    private static DeterministicTypoStages.Fix? TranspositionPlusOmission(Word w)
    {
        int n = w.Length;
        string low = w.Low;
        if (!w.IsUs || w.IsTitle || w.CurZipf != 0.0 || n < 6 || w.IsMorph || w.SplitZipf >= 3.0) return null;
        if (w.CurLm > -2.75) return null;
        double typedEnding = EndingLogProb(low);
        if (typedEnding > -9.50) return null;
        if (w.SingleEditPool.Concat(w.NeighbourInserted).Any(c => c.Zipf >= 2.5)) return null;

        // Swapped spellings need not be words themselves, so they are built here without scores.
        var swaps = Enumerable.Range(0, n - 1).Where(i => low[i] != low[i + 1]).Select(i => Swap(low, i)).ToList();
        (string Text, double Zipf, double DeltaLm, double Score)? best = null;
        var scores = new List<(string Text, double Score)>();
        foreach (var candidate in w.Engine.RetrieveAndAlign(low, 32))
        {
            string target = candidate.Word;
            if (target.Length != n + 1 || !target.StartsWith(low[..3], StringComparison.Ordinal) || target[^1] != low[^1]) continue;
            // One swap away from a subsequence of the target, and not a plain omission, is two edits.
            if (IsSubsequence(low, target) || !swaps.Any(s => IsSubsequence(s, target))) continue;
            double targetLm = w.Lm(target);
            double deltaLm = targetLm - w.CurLm;
            double score = targetLm + 0.72 * candidate.Zipf;
            scores.Add((target, score));
            double ending = EndingLogProb(target);
            if (targetLm >= -2.35 && deltaLm >= 0.50 && ending >= -6.50 && ending - typedEnding >= 3.0
                && (best is not { } current || score > current.Score))
            {
                best = (target, candidate.Zipf, deltaLm, score);
            }
        }
        if (best is not { } winner) return null;
        if (scores.Any(s => s.Text != winner.Text && winner.Score - s.Score < 0.50)) return null;
        return w.Fix("edit2", new Pick(winner.Text, winner.Zipf, winner.DeltaLm));

        // Log-probability of the last letter and the end of the word.
        double EndingLogProb(string text) =>
            (text.Length + 1) * w.Lm(text) - (text.Length - 1) * (double)w.Engine.CharLm.PrefixMeanLogProb(text[..^1]);
    }

    /// <summary>Hebrew abbreviations typed without gershayim ('שתפ' for 'שת"פ') are not typos.</summary>
    internal static bool IsUnmarkedHebrewAcronym(string low, TypoEngine engine)
    {
        if (engine.Lexicon.SingleTokenZipf($"{low[..^1]}\"{low[^1]}") >= 2.35) return true;
        return low.Length >= 4 && HebrewProcliticDoubles.Contains(low[0])
            && engine.Lexicon.SingleTokenZipf($"{low[1..^1]}\"{low[^1]}") >= 2.6;
    }

    private static bool HasDoubleSwapRival(Word w, double winnerZipf)
    {
        double best = 0.0;
        for (int i = 0; i < w.Length - 1; i++)
        {
            if (w.Low[i] == w.Low[i + 1]) continue;
            string once = Swap(w.Low, i);
            for (int j = 0; j < once.Length - 1; j++)
            {
                if (once[j] == once[j + 1]) continue;
                string twice = Swap(once, j);
                if (twice != w.Low && !w.Swapped.Any(c => c.Text == twice)) best = Math.Max(best, w.Zipf(twice));
            }
        }
        return best >= winnerZipf || (best >= 5.0 && best >= winnerZipf - 1.0);
    }

    private static double BestOther(IEnumerable<Candidate> pool, string text)
    {
        double best = 0.0;
        foreach (var candidate in pool)
        {
            if (candidate.Text != text) best = Math.Max(best, candidate.Zipf);
        }
        return best;
    }

    private static string Swap(string text, int i) => $"{text[..i]}{text[i + 1]}{text[i]}{text[(i + 2)..]}";

    private static bool IsSubsequence(string small, string big)
    {
        int matched = 0;
        foreach (char c in big)
        {
            if (matched < small.Length && small[matched] == c) matched++;
        }
        return matched == small.Length;
    }

    private readonly record struct Candidate(string Text, double Zipf);

    private readonly record struct Pick(string Text, double Zipf, double DeltaLm);

    /// <summary>
    /// One word under evaluation: its scores and its attested single-edit neighbours. Pools hold
    /// only candidates that are real words, and everything expensive is computed on first use.
    /// </summary>
    private sealed class Word
    {
        private readonly Lazy<double> _curLm;
        private readonly Lazy<double> _splitZipf;
        private readonly Lazy<double> _compoundZipf;
        private readonly Lazy<bool> _isMorph;
        private readonly Lazy<List<Candidate>> _repeated;
        private readonly Lazy<List<Candidate>> _swapped;
        private readonly Lazy<List<Candidate>> _repeatedOrSwapped;
        private readonly Lazy<List<Candidate>> _omitted;
        private readonly Lazy<List<Candidate>> _deleted;
        private readonly Lazy<(List<Candidate> Near, List<Candidate> Far)> _inserted;

        public Word(string layout, string low, bool isTitle, double curZipf, TypoEngine engine)
        {
            Layout = layout;
            Low = low;
            IsTitle = isTitle;
            CurZipf = curZipf;
            Engine = engine;
            HasInnerFinalForm = !IsUs && low[..^1].Any(c => HebrewFinalForms.Contains(c));
            HasFinalFormError = HasInnerFinalForm || (!IsUs && HebrewFormsWithFinals.Contains(low[^1]));
            _curLm = new(() => Lm(low));
            _splitZipf = new(() => TypoFeatureExtractor.BestMissingSpaceSplitZipf(low, engine.Index.WordToZipf));
            _compoundZipf = new(ComputeCompoundZipf);
            _isMorph = new(() => TypoFeatureExtractor.IsValidMorphForm(low, layout, engine.Index.WordToZipf));
            _repeated = new(() => Score(RepeatedSpellings()));
            _swapped = new(() => Score(Enumerable.Range(0, low.Length - 1)
                .Where(i => low[i] != low[i + 1]).Select(i => Swap(low, i))));
            _repeatedOrSwapped = new(() => Repeated.Concat(Swapped).DistinctBy(c => c.Text)
                .Where(c => !TypoFeatureExtractor.IsUsUkSpellingTwin(low, c.Text)).ToList());
            _omitted = new(() => low.Length >= 4 && curZipf <= 2.2 ? Score(OmittedSpellings()) : []);
            _deleted = new(() => Score(Enumerable.Range(0, low.Length).Select(i => low.Remove(i, 1))));
            _inserted = new(SplitInsertions);
        }

        public string Layout { get; }
        public string Low { get; }
        public bool IsTitle { get; }
        public double CurZipf { get; }
        public TypoEngine Engine { get; }
        public bool HasInnerFinalForm { get; }

        /// <summary>A Hebrew final letter inside the word, or a regular form where a final one belongs.</summary>
        public bool HasFinalFormError { get; }

        public int Length => Low.Length;
        public bool IsUs => Layout == "us";
        public double CurLm => _curLm.Value;
        public double SplitZipf => _splitZipf.Value;
        public double CompoundZipf => _compoundZipf.Value;
        public bool IsMorph => _isMorph.Value;
        public bool IsStrongCompound => CurZipf == 0.0 && SplitZipf >= 4.4;
        public bool IsMorphIgnoringCodePrefix =>
            TypoFeatureExtractor.IsValidMorphForm(Low, Layout, Engine.Index.WordToZipf, skipCodeLeadPrefix: true);

        public List<Candidate> Repeated => _repeated.Value;
        public List<Candidate> Swapped => _swapped.Value;
        public List<Candidate> RepeatedOrSwapped => _repeatedOrSwapped.Value;
        public List<Candidate> Omitted => _omitted.Value;
        public List<Candidate> Deleted => _deleted.Value;

        /// <summary>One letter removed where that letter neighbours the key before or after it.</summary>
        public List<Candidate> NeighbourInserted => _inserted.Value.Near;

        /// <summary>One inner letter removed from a long word where no key is a neighbour.</summary>
        public List<Candidate> FarInserted => _inserted.Value.Far;

        public IEnumerable<Candidate> SingleEditPool => Repeated.Concat(Swapped).Concat(Omitted);

        private string Alphabet => IsUs ? EnAlphabet : HeAlphabet;

        public double Zipf(string text) => Engine.Lexicon.SingleTokenZipf(text);

        public double Lm(string text) => Engine.CharLm.MeanLogProb(text);

        public bool Adjacent(char a, char b) => a != b && KeyboardAligner.KeyDistance(a, b, Layout) <= 1.25;

        public List<Candidate> Score(IEnumerable<string> spellings)
        {
            var scored = new List<Candidate>();
            foreach (string spelling in spellings.Distinct(StringComparer.Ordinal))
            {
                if (spelling != Low && Zipf(spelling) is > 0.0 and var zipf) scored.Add(new Candidate(spelling, zipf));
            }
            return scored;
        }

        /// <summary>
        /// Retype's picker: the most frequent candidate, provided it clears the frequency floor, leads
        /// the runner-up and the typed word, and reads more naturally to the character model.
        /// </summary>
        public Pick? Best(
            List<Candidate> pool, double minZipf, double minGap, double minOverCurrent, double minDeltaLm,
            double minTargetLm = double.NegativeInfinity)
        {
            if (pool.Count == 0) return null;
            var best = pool.MaxBy(c => c.Zipf);
            if (best.Zipf < minZipf || (CurZipf > 0.0 && best.Zipf - CurZipf < minOverCurrent)) return null;
            double floor = Math.Min(minZipf, Math.Max(2.5, minZipf - minGap));
            double runnerUp = BestOther(pool, best.Text);
            if (runnerUp >= floor && best.Zipf - runnerUp < minGap) return null;
            double targetLm = Lm(best.Text);
            double deltaLm = targetLm - CurLm;
            return targetLm >= minTargetLm && deltaLm >= minDeltaLm ? new Pick(best.Text, best.Zipf, deltaLm) : null;
        }

        /// <summary>True when another word one edit away is frequent enough to be what was meant.</summary>
        public bool HasSingleEditRival(string target, double floor)
        {
            if (SingleEditPool.Concat(Deleted).Any(c => c.Text != target && c.Zipf >= floor)) return true;
            for (int i = 0; i < Length; i++)
            {
                foreach (char letter in Alphabet)
                {
                    if (letter == Low[i]) continue;
                    string spelling = $"{Low[..i]}{letter}{Low[(i + 1)..]}";
                    if (spelling != target && Zipf(spelling) >= floor) return true;
                }
            }
            return false;
        }

        public DeterministicTypoStages.Fix Fix(string kind, Pick pick)
        {
            string text = IsTitle ? char.ToUpperInvariant(pick.Text[0]) + pick.Text[1..] : pick.Text;
            string reason = string.Create(CultureInfo.InvariantCulture,
                $"typo:{kind}(z:{CurZipf:0.0}->{pick.Zipf:0.0}, Δlm:{pick.DeltaLm:+0.00;-0.00;0.00})");
            return new DeterministicTypoStages.Fix(text, kind, reason, pick.Zipf);
        }

        private IEnumerable<string> RepeatedSpellings()
        {
            for (int i = 0; i < Length - 1; i++)
            {
                if (Low[i] != Low[i + 1]) continue;
                // Two-letter Hebrew proclitics legitimately double the first letter.
                if (!IsUs && i == 0 && HebrewProcliticDoubles.Contains(Low[0]) && Low[2] != Low[0]) continue;
                yield return Low.Remove(i, 1);
            }
        }

        private IEnumerable<string> OmittedSpellings()
        {
            for (int i = 0; i <= Length; i++)
            {
                foreach (char letter in Alphabet) yield return $"{Low[..i]}{letter}{Low[i..]}";
            }
        }

        private (List<Candidate> Near, List<Candidate> Far) SplitInsertions()
        {
            bool eligible = CurZipf == 0.0 && (Length >= 5 || (!IsUs && Length == 4));
            if (!eligible) return ([], []);
            var near = new List<string>();
            var far = new List<string>();
            for (int i = 1; i < Length; i++)
            {
                bool last = i == Length - 1;
                if (IsUs && last && Low[i] == 's') continue;
                string spelling = Low.Remove(i, 1);
                if (Adjacent(Low[i], Low[i - 1]) || (!last && Adjacent(Low[i], Low[i + 1]))) near.Add(spelling);
                else if (Length >= 8 && !last && (IsUs || HasInnerFinalForm)) far.Add(spelling);
            }
            var known = Repeated.Concat(Swapped).Select(c => c.Text).ToHashSet(StringComparer.Ordinal);
            var nearScored = Score(near.Where(s => !known.Contains(s)));
            known.UnionWith(nearScored.Select(c => c.Text));
            return (nearScored, Score(far.Where(s => !known.Contains(s))));
        }

        /// <summary>Strength of an unlisted two-word compound such as 'wireguard', or a stem plus a tech suffix.</summary>
        private double ComputeCompoundZipf()
        {
            if (!IsUs || Length < 6) return 0.0;
            double best = 0.0;
            for (int i = 3; i <= Length - 3; i++)
            {
                double weaker = Math.Min(Zipf(Low[..i]), Zipf(Low[i..]));
                if (weaker >= 3.8) best = Math.Max(best, weaker - 0.3);
            }
            foreach (string suffix in TechSuffixes)
            {
                if (Length < suffix.Length + 4 || !Low.EndsWith(suffix, StringComparison.Ordinal)) continue;
                double stem = Zipf(Low[..^suffix.Length]);
                if (stem >= 3.8) best = Math.Max(best, stem - 0.3);
            }
            return best;
        }
    }
}
