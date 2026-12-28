using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>A candidate the sentence supports, with the evidence it was accepted on.</summary>
internal readonly record struct ContextPick(string Target, double Zipf, double LogProb, double Gain, double Margin);

/// <summary>
/// The parts of retype's context rules (v0.3.9, <c>resolve_oov</c>, <c>resolve_trigram</c> and the
/// short-word resolvers) that weigh candidates with the context language model. Every threshold is
/// retype's. A gain is how much more likely the candidate is than the typed word, and a margin is
/// its lead over the next candidate, both in log-probability.
/// </summary>
internal static class ContextWordResolver
{
    private const string EnAlphabet = "abcdefghijklmnopqrstuvwxyz";
    private const string HebrewFinalForms = "ךםןףץ";
    private const double None = double.NegativeInfinity;

    /// <summary>Candidates for a word no dictionary knows, judged on the words before it.</summary>
    public static ContextPick? ResolveUnknown(
        string layout, IReadOnlyList<string> preceding, string typed, double otherLayoutZipf,
        TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        int length = typed.Length;
        if (preceding.Count == 0 || length < 4 || otherLayoutZipf >= 2.5 || engine.Lexicon.IsCommonPrefix(typed))
        {
            return null;
        }
        bool us = layout == "us";
        double curZipf = engine.Lexicon.SingleTokenZipf(typed);
        bool hebrewRare = !us && curZipf is > 0.0 and <= 1.65 && typed.All(IsHebrewLetter);
        bool hebrewFinalInside = !us && curZipf <= 1.65 && HasMisplacedFinalForm(typed, engine);
        bool rareSwap = us && length is 5 or 6 && curZipf is > 0.0 and <= 1.65 && typed.All(char.IsAsciiLetterLower);
        if (us ? curZipf > 0.0 && !rareSwap && (length < 7 || curZipf > 1.9)
            : (curZipf > 0.0 || length == 4) && !hebrewRare && !hebrewFinalInside)
        {
            return null;
        }

        var wordToZipf = engine.Index.WordToZipf;
        var split = TypoFeatureExtractor.BestMissingSpaceSplit(typed, wordToZipf);
        if (split.Zipf >= 3.3 && !(us && (split.Zipf < 5.5 || rareSwap))) return null;

        // Two neighbouring keys struck together at the start, where dropping either leaves a word.
        string withoutFirst = typed[1..];
        string withoutSecond = typed.Remove(1, 1);
        bool leadPair = us && curZipf == 0.0 && length >= 5 && typed[0] != typed[1]
            && KeyboardAligner.KeyDistance(typed[0], typed[1], layout) <= 1.45
            && engine.Index.ZipfOf(withoutFirst) >= 4.0 && engine.Index.ZipfOf(withoutSecond) >= 4.0;
        if (!rareSwap && TypoFeatureExtractor.IsValidMorphForm(typed, layout, wordToZipf, leadPair)) return null;

        var ranked = engine.RetrieveAndAlign(typed, 14).Take(6).Where(c => length > 4 || c.Align.DlOps == 1
            || (us && c.Align.Rot3Cnt == 1 && c.Word.Length == 4)).ToList();
        if (ranked.Count == 0) return null;
        double[] logProbs = contextLm.ScoreCandidates(preceding, [typed, .. ranked.Select(c => c.Word)]);
        var scored = ranked
            .Select((c, i) => (Candidate: c, LogProb: logProbs[i + 1],
                Score: logProbs[i + 1] + 1.15 * c.Zipf - 6.5 * c.Align.Cost))
            .OrderByDescending(c => c.Score).ToList();
        var best = scored[0];
        var align = best.Candidate.Align;

        // A clean one-edit word that lost only because the small context model has not seen it.
        if (align.DlOps >= 2 && scored.Skip(1).Any(c =>
            c.Candidate.Align.DlOps == 1 && c.Candidate.Zipf >= 3.0 && c.Candidate.Align.Cost + 0.35 <= align.Cost))
        {
            return null;
        }
        // "ithink" is a missing space, not a misspelling.
        if (us && curZipf == 0.0 && align.DlOps >= 2 && length >= 6 && typed[0] == 'i'
            && typed.All(char.IsAsciiLetterLower) && engine.Lexicon.SingleTokenZipf(withoutFirst) >= 3.5)
        {
            return null;
        }

        var evidence = new Evidence(
            typed, curZipf, best.Candidate, best.LogProb, best.LogProb - logProbs[0], best.Score - logProbs[0],
            best.Score - (scored.Count > 1 ? scored[1].Score : -99.0), engine);
        bool accepted;
        if (!us)
        {
            accepted = AcceptHebrew(evidence, hebrewRare, hebrewFinalInside, otherLayoutZipf);
        }
        else if (split.Zipf >= 3.3 && rareSwap)
        {
            accepted = evidence.IsSwap && best.Candidate.Zipf - curZipf >= 4.0
                && evidence.Clears(5.5, -7.0, 7.0, 10.0, 8.0) && evidence.DeltaLm >= 0.60
                && best.LogProb - SplitLogProb() >= 3.5;
        }
        else if (split.Zipf >= 3.3 && !PrefersWordOverSplit(evidence, split.Zipf, SplitLogProb))
        {
            accepted = false;
        }
        else if (leadPair)
        {
            string target = best.Candidate.Word;
            if (align.DlOps != 1 || (target != withoutFirst && target != withoutSecond)) return null;
            string rival = target == withoutFirst ? withoutSecond : withoutFirst;
            int known = scored.FindIndex(c => c.Candidate.Word == rival);
            double rivalLogProb = known >= 0
                ? scored[known].LogProb
                : contextLm.ScoreCandidates(preceding, [rival])[0];
            accepted = evidence.Clears(None, -7.8, 11.5, 11.5, 3.5) && best.LogProb - rivalLogProb >= 3.5;
        }
        else
        {
            accepted = AcceptEnglish(evidence, rareSwap);
        }
        return accepted
            ? new ContextPick(best.Candidate.Word, best.Candidate.Zipf, best.LogProb, evidence.Gain, evidence.Margin)
            : null;

        double SplitLogProb() => contextLm.ScoreCandidates(preceding, [split.Left], [split.Right])[0];
    }

    /// <summary>
    /// The word before the committed one, judged on both sides. Covers short swaps, a missing double
    /// letter, and real words that are one slip away from the word the sentence needs.
    /// </summary>
    /// <param name="followsCleanWord">False when punctuation or code stands before the word.</param>
    public static ContextPick? ResolvePrevious(
        string layout, List<string> earlier, bool followsCleanWord, string typed, string next,
        TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        if (layout == "us")
        {
            var near = new BothSides(earlier.TakeLast(3).ToList(), typed, next, engine, contextLm);
            var pick = typed.Length switch
            {
                4 => MissingDouble(near),
                3 when followsCleanWord => ThreeLetterSwap(near),
                2 when followsCleanWord => TwoLetterSwap(near),
                _ => null,
            };
            if (pick is not null) return pick;
        }
        if (earlier.Count == 0) return null;
        var sides = new BothSides(earlier.TakeLast(4).ToList(), typed, next, engine, contextLm);
        if (layout == "il" && typed.Length == 2) return HebrewTwoLetterSwap(sides);
        if (typed.Length is < 3 or > 6 || sides.Zipf is 0.0 or >= 5.6) return null;
        return SlippedWord(sides, layout) ?? (layout == "us" ? RepeatOrNeighbour(sides) : null);
    }

    /// <summary>True when a word that also splits in two reads far better as one misspelled word.</summary>
    private static bool PrefersWordOverSplit(Evidence e, double splitZipf, Func<double> splitLogProb)
    {
        var align = e.Align;
        bool omission = splitZipf < 4.6 && align.DlOps == 1 && align.DelCnt == 1;
        bool repeat = splitZipf < 5.5 && e.IsRepeatedLetter;
        bool swap = e.Length >= 6 && splitZipf < 4.6 && e.IsSwap;
        bool twoOmissions = e.Length >= 7 && splitZipf < 5.0 && align.DlOps == 2 && align.DelCnt == 2;
        if (!(omission || repeat || swap || twoOmissions)) return false;
        double minLead = repeat ? (splitZipf >= 4.6 ? 7.0 : 5.0)
            : omission && e.Length == 4 && splitZipf < 4.2 ? 4.5
            : twoOmissions ? 8.5
            : 10.0;
        if (swap && !e.Clears(None, -15.0, 5.0, 5.0, 4.0)) return false;
        if (twoOmissions && !e.Clears(None, -10.0, 12.0, 10.0, 7.0)) return false;
        return e.LogProb - splitLogProb() >= minLead;
    }

    private static bool AcceptEnglish(Evidence e, bool rareSwap)
    {
        var align = e.Align;
        string typed = e.Typed, target = e.Target;
        bool unknown = e.CurZipf == 0.0;

        // A later letter struck first ("nand" for "and").
        if (unknown && target.Length >= 3 && typed[1..] == target && target[1..].Contains(typed[0]) && align.DlOps == 1
            && e.Clears(5.75, -9.5, 7.0, 7.0, 6.0) && e.CurLm <= -2.75 && e.DeltaLm >= 0.60)
        {
            return true;
        }
        if (unknown && e.Length == 4)
        {
            if (target.Length == 4 && e.IsSwap && e.Clears(2.8, -9.8, 10.5, 11.0, 4.5)
                && e.CurLm <= -3.70 && e.DeltaLm >= 1.20 && !HasDoubleSwapRival(e))
            {
                return true;
            }
            if (target.Length == 4 && align.Rot3Cnt == 1 && IsAnagram(typed, target)
                && e.Clears(6.0, -6.5, 12.0, 14.0, 3.0) && e.CurLm <= -3.40 && e.DeltaLm >= 1.20)
            {
                return true;
            }
            // "slve": one inner letter missing.
            if (target.Length == 5 && align.DlOps == 1 && align.DelCnt == 1 && typed[0] == target[0] && typed[3] == target[4]
                && e.Clears(4.2, -13.0, 4.2, None, 2.5) && e.DeltaLm >= 0.75)
            {
                return true;
            }
            // "yhou": a neighbouring key caught on the way.
            if (target.Length == 3 && align.DlOps == 1 && align.InsAdj + align.InsDblAdj == 1 && align.Cost <= 0.65
                && e.Clears(6.0, -7.0, 10.0, 10.0, 3.5) && e.DeltaLm >= 0.80)
            {
                return true;
            }
        }

        if (e.Length < 5 || target.Length < 4 || (e.Length == 5 && align.DlOps > 1)) return false;
        if (typed[^1] == 's' && typed[..^1] == target) return false;
        if (typed[1..] == target && KeyboardAligner.KeyDistance(typed[0], target[0], "us") > 1.45) return false;

        if (unknown && e.Length <= 6 && e.IsRepeatedLetter && e.Clears(5.0, -9.5, 7.0, 9.0, 5.0) && e.DeltaLm >= 0.15)
        {
            return true;
        }
        if (rareSwap)
        {
            return e.IsSwap && e.ZipfLead >= 3.5 && e.Clears(5.0, -7.0, 10.0, 10.0, 6.0) && e.DeltaLm >= 0.45;
        }
        // A short word that already reads like English may be a name or a rare word.
        if (e.Length <= 6 && e.CurLm > -2.55)
        {
            return e.Length == 6 && unknown && e.IsSwap && e.CurLm <= -2.30 && e.DeltaLm >= 0.30
                && e.Clears(4.5, -10.0, 8.0, 8.0, 6.0);
        }
        if (!unknown) return AcceptRareEnglish(e);

        if (e.Length == 6 && target.Length == 7 && align.DlOps == 2 && align.DelCnt == 1 && e.Swaps == 1
            && align.Cost <= 1.35 && e.Clears(4.5, -10.5, 10.0, 10.0, 3.0) && e.CurLm <= -2.70 && e.DeltaLm >= 1.0)
        {
            return true;
        }
        if (align.DlOps >= 3 && !AllowsManyEdits(e)) return false;
        double maxCost = e.Length <= 6 ? 0.95 : e.Length <= 9 ? 1.85 : 2.25;
        if (align.Cost > maxCost || (e.Length <= 8 && (align.SubFar > 0 || align.InsFar > 0))) return false;
        return e.Clears(3.3, e.Length <= 9 ? -18.0 : -21.5, 1.9, 1.5, 2.4);
    }

    private static bool AllowsManyEdits(Evidence e)
    {
        if (e.Length < 8 || e.Target.Length < 6 || (e.Align.Cost > 1.70 && e.Length < 9) || e.Gain < 8.0) return false;
        bool overwhelming = e.Length >= 11 && e.CurLm <= -2.85 && e.LogProb >= -15.0 && e.Gain >= 25.0 && e.Margin >= 8.0;
        if (e.DeltaLm < (overwhelming ? 0.65 : 0.80)) return false;
        return e.CurLm <= -2.85 || (e.Length >= 9 && e.DeltaLm >= 1.20 && e.Gain >= 15.0);
    }

    /// <summary>A long word the lexicon has seen only as web noise.</summary>
    private static bool AcceptRareEnglish(Evidence e)
    {
        bool omission = e.Align.DlOps == 1 && e.Align.DelCnt == 1;
        if (omission && e.Length == 7)
        {
            return e.CurZipf <= 1.5 && e.ZipfLead >= 3.3 && e.Clears(4.5, -12.0, 10.0, 10.0, 6.0) && e.DeltaLm >= 0.35;
        }
        if (!(omission || e.IsSwap) || e.ZipfLead < 2.8 || !e.Clears(4.2, -15.0, 5.0, 5.0, 5.0)) return false;
        if (e.DeltaLm >= 0.25) return true;
        return e.IsSwap && e.ZipfLead >= 3.0 && e.Clears(4.4, -12.0, 9.0, 9.0, 7.0)
            && !(e.Typed.EndsWith("ise", StringComparison.Ordinal) && e.Target.EndsWith("ies", StringComparison.Ordinal));
    }

    private static bool AcceptHebrew(Evidence e, bool rare, bool finalInside, double otherLayoutZipf)
    {
        var align = e.Align;
        if ((e.Length < 5 && !(rare || finalInside)) || e.Target.Length < 4 || (e.Length == 5 && align.DlOps > 1)) return false;

        if (finalInside && !e.Target[..^1].Any(IsFinalForm) && align.DlOps == 1 && align.SubAdj + align.SofitCnt == 1
            && align.Cost <= 0.60 && e.ZipfLead >= 3.0 && otherLayoutZipf < 2.0
            && e.Clears(4.5, -10.0, 5.2, 6.0, 5.0) && e.DeltaLm >= 0.80)
        {
            return true;
        }
        if (e.CurZipf > 0.0)
        {
            return rare && e.IsSwap && e.ZipfLead >= 4.0 && e.Clears(5.3, -10.0, 5.2, 6.0, 5.0)
                && !SingleWordTypoStages.IsUnmarkedHebrewAcronym(e.Typed, e.Engine) && e.DeltaLm >= 0.25;
        }
        if (align.SubFar > 0 || align.InsFar > 0) return false;
        if (align.DlOps <= 1 && align.Cost <= 0.70 && e.Clears(3.8, -15.5, 3.5, 3.5, 3.5)) return true;
        return e.Length >= 6 && align.DlOps == 2 && align.Cost <= 1.05 && e.Swaps >= 1 && align.DelCnt == 0
            && e.Clears(5.2, -12.5, 12.0, 12.0, 6.0) && e.CurLm <= -3.30;
    }

    /// <summary>"wel you": a four-letter rarity that needs its middle letter doubled.</summary>
    private static ContextPick? MissingDouble(BothSides s)
    {
        if (!s.IsLetters || s.Zipf is <= 0.0 or > 2.2) return null;
        var targets = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i <= 2; i++)
        {
            string doubled = s.Typed.Insert(i, s.Typed[i].ToString());
            if (s.ZipfOf(doubled) is >= 5.0 and var zipf && zipf - s.Zipf >= 2.8) targets.Add(doubled);
        }
        if (targets.Count == 0) return null;
        return s.Weigh(targets.Union(s.OneEditWords(3.5)), targets.Contains) is { } w
            && w.LogProb >= -12.0 && w.Gain >= 8.0 && w.Margin >= 3.5 && w.LeftGain >= 4.5 && w.RightGain >= 2.5
            ? s.Pick(w)
            : null;
    }

    /// <summary>"hte", "adn": three letters with two swapped.</summary>
    private static ContextPick? ThreeLetterSwap(BothSides s)
    {
        if (!s.IsLetters || s.Zipf is <= 0.0 or > 2.95) return null;
        var swaps = Swaps(s.Typed)
            .Where(w => s.ZipfOf(w) is >= 5.80 and var zipf && zipf - s.Zipf >= 3.00).ToHashSet(StringComparer.Ordinal);
        if (swaps.Count == 0) return null;
        double curLm = s.Lm(s.Typed);
        if (curLm > -2.80) return null;
        swaps.RemoveWhere(w => s.Lm(w) - curLm < 0.70);
        if (swaps.Count == 0) return null;

        var rivals = new HashSet<string>(swaps, StringComparer.Ordinal);
        for (int i = 0; i < 3; i++)
        {
            string shorter = s.Typed.Remove(i, 1);
            if (s.IndexZipf(shorter) >= 3.5 || s.ZipfOf(shorter) >= 3.5) rivals.Add(shorter);
            foreach (char letter in EnAlphabet)
            {
                string changed = $"{s.Typed[..i]}{letter}{s.Typed[(i + 1)..]}";
                if (changed != s.Typed && s.IndexZipf(changed) >= 3.5) rivals.Add(changed);
            }
        }
        rivals.UnionWith(Swaps(s.Typed).Where(w => s.IndexZipf(w) >= 3.5));
        rivals.UnionWith(s.OneEditWords(3.5).Where(w => w.Length == 4));
        if (s.Weigh(rivals, swaps.Contains) is not { } w || w.LeftGain < 10.5 || w.Margin < 3.5) return null;
        bool accepted = s.Earlier.Count == 0
            ? w.LogProb >= -12.0 && w.LeftLogProb >= -5.5 && w.Gain >= 15.0 && w.RightGain >= 3.5
            : w.LogProb >= -12.5 && w.LeftLogProb >= -5.8 && w.Gain >= 14.5 && w.RightGain >= 2.2;
        return accepted ? s.Pick(w) : null;
    }

    /// <summary>"fo people": a two-letter function word typed backwards.</summary>
    private static ContextPick? TwoLetterSwap(BothSides s)
    {
        if (!s.IsLetters) return null;
        string target = $"{s.Typed[1]}{s.Typed[0]}";
        if (target == s.Typed || !ContextPhraseTables.TwoLetterFunctionWords.Contains(target)) return null;
        if (s.Zipf is <= 0.0 or > 3.65 || s.ZipfOf(target) - s.Zipf < 2.90) return null;
        var rivals = s.OneEditWords(3.5).Append(target)
            .Concat(s.Typed.Where(c => c is 'a' or 'i').Select(c => c.ToString()));
        if (s.Weigh(rivals, w => w == target) is not { } w || w.LeftLogProb < -4.5 || w.Margin < 8.0) return null;
        bool accepted = s.Earlier.Count == 0
            ? w.LogProb >= -9.0 && w.Gain >= 14.5 && w.LeftGain >= 9.5 && w.RightGain >= 4.5
            : w.LogProb >= -8.8 && w.Gain >= 13.8 && w.LeftGain >= 9.0 && w.RightGain >= 4.2;
        return accepted ? s.Pick(w) : null;
    }

    /// <summary>'לש' for 'של'.</summary>
    private static ContextPick? HebrewTwoLetterSwap(BothSides s)
    {
        if (!s.Typed.All(c => IsHebrewLetter(c) && !IsFinalForm(c)) || s.Typed[0] == s.Typed[1]) return null;
        string target = $"{s.Typed[1]}{s.Typed[0]}";
        double zipf = s.ZipfOf(target);
        if (s.Zipf is <= 0.0 or > 4.3 || zipf < 6.0 || zipf - s.Zipf < 2.5) return null;
        return s.Weigh(s.OneEditWords(4.0).Append(target), w => w == target) is { } w
            && w.LogProb >= -10.5 && w.Gain >= 10.8 && w.LeftGain >= 3.0 && w.RightGain >= 5.0 && w.Margin >= 3.0
            ? s.Pick(w)
            : null;
    }

    /// <summary>A word one cheap slip away from a far more common one ("where ware you", "link top it").</summary>
    private static ContextPick? SlippedWord(BothSides s, string layout)
    {
        bool us = layout == "us";
        int length = s.Typed.Length;
        double minLead = s.Zipf >= 5.0 ? 1.5 : 2.0;
        var standard = new List<(TypoCandidate Candidate, bool Standard)>();
        var strongSwaps = new List<(TypoCandidate Candidate, bool Standard)>();
        foreach (var (word, zipf) in s.Engine.Index.Retrieve(s.Typed, 14))
        {
            double lead = zipf - s.Zipf;
            if (zipf >= 5.5 && lead >= minLead)
            {
                var align = KeyboardAligner.Align(s.Typed, word, layout);
                int swaps = align.SwapXhand + align.SwapShand;
                bool slip = align.DlOps == 1 && swaps + align.InsAdj + align.InsDblAdj == 1 && align.Cost <= 0.60;
                bool omission = align.DlOps == 1 && align.DelCnt == 1 && align.Cost <= 0.90
                    && length >= 4 && s.Zipf <= 2.5 && lead >= 3.0;
                bool doubleSwap = us && s.Zipf <= 2.0 && length >= 4 && align.DlOps == 2 && swaps == 2
                    && align.Cost <= 1.05 && zipf >= 5.8 && lead >= 3.8 && IsAnagram(s.Typed, word);
                bool echo = us && s.Zipf <= 1.8 && length >= 4 && length == word.Length + 1 && zipf >= 6.0 && lead >= 4.2
                    && align.DlOps == 1 && align.InsEcho == 1 && align.Cost <= 0.75 && IsLoneEcho(s.Typed, word);
                if (slip || omission || doubleSwap || echo) standard.Add((new TypoCandidate(word, zipf, align), !echo));
            }
            else if (length >= 4 && zipf >= 5.0 && lead >= 1.5)
            {
                var align = KeyboardAligner.Align(s.Typed, word, layout);
                if (align.DlOps == 1 && align.SwapXhand + align.SwapShand == 1 && align.Cost <= 0.60)
                {
                    strongSwaps.Add((new TypoCandidate(word, zipf, align), false));
                }
            }
        }

        var pool = standard.Concat(strongSwaps).Take(5).ToDictionary(c => c.Candidate.Word, StringComparer.Ordinal);
        if (pool.Count == 0 || s.Weigh(pool.Keys, _ => true, word => 2.0 * pool[word].Candidate.Align.Cost) is not { } w)
        {
            return null;
        }
        var (best, isStandard) = pool[w.Word];
        double bestLead = best.Zipf - s.Zipf;
        bool oneEdit = best.Align.DlOps == 1;
        bool isSwap = oneEdit && best.Align.SwapXhand + best.Align.SwapShand == 1;
        bool accepted;
        if (isStandard)
        {
            accepted = (oneEdit && w.Gain >= 10.2 && w.LogProb >= (us ? -9.8 : -9.2) && w.Margin >= 2.5
                    && w.LeftGain >= 5.5 && w.RightGain >= 1.5)
                || (s.Zipf <= 2.0 && bestLead >= 3.0 && w.Gain >= 11.5 && w.Margin >= 4.0
                    && w.LeftLogProb >= -8.0 && w.LeftGain >= 7.0 && w.RightGain >= 2.0)
                || (us && isSwap && length >= 4 && s.Zipf <= 2.8 && bestLead >= 3.0 && w.Gain >= 11.0 && w.Margin >= 3.0
                    && w.LeftLogProb >= -8.5 && w.LeftGain >= 7.5 && w.RightGain >= 3.0
                    && s.Lm(s.Typed) <= -3.20 && s.Lm(w.Word) - s.Lm(s.Typed) >= 1.0);
        }
        else
        {
            accepted = (isSwap && w.LogProb >= -8.5 && w.Gain >= 18.0 && w.Margin >= 4.0
                    && w.LeftGain >= 8.0 && w.RightGain >= 8.0)
                || (us && oneEdit && best.Align.InsEcho == 1 && s.Zipf <= 1.8 && best.Zipf >= 6.0 && bestLead >= 4.2
                    && w.Gain >= 14.0 && w.Margin >= 4.0 && w.LeftLogProb >= -4.5 && w.LeftGain >= 9.0 && w.RightGain >= 2.5);
        }
        return accepted ? s.Pick(w) : null;
    }

    /// <summary>A doubled letter ("iss" for "is") or a neighbouring key ("sas" for "was").</summary>
    private static ContextPick? RepeatOrNeighbour(BothSides s)
    {
        string typed = s.Typed;
        var repeats = new HashSet<string>(StringComparer.Ordinal);
        var neighbours = new HashSet<string>(StringComparer.Ordinal);
        var pool = new List<string>();
        foreach (var candidate in s.OneEdit(3.5))
        {
            string word = candidate.Word;
            pool.Add(word);
            double lead = candidate.Zipf - s.Zipf;
            if (candidate.Align.DlOps != 1) continue;
            if (s.Earlier.Count >= 2 && typed.Length == 3 && typed is not ("soo" or "noo") && candidate.Zipf >= 5.5
                && lead >= 2.0 && IsRepeat(typed, word))
            {
                repeats.Add(word);
            }
            else if (s.Zipf <= 4.2 && word.Length == typed.Length && candidate.Zipf >= 5.7 && lead >= 2.2
                && candidate.Align.SubAdj == 1)
            {
                neighbours.Add(word);
            }
        }
        if (repeats.Count + neighbours.Count == 0) return null;
        if (s.Weigh(pool, w => repeats.Contains(w) || neighbours.Contains(w)) is not { } w) return null;
        bool accepted;
        if (repeats.Contains(w.Word))
        {
            accepted = w.LogProb >= -8.5 && w.LeftLogProb >= -5.2 && w.Gain >= 15.5 && w.LeftGain >= 5.0
                && w.RightGain >= 8.5 && w.Margin >= 3.5;
        }
        else
        {
            accepted = w.LogProb >= -8.8
                && ((s.IndexZipf(w.Word) >= 6.0 && w.LeftLogProb >= -4.8 && w.Gain >= 12.5 && w.LeftGain >= 7.5
                        && w.RightGain >= 2.5 && w.Margin >= 3.5)
                    || (w.LeftLogProb >= -5.2 && w.Gain >= 13.5 && w.LeftGain >= 10.0
                        && w.RightGain >= 2.0 && w.Margin >= 4.0));
        }
        return accepted ? s.Pick(w) : null;
    }

    private static bool HasMisplacedFinalForm(string typed, TypoEngine engine)
    {
        if (!typed.All(IsHebrewLetter) || !typed[..^1].Any(IsFinalForm)) return false;
        for (int i = 0; i < typed.Length - 1; i++)
        {
            if (!IsFinalForm(typed[i])) continue;
            if (typed[i] == typed[i + 1]) return false;
            // Two real words with the space missing between them.
            if (i > 0 && typed.Length - (i + 1) >= 2 && engine.Lexicon.SingleTokenZipf(typed[..(i + 1)]) >= 3.5
                && engine.Lexicon.SingleTokenZipf(typed[(i + 1)..]) >= 3.5)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>True when swapping twice gives a word about as common, so one swap is a guess.</summary>
    private static bool HasDoubleSwapRival(Evidence e)
    {
        var once = Swaps(e.Typed).ToHashSet(StringComparer.Ordinal);
        double rival = once.SelectMany(Swaps).Where(w => w != e.Typed && !once.Contains(w))
            .Select(e.Engine.Lexicon.SingleTokenZipf).DefaultIfEmpty(0.0).Max();
        return rival >= e.Zipf || (rival >= 5.0 && rival >= e.Zipf - 1.0);
    }

    private static IEnumerable<string> Swaps(string text)
    {
        for (int i = 0; i < text.Length - 1; i++)
        {
            if (text[i] != text[i + 1]) yield return $"{text[..i]}{text[i + 1]}{text[i]}{text[(i + 2)..]}";
        }
    }

    private static bool IsAnagram(string a, string b) => a.Length == b.Length && a.Order().SequenceEqual(b.Order());

    /// <summary>True when removing one of two equal neighbouring letters gives the word.</summary>
    private static bool IsRepeat(string typed, string word)
    {
        for (int i = 0; i < typed.Length - 1; i++)
        {
            if (typed[i] == typed[i + 1] && typed.Remove(i, 1) == word) return true;
        }
        return false;
    }

    /// <summary>True when the extra letter does not sit beside its double.</summary>
    private static bool IsLoneEcho(string typed, string word)
    {
        for (int i = 0; i < typed.Length; i++)
        {
            if (typed.Remove(i, 1) == word && (i == 0 || typed[i] != typed[i - 1])
                && (i + 1 == typed.Length || typed[i] != typed[i + 1]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsHebrewLetter(char c) => c is >= '\u05d0' and <= '\u05ea';

    private static bool IsFinalForm(char c) => HebrewFinalForms.Contains(c);

    /// <summary>The best candidate for an unknown word and everything measured about it.</summary>
    private sealed class Evidence(
        string typed, double curZipf, TypoCandidate candidate, double logProb, double gain, double noisyGain,
        double margin, TypoEngine engine)
    {
        private readonly Lazy<double> _curLm = new(() => engine.CharLm.MeanLogProb(typed));
        private readonly Lazy<double> _targetLm = new(() => engine.CharLm.MeanLogProb(candidate.Word));

        public string Typed => typed;
        public int Length => typed.Length;
        public double CurZipf => curZipf;
        public string Target => candidate.Word;
        public double Zipf => candidate.Zipf;
        public double ZipfLead => candidate.Zipf - curZipf;
        public AlignResult Align => candidate.Align;
        public double LogProb => logProb;
        public double Gain => gain;
        public double Margin => margin;
        public TypoEngine Engine => engine;
        public double CurLm => _curLm.Value;
        public double DeltaLm => _targetLm.Value - _curLm.Value;
        public int Swaps => Align.SwapXhand + Align.SwapShand;
        public bool IsSwap => Align.DlOps == 1 && Swaps == 1;
        public bool IsRepeatedLetter => Align.DlOps == 1 && IsRepeat(typed, candidate.Word);

        /// <param name="minNoisyGain">Floor for the gain after frequency and keyboard cost are counted.</param>
        public bool Clears(double minZipf, double minLogProb, double minGain, double minNoisyGain, double minMargin) =>
            candidate.Zipf >= minZipf && logProb >= minLogProb && gain >= minGain && noisyGain >= minNoisyGain
            && margin >= minMargin;
    }

    /// <summary>What the words on each side say about one candidate.</summary>
    private readonly record struct Weighed(
        string Word, double LogProb, double Gain, double Margin, double LeftLogProb, double LeftGain, double RightGain);

    /// <summary>One word between the words before it and the word after it.</summary>
    private sealed class BothSides(
        List<string> earlier, string typed, string next, TypoEngine engine, ContextGruLanguageModel contextLm)
    {
        public List<string> Earlier => earlier;
        public string Typed => typed;
        public TypoEngine Engine => engine;
        public double Zipf { get; } = engine.Lexicon.SingleTokenZipf(typed);
        public bool IsLetters => typed.All(char.IsAsciiLetterLower);

        public double ZipfOf(string word) => engine.Lexicon.SingleTokenZipf(word);

        public double IndexZipf(string word) => engine.Index.ZipfOf(word);

        public double Lm(string word) => engine.CharLm.MeanLogProb(word);

        public IEnumerable<TypoCandidate> OneEdit(double minZipf) => engine.Index.Retrieve(typed, 24)
            .Where(c => c.Word != typed && c.Zipf >= minZipf)
            .Select(c => new TypoCandidate(c.Word, c.Zipf, KeyboardAligner.Align(typed, c.Word, engine.Layout)))
            .Where(c => c.Align.DlOps <= 1);

        public IEnumerable<string> OneEditWords(double minZipf) => OneEdit(minZipf).Select(c => c.Word);

        /// <summary>
        /// Scores every candidate with both sides in view, then how much each side adds on its own.
        /// Null when the winner is not one of the allowed targets.
        /// </summary>
        public Weighed? Weigh(
            IEnumerable<string> candidates, Func<string, bool> isTarget, Func<string, double>? penalty = null)
        {
            var words = candidates.Distinct(StringComparer.Ordinal).ToList();
            double[] both = contextLm.ScoreCandidates(earlier, [typed, .. words], [next]);
            var ranked = words
                .Select((word, i) => (Word: word, LogProb: both[i + 1], Score: both[i + 1] - (penalty?.Invoke(word) ?? 0.0)))
                .OrderByDescending(c => c.Score).ToList();
            var best = ranked[0];
            if (!isTarget(best.Word)) return null;
            double[] left = contextLm.ScoreCandidates(earlier, [typed, best.Word]);
            double gain = best.LogProb - both[0];
            double leftGain = left[1] - left[0];
            return new Weighed(
                best.Word, best.LogProb, gain, best.Score - (ranked.Count > 1 ? ranked[1].Score : -99.0),
                left[1], leftGain, gain - leftGain);
        }

        public ContextPick Pick(Weighed w) => new(w.Word, ZipfOf(w.Word), w.LogProb, w.Gain, w.Margin);
    }
}
