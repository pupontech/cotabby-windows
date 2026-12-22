using Cotabby.Core.Correction;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Correction;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>Runs its tests with no other test beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BlockedReadsCollection
{
    public const string Name = "Blocked reads";
}

/// <summary>
/// Words fixed from their keys, with the real retype engine. Once the text is known, the field is
/// made unreadable or slow where a test has to show that no read was waited for.
/// Such reads park threads of the pool, which tests timed in parallel would have to wait for.
/// </summary>
[Collection(BlockedReadsCollection.Name)]
public sealed class SuggestionCoordinatorTypedFixTests : CoordinatorHarness, IClassFixture<NativeRetypeFixture>
{
    private readonly FakeLayouts _layouts;
    private readonly FakeRetypeApp _retypeApp;
    private readonly ManualClock _retypeClock;
    private readonly FakePointer _pointer;

    public SuggestionCoordinatorTypedFixTests(NativeRetypeFixture fixture)
        : this(fixture, new FakeLayouts("us"), new FakeRetypeApp(), new ManualClock(), new FakePointer())
    {
    }

    private SuggestionCoordinatorTypedFixTests(
        NativeRetypeFixture fixture, FakeLayouts layouts, FakeRetypeApp retypeApp, ManualClock retypeClock,
        FakePointer pointer)
        : base(
            retype: new RetypeCorrectionAdvisor(fixture.Engine, layouts, new RetypeAppPresence(retypeApp, retypeClock)),
            keyboardLayout: layouts,
            pointer: pointer)
    {
        _layouts = layouts;
        _retypeApp = retypeApp;
        _retypeClock = retypeClock;
        _pointer = pointer;
        Engine.Completion = _ => "";
        Coordinator.Settings = Automatic;
    }

    private static readonly SuggestionSettings Automatic = SuggestionSettings.Default with
    {
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, OfferTypoCorrections: true, AutomaticallyFixTypos: true),
    };

    /// <summary>Focuses a field and waits until its text is known.</summary>
    private async Task FocusKnown(FocusedField field)
    {
        Focus.Focus(field);
        await KeysHandled();
        await Eventually(() => Coordinator.KnowsTypedText, "the text of the field is known");
        await Settled();
    }

    private Task FocusKnown(string text = "") => FocusKnown(Fields.Text(text) with { FieldId = "field" });

    private async Task AssertText(string expected)
    {
        await KeysHandled();
        await HoldEnded();
        await Settled();
        await HoldEnded();
        Assert.Equal(expected, Focus.Current!.Text);
    }

    [Fact]
    public async Task MisspelledWordsTypedWithNoPause_AreAllFixed()
    {
        await FocusKnown();
        Type("definately recieve becuase ");
        await AssertText("definitely receive because ");
        Assert.Equal(["definitely ", "receive ", "because "], Focus.TypedFixes.Select(fix => fix.Text));
    }

    [Fact]
    public async Task AWord_IsFixedWhileAReadOfTheFieldIsStuck()
    {
        await FocusKnown();
        using var stuck = new ManualResetEventSlim();
        Focus.AfterSnapshot = _ => stuck.Wait();
        try
        {
            Type("definately recieve ");
            await Eventually(() => Focus.Current!.Text == "definitely receive ", "both words are fixed with no read");
        }
        finally
        {
            Focus.AfterSnapshot = null;
            stuck.Set();
        }
        await AssertText("definitely receive ");
        Assert.Equal(2, Focus.TypedFixes.Count);
    }

    [Fact]
    public async Task KeysTypedDuringAFix_ArriveAfterItInOrder()
    {
        await FocusKnown("I ");
        bool held = false;
        Focus.BeforeReplace = () =>
        {
            Focus.BeforeReplace = null;
            Type("that recieve is it ");
            held = Focus.Current!.Text is "I thik" or "I thik ";
        };
        Type("thik ");
        await AssertText("I think that receive is it ");
        Assert.True(held);
    }

    [Fact]
    public async Task TheCommittingSpace_IsNotSwallowed()
    {
        await FocusKnown();
        Hook.Hit(Keys.Char('t'));
        Hook.Hit(Keys.Char('o'));
        Hook.Hit(Keys.Char(' '));
        Hook.Hit(Keys.Char(' ') with { IsKeyDown = false });
        await HoldEnded();
        Assert.Contains(Hook.HostKeys, key => key.Character == ' ' && key.IsKeyDown);
        Assert.Contains(Hook.HostKeys, key => key.Character == ' ' && !key.IsKeyDown);
        await AssertText("to ");
    }

    [Fact]
    public async Task ATwoWordFix_ReplacesBothWords()
    {
        await FocusKnown("put it ");
        Type("o nthe ");
        await AssertText("put it on the ");
        Assert.Equal((7, "on the "), Assert.Single(Focus.TypedFixes));
    }

    [Fact]
    public async Task AFixThatReachesTextNotJustTyped_IsLeftToTheRead()
    {
        await FocusKnown("where ware ");
        Type("you ");
        await AssertText("where are you ");
        Assert.Empty(Focus.TypedFixes);
    }

    [Fact]
    public async Task WrongLayoutWord_IsFixedAndTheKeyboardFollowsBeforeTheNextKeys()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        await FocusKnown();
        _layouts.FollowsRequests = false;
        int reads = 0;
        _layouts.BeforeRead = () =>
        {
            if (!_layouts.Switches.IsEmpty && ++reads == 4) _layouts.Active = "il";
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
        await AssertText("שלום ab");
        Assert.Equal((5, "שלום "), Assert.Single(Focus.TypedFixes));
        Assert.Equal(["il"], _layouts.Switches);
        Assert.Equal("il", layoutAtFirstKey);
    }

    [Fact]
    public async Task HebrewTypedForEnglish_IsFixedWithTheShortWordBeforeIt()
    {
        _layouts.Active = "il";
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        await FocusKnown();
        Type("מם יקךךם ");
        await AssertText("no hello ");
        Assert.Equal((9, "no hello "), Assert.Single(Focus.TypedFixes));
        Assert.Equal(["us"], _layouts.Switches);
    }

    [Fact]
    public async Task ALayoutThatNeverFollows_LetsTheKeysGoAndForgetsTheText()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        await FocusKnown();
        _layouts.FollowsRequests = false;
        Type("akuo ");
        await HoldEnded();
        await Eventually(() => Log.Entries.Any(entry => entry.Message.Contains("Unconfirmed")), "the wait ends");
        Type("a");
        await AssertText("שלום a");
    }

    [Fact]
    public async Task TheReadAfterwards_DoesNotFixTheWordAgain_EvenIfTheAppStillShowsTheTypo()
    {
        await FocusKnown();
        Focus.IgnoresEdits = true;
        Type("untill ");
        await KeysHandled();
        await HoldEnded();
        Assert.Single(Focus.TypedFixes);
        Focus.IgnoresEdits = false;
        // The next request reads the old text.
        Hook.Hit(Keys.Special(KeyKind.Delete, 0x2E));
        await AssertText("untill ");
        Assert.Single(Focus.TypedFixes);
    }

    [Fact]
    public async Task AnUndoneFix_IsNotAppliedAgain()
    {
        await FocusKnown();
        Type("untill ");
        await AssertText("until ");
        Hook.Hit(Keys.Special(KeyKind.Shortcut, 'Z') with { Modifiers = KeyModifiers.Control });
        Focus.Replace(Focus.Current! with { Text = "untill ", CaretOffset = 7 });
        await AssertText("untill ");

        // Nor when the space is typed again.
        Hook.Hit(Keys.Special(KeyKind.Backspace, 0x08));
        await Settled();
        Type(" ");
        await AssertText("untill ");
        Assert.Single(Focus.TypedFixes);
    }

    [Fact]
    public async Task WhileTheRetypeAppRuns_NothingIsFixedAndNoKeyIsHeldOnceThatIsKnown()
    {
        await FocusKnown();
        _retypeApp.Running = true;
        _retypeClock.Advance(RetypeAppPresence.RecheckAfter);
        Type("definately recieve ");
        await AssertText("definately recieve ");
        Assert.Empty(Focus.TypedFixes);
        Type("becuase");
        Assert.False(Coordinator.KnowsTypedText);
        Type(" ");
        Assert.False(Hook.IsHolding);
        await AssertText("definately recieve becuase ");
    }

    public static TheoryData<string> Untrusted => new() { "click", "window", "arrow", "shortcut", "layout" };

    [Theory]
    [MemberData(nameof(Untrusted))]
    public async Task AWordThatIsNotKnown_IsFixedByReadingTheField(string how)
    {
        await FocusKnown("so ");
        using var gate = new ManualResetEventSlim();
        // No read ends before the word does, so none can make the text known again.
        Focus.AfterSnapshot = _ => gate.Wait();
        try
        {
            Type("te");
            switch (how)
            {
                case "click": _pointer.Click(); break;
                case "window": _layouts.Foreground = 2; break;
                case "layout": _layouts.Active = "il"; break;
                case "arrow": Hook.Hit(Keys.Special(KeyKind.Arrow, 0x25)); break;
                case "shortcut":
                    Hook.Hit(Keys.Special(KeyKind.Shortcut, 'S') with { Modifiers = KeyModifiers.Control });
                    break;
            }
            Type("h ");
            await KeysHandled();
            Assert.Equal("so teh ", Focus.Current!.Text);
        }
        finally
        {
            Focus.AfterSnapshot = null;
            gate.Set();
        }
        await AssertText("so the ");
        Assert.Empty(Focus.TypedFixes);
    }

    [Fact]
    public async Task AnAcceptedSuggestion_ForgetsTheText()
    {
        Engine.Completion = _ => "world again";
        await FocusKnown("hello ");
        Type("w");
        Engine.Completion = _ => "orld again";
        await Shown("orld again");
        Assert.True(Coordinator.KnowsTypedText);
        Assert.True(Hook.Press(Keys.Tab()));
        Assert.False(Coordinator.KnowsTypedText);
    }

    [Fact]
    public async Task AKeyAnInlineFeatureTakes_ForgetsTheText()
    {
        await FocusKnown();
        Type("te");
        Coordinator.InlineCaptureActive = () => true;
        Type("h");
        Assert.False(Coordinator.KnowsTypedText);
    }

    public static TheoryData<string> Closed => new() { "blocked", "terminal", "password", "credential", "autocorrect", "ime", "selection" };

    [Theory]
    [MemberData(nameof(Closed))]
    public async Task InFieldsCotabbyLeavesAloneOrCannotFollow_NoKeyIsTrusted(string kind)
    {
        Coordinator.Settings = Automatic with { BlockedApps = new HashSet<string> { "blocked" } };
        var field = Fields.Text("", kind switch
        {
            "blocked" => "blocked",
            "terminal" => "WindowsTerminal",
            "autocorrect" => "WINWORD",
            _ => "notepad",
        }) with
        {
            FieldId = kind,
            IsSecure = kind == "password",
            Label = kind == "credential" ? "Password" : "",
            IsTextFieldRole = kind == "credential",
            ImeLanguageId = kind == "ime" ? 0x11 : 0,
            HasSelection = kind == "selection",
        };
        Focus.Focus(field);
        Type("definately");
        await Settled();
        Assert.False(Coordinator.KnowsTypedText);
        Type(" ");
        await Settled();
        Assert.Empty(Focus.TypedFixes);
    }

    public static TheoryData<string> Off => new() { "disabled", "retype", "typos", "offer" };

    [Theory]
    [MemberData(nameof(Off))]
    public async Task WithAutomaticFixesOff_NothingIsFixedFromTheKeys(string what)
    {
        await FocusKnown();
        Coordinator.Settings = what switch
        {
            "disabled" => Automatic with { Enabled = false },
            "retype" => Automatic with { RetypeEnabled = false },
            "typos" => Automatic with { Typos = new TypoGateSettings(false, true, true) },
            _ => Automatic with { Typos = new TypoGateSettings(true, true, false) },
        };
        Type("definately ");
        await AssertText("definately ");
        Assert.Empty(Focus.TypedFixes);
        Assert.Equal(what == "offer" ? "definitely" : "", Overlay.Text);
    }

    [Fact]
    public async Task ALayoutOnlyUser_GetsNoTypoFixFromTheKeys()
    {
        Coordinator.Settings = Automatic with
        {
            AutoSwitchKeyboardLayout = true, Typos = new TypoGateSettings(false, false, false),
        };
        await FocusKnown();
        Type("recieve akuo ");
        await AssertText("recieve שלום ");
        Assert.Equal("שלום ", Assert.Single(Focus.TypedFixes).Text);
    }

    [Fact]
    public async Task AnEditThatCannotBeSent_LeavesTheWordToTheRead()
    {
        await FocusKnown();
        Focus.SendKeys = null;
        Type("definately ");
        await AssertText("definitely ");
        Assert.Empty(Focus.TypedFixes);
    }

    [Fact]
    public async Task ASpaceHandledTooLate_IsNotFixedFromItsKeysAndTheKeysGoOn()
    {
        await FocusKnown();
        Type("definately");
        await Settled();
        using var gate = new ManualResetEventSlim();
        BlockUi(gate);
        Type(" is");
        // The hold gives up by itself after a second, with the UI context still busy.
        await Eventually(() => Focus.Current!.Text == "definately is", "the held keys are let go");
        gate.Set();
        await AssertText("definately is");
        Assert.Empty(Focus.TypedFixes);
    }

    [Fact]
    public async Task AReadThatShowsOtherText_StopsFixesFromTheKeys()
    {
        await FocusKnown();
        Type("te");
        await Settled();
        // The app rewrites the word, as AutoCorrect does.
        Focus.Replace(Focus.Current! with { Text = "Te", CaretOffset = 2 });
        Type("h");
        await Settled();
        Assert.False(Coordinator.KnowsTypedText);
        Type(" ");
        await AssertText("The ");
        Assert.Empty(Focus.TypedFixes);
    }
}
