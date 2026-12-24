using Cotabby.Core.Correction;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Correction;

/// <summary>What the advisor does with the real engine's answers, and with the words it leaves alone.</summary>
public sealed class RetypeCorrectionAdvisorTests(NativeRetypeFixture fixture) : IClassFixture<NativeRetypeFixture>
{
    private static SuggestionSettings With(bool offer = true, bool autoFix = true) => SuggestionSettings.Default with
    {
        AutoSwitchKeyboardLayout = true,
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, offer, autoFix),
    };

    private RetypeAdvice Advise(string text, SuggestionSettings? settings = null) =>
        new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts()).Advise(text, settings ?? With());

    /// <summary>Words the dictionary corrector rewrote in the first 0.9.0 build: "Rubinit" became "Subunit", "dhcp" "shop".</summary>
    [Theory]
    [InlineData("can you ask", "chaim yossi rivka shmuel motti eyal tzvi thierry soren mateusz")]
    [InlineData("I just spoke with", "Itai Eyal Tzvi Dov Siobhan Nguyen Krzysztof")]
    [InlineData("we should install", "Rubinit Anydesk Syncro Proxmox Wireguard Backblaze Qnap Zoho Tailscale")]
    [InlineData("you need to check", "dhcp sqlite redis systemd chmod onedrive bitlocker winget yaml enum oauth nslookup")]
    [InlineData("yes i am", "yall ngl lmk tysm bc rn nvm smh tbh")]
    [InlineData("please check the", "sdk otp tbh")]
    public void NamesBrandsAndJargon_AreLeftAlone(string before, string words)
    {
        foreach (string word in words.Split(' '))
        {
            var advice = Advise($"{before} {word} ");
            Assert.True(advice.Decision.Action == TypoGateAction.Proceed, $"{word} became {advice.Decision.CorrectedWord}");
        }
    }

    [Theory]
    [InlineData("Bonjour, je vous remercie pour votre message. Nous avons bien reçu votre demande et nous allons vous répondre cette semaine avec notre équipe")]
    [InlineData("Hola, muchas gracias por su mensaje. Hemos recibido su solicitud y vamos a responder cuando nuestro equipo tenga tiempo esta semana")]
    [InlineData("Guten Tag, vielen Dank für Ihre Nachricht. Wir haben Ihre Anfrage erhalten und werden uns diese Woche bei Ihnen melden")]
    [InlineData("שלום רב תודה על ההודעה שלך קיבלנו את הפנייה ונחזור אליך בהקדם אפשר לתאם שיחה עם הצוות השבוע או אם זה מתאים לך")]
    public void OtherLanguages_AreLeftAlone(string text)
    {
        for (int end = text.IndexOf(' '); end > 0; end = text.IndexOf(' ', end + 1))
        {
            var advice = Advise(text[..(end + 1)]);
            Assert.True(
                advice.Decision.Action == TypoGateAction.Proceed,
                $"{advice.Decision.Word} became {advice.Decision.CorrectedWord}");
        }
    }

    [Theory]
    [InlineData("he moved his rook ")]
    [InlineData("the pig ate from the trough ")]
    [InlineData("she baked a tart ")]
    [InlineData("a cup of latte ")]
    [InlineData("wind from the north-east ")]
    public void UncommonWords_AreLeftAlone(string text) =>
        Assert.Equal(TypoGateAction.Proceed, Advise(text).Decision.Action);

    [Theory]
    [InlineData("that woudl ", "would ")]
    [InlineData("thnk you ", "thank you ")]
    [InlineData("it is oten ", "often ")]
    [InlineData("confirm you relased ", "released ")]
    [InlineData("i'd like tot ", "to ")]
    [InlineData("i\u2019d like tot ", "to ")]
    public void Slips_AreFixedInTheirSentence(string text, string replacement)
    {
        var advice = Advise(text);
        Assert.Equal(TypoGateAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal(replacement, advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void Punctuation_OffersInsteadOfFixing()
    {
        var advice = Advise("did you recieve, ");
        Assert.Equal(TypoGateAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("receive, ", advice.Replacement!.Value.ReplacementText);
    }

    [Theory]
    [InlineData("did you recieve ")]
    [InlineData("the nueral ")]
    public void Typo_HidesTheSuggestionWhenFixesAreNotOffered(string text)
    {
        var advice = Advise(text, With(offer: false, autoFix: false));
        Assert.Equal(TypoGateAction.Suppress, advice.Decision.Action);
        Assert.Null(advice.Replacement);
    }

    [Fact]
    public void NothingIsFixed_WhenTypoDetectionOrRetypeIsOffOrTheWordIsUnfinished()
    {
        Assert.Equal(TypoGateAction.Proceed, Advise("did you recieve", With()).Decision.Action);
        Assert.Equal(TypoGateAction.Proceed, Advise("did you recieve ", With() with { RetypeEnabled = false }).Decision.Action);
        Assert.Equal(
            TypoGateAction.Proceed,
            Advise("did you recieve ", With() with { Typos = new TypoGateSettings(false, true, true) }).Decision.Action);
    }

    [Fact]
    public void LayoutSwitching_WorksWithTypoCorrectionOff()
    {
        var settings = With() with { Typos = new TypoGateSettings(false, false, false) };
        Assert.Equal("il", Advise("akuo ", settings).SwitchToLayout);
        Assert.Equal(TypoGateAction.Proceed, Advise("the nueral ", settings).Decision.Action);
    }

    /// <summary>"fi" and "tbh" could be English, so they are only switched along with the word after them.</summary>
    [Theory]
    [InlineData("us", "fi akuo ", "fi akuo ", "כן שלום ")]
    [InlineData("us", "tbh kt akuo ", "tbh kt akuo ", "אני לא שלום ")]
    [InlineData("il", "מם יקךךם ", "מם יקךךם ", "no hello ")]
    [InlineData("us", "we say akuo ", "akuo ", "שלום ")]
    [InlineData("us", "fi  akuo ", "akuo ", "שלום ")]
    [InlineData("us", "fi\nakuo ", "akuo ", "שלום ")]
    public void ShortWordsBeforeASwitchedWord_AreSwitchedWithIt(string layout, string text, string replaced, string with)
    {
        var advice = new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts(layout)).Advise(text, With());
        Assert.Equal(TypoGateAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal(replaced.Length, advice.Replacement!.Value.DeletingUtf16Count);
        Assert.Equal(with, advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void ShortWords_AreNotSwitchedWithoutAWrongLayoutWordAfterThem()
    {
        var advisor = new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts("us"));
        Assert.Equal(TypoGateAction.Proceed, advisor.Advise("fi ", With()).Decision.Action);
        Assert.Equal(TypoGateAction.Proceed, advisor.Advise("fi hello ", With()).Decision.Action);
    }

    [Theory]
    [InlineData("did you recieve ")]
    [InlineData("the nueral ")]
    [InlineData("where ware you ")]
    [InlineData("akuo ")]
    public void NothingIsFixedOrSwitched_WhileTheRetypeAppRuns(string text)
    {
        var clock = new ManualClock();
        var app = new FakeRetypeApp { Running = true };
        var advisor = new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts(), new RetypeAppPresence(app, clock));
        Assert.Equal(RetypeAdvice.Proceed, advisor.Advise(text, With()));

        app.Running = false;
        clock.Advance(RetypeAppPresence.RecheckAfter);
        Assert.Equal(TypoGateAction.ApplyCorrection, advisor.Advise(text, With()).Decision.Action);
    }

    [Fact]
    public void TheRetypeAppIsNotLookedFor_WithoutACommittedWord()
    {
        var app = new FakeRetypeApp();
        var advisor = new RetypeCorrectionAdvisor(fixture.Engine, new FakeLayouts(), new RetypeAppPresence(app));
        advisor.Advise("did you recie", With());
        advisor.Advise("did you recieve ", With() with { RetypeEnabled = false });
        Assert.Equal(0, app.Checks);
    }

    [Fact]
    public void NothingIsFixed_UntilTheEngineHasLoaded()
    {
        using var cold = new NativeRetypeEngine();
        var advice = new RetypeCorrectionAdvisor(cold, new FakeLayouts(null, "us")).Advise("did you recieve ", With());
        Assert.Equal(TypoGateAction.Proceed, advice.Decision.Action);
    }
}
