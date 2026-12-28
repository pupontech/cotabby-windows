namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// Retype's curated phrase tables (v0.3.9, <c>detector_space_ctx.rs</c>): misspellings whose fix
/// depends on the word next to them, such as "i thnk" (think) against "thnk you" (thank).
/// </summary>
internal static class ContextPhraseTables
{
    private readonly record struct Rule(string Target, HashSet<string> Neighbours);

    /// <summary>Typed word, fix, and the previous words that settle it.</summary>
    private static readonly Dictionary<string, Rule[]> EnglishAfter = Build(
    [
        ("thnk", "think",
            "i we you they don't didn't can't cannot would should will might may must just really " +
            "still also always never even only to not"),
        ("thinkg", "think", "i we you they don't didn't can't cannot would should will might may must to"),
        ("thinkg", "thing",
            "a the this that one some any every each same only other another good bad great best " +
            "worst whole first last next main big weird"),
        ("fadt", "fast", "as so too very really pretty super how type typing run running move moving go going"),
        ("fadt", "fact", "in the a this that"),
        ("onf", "of",
            "beginning end middle top bottom front back side part parts kind kinds sort sorts lot " +
            "lots out most some all none one both each half instead because full aware tired sure " +
            "proud afraid list number set pair group couple rest way size cost price rate level state " +
            "case point sense lack loss type types time years days weeks"),
        ("loko", "look", "u you"),
        ("fromp", "from", "this"),
        ("ata", "at a", "one"),
        ("vwindow", "window", "hour"),
        ("egenerate", "regenerate", "good"),
        ("fomr", "from", "club"),
        ("fater", "after", "appear"),
        ("fromally", "formally", "is"),
        ("odnnt", "don't", "i"),
        ("emila", "email", "an via unread incoming confirmation verification notification spam phishing forwarded"),
        ("yu", "you",
            "for thank thanks do did can could would should will are were if when so hope see tell " +
            "give send help miss love hate ask asked told gave sent with about to before after how " +
            "why what where who unless until because"),
        ("ou", "you",
            "thank thanks do did can could would should will hope miss love hate told unless until " +
            "because"),
        ("se", "see",
            "i we you they can can't cannot don't didn't will won't would could should let's might " +
            "may must ever never always also just still go come"),
        ("tis", "this",
            "in on of for with to at from by about into like as is was are were do did does make made " +
            "see fix use using check test try handle change update get got need want know think read " +
            "write open close run not all"),
        ("tst", "test",
            "i'll we'll you'll they'll he'll she'll it'll let's can can't cannot could couldn't will " +
            "won't would wouldn't should shouldn't must might may don't didn't doesn't please plz " +
            "gonna wanna"),
        ("bne", "be",
            "will won't would wouldn't should shouldn't could couldn't can can't cannot might may " +
            "must shall gonna i'll we'll you'll they'll he'll she'll it'll that'll there'll"),
        ("iu", "i", "may do did am"),
        ("neded", "needed",
            "if as when whenever where wherever unless until not still only more less really actually " +
            "badly desperately urgently strictly also no longer"),
        ("prpose", "propose",
            "to can can't cannot could couldn't will won't would wouldn't should shouldn't might may " +
            "must i we you they don't didn't let's i'll we'll they'll you'll i'd we'd also just"),
        ("prpose", "purpose",
            "the a on for main sole only primary real true this that its my our your their his her " +
            "whose what no any same whole entire general specific exact actual single dual"),
        ("oto", "too",
            "it's that's i'm you're we're they're he's she's way far me not bit little almost " +
            "slightly is was are were be been being seems feels looks sounds gets got getting become " +
            "becomes becoming still just already probably maybe definitely really pretty"),
        ("repots", "reports", "new"),
        ("thianks", "thanks", "ok okay many"),
        ("shoipping", "shopping", "grocery"),
        ("nelines", "newlines", "two three multiple extra blank empty"),
        ("coed", "code",
            "source python rust javascript typescript sql html css exit error status zip area qr " +
            "promo coupon access verification cheat morse dress write writing push pushing review " +
            "reviewing commit debug debugging refactor refactoring generate generated"),
        ("ware", "are", "how"),
        ("textent", "extent", "the some what such that certain full large great same greater lesser any"),
        ("godo", "good", "sounds looks feels seems very pretty really so too all"),
    ]);

    /// <summary>Typed word, fix, and the next words that settle it.</summary>
    private static readonly Dictionary<string, Rule[]> EnglishBefore = Build(
    [
        ("i", "if", "any"),
        ("hwo", "how", "much"),
        ("muc", "much", "better"),
        ("thnk", "thank", "you god goodness him her them everyone"),
        ("thnk", "think", "about that so it it's this we i they he she of through twice back ahead"),
        ("thinkg", "think", "about that so we i they he she it's of"),
        ("thinkg", "thing", "is was"),
        ("fadt", "fast", "as enough"),
        ("fadt", "fact", "that is was"),
        ("amd", "and",
            "the a an i we they it it's this that these those if when while then there here not what " +
            "how why where"),
        ("som", "so",
            "now i we you they he she it it's that if when while let's far much many good fast well " +
            "basically please just yeah yes no don't didn't can't won't maybe hopefully probably"),
        ("som", "some",
            "of more other others people things stuff time times way ways kind sort work code bugs " +
            "issues reports tests examples"),
        ("yu", "you",
            "can could would should will are were have had do did don't didn't can't won't want need " +
            "know think see get got like just guys all still also mean say said try tried"),
        ("ou", "you",
            "can could would should are were have had do did don't didn't can't won't shouldn't " +
            "wouldn't couldn't haven't aren't want know think"),
        ("si", "is",
            "this that it it's there here the a an not he she my your our their what who where when " +
            "why how going working running still already really just very too better worse ready done " +
            "down up fine good great bad true false wrong right possible needed necessary available " +
            "relevant important"),
        ("se", "see",
            "if what how why where who whether you it it's that this the me him her them us fit any " +
            "anything everything nothing something"),
        ("bne", "be",
            "able sure careful fine good great nice happy glad ready back here there done used made " +
            "seen found called fixed added removed updated checked tested safe clear better worse " +
            "easier harder faster useful helpful enough worth free open closed available possible " +
            "impossible needed required expected allowed aware wrong right ok okay very really too so " +
            "more less pretty quite"),
        ("iu", "i", "am don't haven't think want need know"),
        ("oto", "too",
            "much many hard easy fast slow long short big small high low late early soon far close " +
            "bad good great hot cold heavy light loud quiet dark bright old young busy tired few " +
            "little often rare expensive cheap complex complicated difficult simple risky strict " +
            "broad narrow deep wide tight weird crazy noisy messy ugly hacky fragile verbose " +
            "aggressive annoying confusing painful dangerous tricky scary boring hungry full empty " +
            "weak strong clean dirty vague similar different well"),
        ("coed", "code",
            "review reviews base bases quality coverage block blocks snippet snippets changes change " +
            "style path paths editor completion generation smell smells freeze formatting formatter " +
            "linter linting comment comments execution repo repository"),
    ]);

    /// <summary>Hebrew typed word, fix, and the previous words that settle it.</summary>
    private static readonly Dictionary<string, Rule[]> HebrewAfter = Build(
    [
        ("ראוה", "רואה", "אני אתה את הוא היא לא גם כבר עוד רק ממש פשוט תמיד עדיין"),
        ("שנאי", "שאני", "או"),
        ("נתוגמל", "מתוגמל", "שלא"),
        ("אוצה", "רוצה",
            "אני אתה את הוא היא לא גם כבר עוד רק ממש פשוט תמיד עדיין מי מה למה אם שאני שאתה שאת שהוא " +
            "שהיא"),
        ("תקפידו", "תפקידו", "את במסגרת מתוקף בתום במהלך בזכות בעקבות בגלל סיום מילוי"),
        ("תשגידו", "שתגידו", "מה איך מתי איפה כמה כמו לפני אחרי עד ברגע כדי רוצה"),
        ("תשגיד", "שתגיד", "מה כדי ברגע"),
        ("תשגידי", "שתגידי", "מה כדי ברגע"),
    ]);

    /// <summary>Typed words that may be names or acronyms when capitalised.</summary>
    internal static readonly HashSet<string> LowercaseOnlyAfter = Words(
        "yu ou se tis tst bne iu oto loko fromp ata fomr egenerate vwindow fater fromally odnnt " +
        "emila repots thianks shoipping nelines coed ware textent godo");

    /// <summary>The same, for fixes settled by the next word.</summary>
    internal static readonly HashSet<string> LowercaseOnlyBefore = Words(
        "amd yu ou se bne iu oto hwo muc coed");

    /// <summary>Words that come before a past-tense verb ("we sfinished").</summary>
    internal static readonly HashSet<string> EchoedPastTensePrevious = Words(
        "i we you they he she it who that just already also never still finally actually really " +
        "recently almost have has had been was were got get gets");

    /// <summary>Two-letter words common enough to restore from swapped letters.</summary>
    internal static readonly HashSet<string> TwoLetterFunctionWords = Words(
        "to of in is it on as at be we he by or an my so up if no do go me us");

    /// <summary>Hebrew words that make a number out of the word before them.</summary>
    internal static readonly HashSet<string> HebrewQuantityWords = Words(
        "אחוז האחוז אלף האלף מיליון מיליארד שקל השקל דולר הדולר יורו מטר המטר קילו גרם סנט המאה " +
        "השנה שנה העשרים");

    public static string? EnglishFixAfter(string previous, string typed) => Find(EnglishAfter, typed, previous);

    public static string? EnglishFixBefore(string typed, string next) => Find(EnglishBefore, typed, next);

    public static string? HebrewFixAfter(string previous, string typed) => Find(HebrewAfter, typed, previous);

    private static string? Find(Dictionary<string, Rule[]> table, string typed, string neighbour)
    {
        if (!table.TryGetValue(typed, out var rules)) return null;
        foreach (var rule in rules)
        {
            if (rule.Neighbours.Contains(neighbour)) return rule.Target;
        }
        return null;
    }

    private static HashSet<string> Words(string list) => new(list.Split(' '), StringComparer.Ordinal);

    private static Dictionary<string, Rule[]> Build((string Typed, string Target, string Neighbours)[] rows) =>
        rows.GroupBy(row => row.Typed, StringComparer.Ordinal).ToDictionary(
            group => group.Key,
            group => group.Select(row => new Rule(row.Target, Words(row.Neighbours))).ToArray(),
            StringComparer.Ordinal);
}
