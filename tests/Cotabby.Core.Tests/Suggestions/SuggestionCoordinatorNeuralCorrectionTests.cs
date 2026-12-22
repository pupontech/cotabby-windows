using Cotabby.Core.Correction;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Correction;
using Cotabby.Core.Tests.Spelling;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>
/// The coordinator with the real retype engine, wired as the app wires it. The mouse never rests, so
/// every word is checked by reading the field. <see cref="SuggestionCoordinatorTypedFixTests"/> has the other way.
/// </summary>
public sealed class SuggestionCoordinatorNeuralCorrectionTests : CoordinatorHarness, IClassFixture<NativeRetypeFixture>
{
    private readonly FakeLayouts _layouts;
    private readonly FakeRetypeApp _retypeApp;
    private readonly ManualClock _retypeClock;

    // A dictionary that knows only these words, so anything it still corrected would show.
    private static TypoCorrectionAdvisor CompletionSpelling() => new(
        TestCorrector.Loaded((SpellingDictionaryLanguage.English, "the 1000\nhello 900\nworld 800\nagain 700\nchair 600\n")),
        TestCorrector.Languages);

    public SuggestionCoordinatorNeuralCorrectionTests(NativeRetypeFixture fixture)
        : this(fixture, new FakeLayouts(), new FakeRetypeApp(), new ManualClock())
    {
    }

    private SuggestionCoordinatorNeuralCorrectionTests(
        NativeRetypeFixture fixture, FakeLayouts layouts, FakeRetypeApp retypeApp, ManualClock retypeClock)
        : base(
            CompletionSpelling(),
            retype: new RetypeCorrectionAdvisor(fixture.Engine, layouts, new RetypeAppPresence(retypeApp, retypeClock)),
            keyboardLayout: layouts,
            pointer: new FakePointer { NeverRests = true })
    {
        _layouts = layouts;
        _retypeApp = retypeApp;
        _retypeClock = retypeClock;
        Coordinator.Settings = Automatic;
    }

    private static readonly SuggestionSettings Automatic = SuggestionSettings.Default with
    {
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, OfferTypoCorrections: true, AutomaticallyFixTypos: true),
    };

    private static readonly SuggestionSettings Offering = SuggestionSettings.Default with
    {
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, OfferTypoCorrections: true, AutomaticallyFixTypos: false),
    };

    [Fact]
    public async Task NeuralTypo_IsOfferedAndAcceptedAsOneReplacement()
    {
        Coordinator.Settings = Offering;
        Type("the nueral ");
        await Shown("neural");
        Assert.True(Overlay.ShowsCorrection);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "the neural ", "the neural typo is replaced");
    }

    [Fact]
    public async Task TwoWordFix_IsOfferedAndAcceptedWithoutTheKeyReachingTheApp()
    {
        Coordinator.Settings = Offering;
        Type("where ware you ");
        await Shown("are you");
        Assert.True(Overlay.ShowsCorrection);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "where are you ", "both words are replaced");
        await Settled();
        await HoldEnded();
        Assert.Equal("where are you ", Focus.Current!.Text);
    }

    [Fact]
    public async Task NeuralTypo_IsFixedAutomaticallyAfterASpace()
    {
        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "the neural ", "the neural typo is fixed in place");
        await Shown("world again");
        await Settled();
        Assert.Equal("the neural ", Focus.Current!.Text);
    }

    [Fact]
    public async Task AutoFix_PreservesKeysTypedDuringReplacement()
    {
        Focus.BeforeReplace = () => Type("th");
        Type("I thik ");
        await Settled();
        await HoldEnded();
        Assert.Equal("I think th", Focus.Current!.Text);
    }

    [Fact]
    public async Task AutoFixOnSpace_DoesNotWaitForEndpointDebounce()
    {
        Coordinator.Settings = Automatic with { UsesEndpoint = true, DebounceMs = 10_000 };

        Type("I thik ");
        await Eventually(() => Focus.Current!.Text == "I think ", "the local fix precedes the endpoint delay");
        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "I think the neural ", "the next word is corrected too");
        await KeysHandled();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("I think this is wrold ", "I think this is world ")]
    [InlineData("did you recieve ", "did you receive ")]
    [InlineData("Definately ", "Definitely ")]
    public async Task OrdinaryEnglishTypo_IsFixedAutomaticallyAfterASpace(string typed, string expected)
    {
        Type(typed);
        await Eventually(() => Focus.Current!.Text == expected, "the ordinary typo is fixed in place");
        await Settled();
    }

    [Theory]
    [InlineData("hello ")]
    [InlineData("can you ask chaim ")]
    [InlineData("we should call Rubinit ")]
    [InlineData("you need to check dhcp ")]
    [InlineData("je vous remercie pour votre ")]
    [InlineData("אני צריך לדבר על ")]
    public async Task CorrectWord_IsNotChangedAndCompletionsContinue(string typed)
    {
        Type(typed);
        await Shown("world again");
        await Settled();
        Assert.Equal(typed, Focus.Current!.Text);
        Assert.False(Overlay.ShowsCorrection);
    }

    [Fact]
    public async Task WrongLayout_IsReplacedAndTheKeyboardFollows()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        Type("akuo ");
        await Eventually(() => Focus.Current!.Text == "שלום ", "the word is replaced");
        await Settled();
        Assert.Equal(["il"], _layouts.Switches);
    }

    [Fact]
    public async Task WrongLayout_LeavesTheKeyboardAloneWhenTheEditIsRejected()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        Focus.RejectsReplacements = true;
        Type("akuo ");
        await Settled();
        Assert.Equal("akuo ", Focus.Current!.Text);
        Assert.Empty(_layouts.Switches);
    }

    [Fact]
    public async Task KeysTypedDuringALayoutSwitch_WaitUntilTheWindowReportsTheNewLayout()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        _layouts.FollowsRequests = false;
        // The first read of the layout after the request finds the old one, and only a later one the new.
        int reads = 0;
        string? seenWhileWaiting = null;
        bool heldWhileWaiting = false;
        _layouts.BeforeRead = () =>
        {
            if (_layouts.Switches.IsEmpty || ++reads < 4) return;
            seenWhileWaiting ??= Focus.Current!.Text;
            heldWhileWaiting = Hook.IsHolding;
            _layouts.Active = "il";
        };
        string? layoutAtFirstKey = "none";
        Focus.BeforeReplace = () =>
        {
            Type("ab");
            var host = Hook.HostReceives!;
            Hook.HostReceives = ev =>
            {
                if (layoutAtFirstKey == "none") layoutAtFirstKey = _layouts.Active;
                host(ev);
            };
        };
        Type("akuo ");
        await Eventually(() => Focus.Current!.Text == "שלום ab", "the held keys follow the fix");
        Assert.Equal("שלום ", seenWhileWaiting);
        Assert.True(heldWhileWaiting);
        Assert.Equal("il", layoutAtFirstKey);
    }

    [Fact]
    public async Task KeysTypedDuringALayoutSwitch_AreLetGoWhenTheLayoutNeverFollows()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        _layouts.FollowsRequests = false;
        Focus.BeforeReplace = () => Type("ab");
        Type("akuo ");
        await Eventually(() => !_layouts.Switches.IsEmpty, "the switch is asked for");
        var wait = System.Diagnostics.Stopwatch.StartNew();
        await Eventually(() => Focus.Current!.Text == "שלום ab", "the held keys are let go");
        // The hold's own limit is a second.
        Assert.InRange(wait.ElapsedMilliseconds, 200, 900);
        Assert.Null(_layouts.Active);
    }

    [Fact]
    public async Task LayoutStays_WhenAnotherWindowCameToTheFrontDuringTheEdit()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        Focus.BeforeReplace = () =>
        {
            Type("ab");
            _layouts.Foreground = 2;
        };
        Type("akuo ");
        await Eventually(() => Focus.Current!.Text == "שלום ab", "the word is replaced and the keys let go");
        Assert.Empty(_layouts.Switches);
    }

    [Fact]
    public async Task AutoFix_IsSkippedForAKeyThatReachedTheAppButIsNotCountedYet()
    {
        using var gate = new ManualResetEventSlim();
        var host = Hook.HostReceives!;
        // The app has the space, and gets the next key without showing it yet.
        bool typedOn = false;
        Focus.AfterSnapshot = field =>
        {
            if (typedOn || field?.Text != "I thik ") return;
            typedOn = true;
            Hook.HostReceives = _ => { };
            BlockUi(gate);
            Type("x");
        };
        Type("I thik ");
        await Eventually(() => typedOn, "the next key is typed");
        await Task.Delay(100);
        string whileUncounted = Focus.Current!.Text;
        Focus.Append("x");
        Hook.HostReceives = host;
        gate.Set();
        await Settled();
        Assert.Equal("I thik ", whileUncounted);
        Assert.Equal("I thik x", Focus.Current!.Text);
    }

    [Fact]
    public async Task SameTypoAtTheStartOfTheNextMessage_IsFixedAgain()
    {
        Type("teh ");
        await Eventually(() => Focus.Current!.Text == "the ", "the first typo is fixed");
        await Settled();
        Hook.Hit(Keys.Special(KeyKind.Enter));
        Focus.Replace(Fields.Text(""));
        Type("teh ");
        await Eventually(() => Focus.Current!.Text == "the ", "the same typo is fixed in the next message");
    }

    [Theory]
    [InlineData("untill ", "until ")]
    [InlineData("adress ", "address ")]
    public async Task TypingOnAfterAFixThatChangedTheLength_DoesNotWaitForTextThatNeverComes(string typed, string expected)
    {
        // The key is held behind the edit, and the app does not show it right away.
        Focus.BeforeReplace = () =>
        {
            Hook.HostReceives = _ => { };
            Type("a");
        };
        Type(typed);
        await Eventually(() => Focus.Current!.Text == expected, "the typo is fixed");
        await HoldEnded();
        await KeysHandled();
        int before = Focus.Refreshes;
        await Eventually(() => Focus.Refreshes >= before + 3, "the request waits while the key does not show");
        Focus.Append("a");
        int shown = Focus.Refreshes;
        await Eventually(() => Engine.Requests.Any(request => request.Prefix == expected + "a"), "the request sees the key");
        Assert.InRange(Focus.Refreshes - shown, 0, 5);
    }

    [Fact]
    public async Task WhileTheRetypeAppRuns_TyposStayAndCompletionsContinue()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        _retypeApp.Running = true;
        Type("the nueral ");
        await Shown("world again");
        await Settled();
        Assert.Equal("the nueral ", Focus.Current!.Text);
        Assert.False(Overlay.ShowsCorrection);

        Focus.Replace(Fields.Text("akuo"));
        Type(" ");
        await Settled();
        Assert.Equal("akuo ", Focus.Current!.Text);
        Assert.Empty(_layouts.Switches);

        _retypeApp.Running = false;
        _retypeClock.Advance(RetypeAppPresence.RecheckAfter);
        Focus.Replace(Fields.Text("the nueral"));
        Type(" ");
        await Eventually(() => Focus.Current!.Text == "the neural ", "Cotabby corrects again once Retype is gone");
    }

    [Fact]
    public async Task OfferedFix_IsNotAppliedOnceTheRetypeAppStarted()
    {
        Coordinator.Settings = Offering;
        Type("the nueral ");
        await Shown("neural");
        _retypeApp.Running = true;
        _retypeClock.Advance(RetypeAppPresence.RecheckAfter);
        Hook.Hit(Keys.Tab());
        await HoldEnded();
        await Eventually(() => Focus.Current!.Text == "the nueral \t", "the key goes to the app instead");
    }

    [Fact]
    public async Task CompletionsDisabled_StillAutoFixesWithoutGenerating()
    {
        Coordinator.Settings = Automatic with { CompletionsEnabled = false };

        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "the neural ", "the typo is fixed in place");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task CompletionsDisabled_OffersCorrectionWithoutPrefetchingOrOwningNextTab()
    {
        Coordinator.Settings = Offering with { CompletionsEnabled = false };

        Type("the nueral ");
        await Shown("neural");
        Assert.True(Overlay.ShowsCorrection);
        await Settled();
        Assert.Empty(Engine.Requests);

        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "the neural ", "the offered typo is replaced");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task CompletionsDisabled_DoesNotPrewarmOrGenerateForNormalText()
    {
        int prewarms = 0;
        Coordinator.Prewarm = (_, _) =>
        {
            Interlocked.Increment(ref prewarms);
            return Task.CompletedTask;
        };
        Coordinator.Settings = Automatic with { CompletionsEnabled = false };

        Focus.Focus(Fields.Text("hello ", pid: 200) with { FieldId = "other" });
        await Settled();
        Type("world ");
        await StaysHidden();
        Assert.Equal(0, prewarms);
        Assert.Empty(Engine.Requests);
    }
}
