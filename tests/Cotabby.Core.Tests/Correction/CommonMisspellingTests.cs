using Cotabby.Core.Correction;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Correction;

/// <summary>
/// The engine's table of common misspellings, through the real engine and the advisor. Up to 0.9.0
/// a second copy in C# ran behind the engine, and these are its entries and its casing rules.
/// </summary>
public sealed class CommonMisspellingTests(NativeRetypeFixture fixture) : IClassFixture<NativeRetypeFixture>
{
    private static readonly (string Typo, string Fix)[] Table = [.. """
        aafaik=afaik aasap=asap accomodate=accommodate achievment=achievement adress=address
        afaikk=afaik agressive=aggressive apparantly=apparently arguement=argument becuase=because
        begining=beginning buisness=business bussiness=business clouflare=cloudflare comming=coming
        commited=committed commitee=committee concious=conscious definately=definitely
        definitly=definitely developement=development dilema=dilemma dillema=dilemma
        disapoint=disappoint disapointed=disappointed dissapeared=disappeared dissappear=disappear
        embarass=embarrass embarassing=embarrassing enviroment=environment exagerate=exaggerate
        existance=existence ffwiw=fwiw foriegn=foreign freind=friend gaurantee=guarantee
        goverment=government guarentee=guarantee harrass=harass harrassment=harassment iiirc=iirc
        iiiuc=iiuc iimho=imho immediatly=immediately independant=independent knowledgable=knowledgeable
        llmao=lmao maintainance=maintenance maintenace=maintenance maintenence=maintenance
        managment=management milennium=millennium millenium=millennium mispell=misspell
        mispelled=misspelled necesary=necessary neccessary=necessary noticable=noticeable
        occassion=occasion occassionally=occasionally occured=occurred occurence=occurrence
        occuring=occurring occurrance=occurrence persistant=persistent persue=pursue
        posession=possession poweful=powerful prefered=preferred priviledge=privilege
        profesional=professional publically=publicly realy=really reccommend=recommend recieve=receive
        recieved=received recieving=receiving recomend=recommend refered=referred restaraunt=restaurant
        seperate=separate seperated=separated seperately=separately succeded=succeeded
        succesful=successful succinet=succinct sucessful=successful suprise=surprise suprised=surprised
        thier=their thse=these tommorrow=tomorrow tomorow=tomorrow trully=truly ture=true untill=until
        verificable=verifiable wierd=weird writting=writing
        """.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(entry => entry.Split('='))
        .Select(pair => (pair[0], pair[1]))];

    private static string Title(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private RetypeAdvice Advise(string text, string? activeLayout = "us", bool switching = true, bool typos = true) =>
        new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts(activeLayout)).Advise(text, SuggestionSettings.Default with
        {
            AutoSwitchKeyboardLayout = switching,
            Typos = new TypoGateSettings(typos, typos, typos),
        });

    /// <summary>What each entry became where that is not its fix with <paramref name="after"/> behind it.</summary>
    private List<string> Differences(string before, string after, string? activeLayout, bool switching)
    {
        var differences = new List<string>();
        foreach (var (typo, fix) in Table)
        {
            foreach (var (typed, expected) in new[] { (typo, fix), (Title(typo), Title(fix)) })
            {
                // "Ture" is a name.
                if (typed == "Ture") continue;
                var advice = Advise(before + typed + after, activeLayout, switching);
                var action = after == " " ? TypoGateAction.ApplyCorrection : TypoGateAction.OfferCorrection;
                if (advice.Decision.Action != action || advice.Decision.Word != typed
                    || advice.Replacement?.ReplacementText != expected + after || advice.SwitchToLayout is not null)
                {
                    differences.Add($"{before}[{typed}] became [{advice.Decision.CorrectedWord}] ({advice.Decision.Action})");
                }
            }
        }
        return differences;
    }

    [Fact]
    public void TheTableHasAllItsEntries() => Assert.Equal(99, Table.DistinctBy(entry => entry.Typo).Count());

    [Theory]
    [InlineData("", " ")]
    [InlineData("i think that ", " ")]
    [InlineData("the ", " ")]
    [InlineData("we ", " ")]
    [InlineData("it is a ", " ")]
    [InlineData("please go to ", " ")]
    [InlineData("i think that ", ",")]
    [InlineData("i think that ", ", ")]
    [InlineData("", "! ")]
    public void EveryEntry_IsFixedInLowercaseAndTitleCase(string before, string after)
    {
        var differences = new List<string>();
        foreach (string? active in new[] { "us", null, "il" })
        {
            differences.AddRange(Differences(before, after, active, switching: true));
            differences.AddRange(Differences(before, after, active, switching: false));
        }
        Assert.True(differences.Count == 0, string.Join("\n", differences.Distinct()));
    }

    [Fact]
    public void OtherCasings_AreLeftAlone()
    {
        var changed = new List<string>();
        foreach (var (typo, _) in Table)
        {
            foreach (string typed in new[] { typo.ToUpperInvariant(), typo[..2] + char.ToUpperInvariant(typo[2]) + typo[3..] })
            {
                var advice = Advise($"i think that {typed} ");
                if (advice.Decision.Action != TypoGateAction.Proceed) changed.Add($"{typed} became {advice.Decision.CorrectedWord}");
            }
        }
        Assert.True(changed.Count == 0, string.Join("\n", changed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("i think that ")]
    [InlineData("i met ")]
    public void Ture_IsLeftAloneAsAName(string before) =>
        Assert.Equal(TypoGateAction.Proceed, Advise(before + "Ture ").Decision.Action);

    [Fact]
    public void NoEntryIsFixed_WhenTypoCorrectionIsOff()
    {
        foreach (var (typo, _) in Table)
        {
            Assert.Equal(TypoGateAction.Proceed, Advise($"i think that {typo} ", typos: false).Decision.Action);
        }
    }

    /// <summary>The user finished an English word and switched to Hebrew before the space.</summary>
    [Theory]
    [InlineData("i think that recieve ", "receive ")]
    [InlineData("the nueral ", "neural ")]
    public void EnglishTypo_IsFixedAfterTheKeyboardMovedOnToHebrew(string text, string expected)
    {
        var advice = Advise(text, activeLayout: "il");
        Assert.Equal(expected, advice.Replacement?.ReplacementText);
        Assert.Null(advice.SwitchToLayout);
    }
}
