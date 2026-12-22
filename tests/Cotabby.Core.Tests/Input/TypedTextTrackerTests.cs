using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Input;

public sealed class TypedTextTrackerTests
{
    private readonly ManualClock _clock = new();
    private readonly TypedTextTracker _tracker;
    private nint _window = 1;
    private string? _layout = "us";
    private int _pointer;

    public TypedTextTrackerTests()
    {
        _tracker = new TypedTextTracker(_clock);
        // The first look finds the window for the first time, which counts as a change.
        _tracker.Mark(_window, _pointer);
    }

    private TypedCommit? Press(KeyboardEvent ev) => _tracker.Key(ev, _window, _layout, _pointer);

    private TypedCommit? Type(string text)
    {
        TypedCommit? last = null;
        foreach (char c in text) last = Press(Keys.Char(c));
        return last;
    }

    private void Read(string shown) => Read(Fields.Text(shown));

    private void Read(FocusedField? field) => _tracker.Observe(_tracker.Mark(_window, _pointer), field);

    /// <summary>A field read once the last key had surely been applied.</summary>
    private void Focus(string shown)
    {
        _clock.Advance(TypedTextTracker.SettleTime);
        Read(shown);
    }

    [Fact]
    public void AWordIsKnownAtItsSpace_WithTheTextBeforeIt()
    {
        Focus("did you ");
        Assert.Null(Type("recieve"));
        var commit = Type(" ");
        Assert.Equal("did you recieve ", commit!.Text);
        Assert.Equal("recieve ".Length, commit.TypedChars);
        Assert.Equal("did you recieve it ", Type("it ")!.Text);
    }

    [Fact]
    public void NothingIsKnown_BeforeTheFieldWasRead()
    {
        Assert.Null(Type("recieve "));
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AReadThatShowsTheTypedKeys_GivesTheTextBeforeThem()
    {
        Type("rec");
        var mark = _tracker.Mark(_window, _pointer);
        // Typed while the read was under way: it shows one of them.
        Type("ie");
        _tracker.Observe(mark, Fields.Text("did you\u00A0reci"));
        Assert.Equal("did you recieve ", Type("ve ")!.Text);
    }

    [Theory]
    [InlineData("did you re")]
    [InlineData("something else")]
    public void AReadWithoutTheTypedKeys_TeachesNothing(string shown)
    {
        Type("rec");
        Read(shown);
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AFieldReadRightAfterAKeyThatMovedTheCaret_TeachesNothing()
    {
        Press(Keys.Special(KeyKind.Arrow, 0x25));
        Read("did you ");
        Assert.False(_tracker.IsKnown);
        Focus("did ");
        Assert.True(_tracker.IsKnown);
    }

    [Fact]
    public void Backspace_TakesBackTheLastTypedCharacter()
    {
        Focus("");
        Type("tehh");
        Press(Keys.Special(KeyKind.Backspace, 0x08));
        Assert.Equal("teh ", Type(" ")!.Text);
    }

    [Fact]
    public void BackspacePastTheTypedCharacters_ForgetsTheText()
    {
        Focus("did you ");
        Press(Keys.Special(KeyKind.Backspace, 0x08));
        Assert.False(_tracker.IsKnown);
    }

    public static TheoryData<KeyKind, int, KeyModifiers> KeysThatForget => new()
    {
        { KeyKind.Arrow, 0x25, KeyModifiers.None },
        { KeyKind.Arrow, 0x24, KeyModifiers.None },
        { KeyKind.Arrow, 0x23, KeyModifiers.None },
        { KeyKind.Arrow, 0x21, KeyModifiers.None },
        { KeyKind.Delete, 0x2E, KeyModifiers.None },
        { KeyKind.Enter, 0x0D, KeyModifiers.None },
        { KeyKind.Tab, 0x09, KeyModifiers.None },
        { KeyKind.Escape, 0x1B, KeyModifiers.None },
        { KeyKind.Shortcut, 'V', KeyModifiers.Control },
        { KeyKind.Shortcut, 'Z', KeyModifiers.Control },
        { KeyKind.Shortcut, 'A', KeyModifiers.Control },
        { KeyKind.Backspace, 0x08, KeyModifiers.Control },
        // Ctrl, Alt and Win by themselves, F2, a dead key, and the key that turns an input method on.
        { KeyKind.Other, 0xA2, KeyModifiers.None },
        { KeyKind.Other, 0xA4, KeyModifiers.None },
        { KeyKind.Other, 0x5B, KeyModifiers.None },
        { KeyKind.Other, 0x71, KeyModifiers.None },
        { KeyKind.Other, 0xDE, KeyModifiers.None },
        { KeyKind.Other, 0x19, KeyModifiers.None },
    };

    [Theory]
    [MemberData(nameof(KeysThatForget))]
    public void KeysThatMayMoveTheCaretOrChangeText_ForgetIt(KeyKind kind, int virtualKey, KeyModifiers modifiers)
    {
        Focus("");
        Type("hello te");
        Assert.True(_tracker.IsKnown);
        Press(Keys.Special(kind, virtualKey) with { Modifiers = modifiers });
        Assert.False(_tracker.IsKnown);
        Assert.Null(Type("h "));
    }

    [Theory]
    [InlineData('\uFFFD')]
    [InlineData('\u05B8')]
    [InlineData('\uD83D')]
    [InlineData('\u00A0')]
    public void CharactersTheHostMayNotTakeAsTyped_ForgetTheText(char c)
    {
        Focus("");
        Type("te" + c);
        Assert.False(_tracker.IsKnown);
    }

    [Theory]
    [InlineData(0xA0)]
    [InlineData(0xA1)]
    [InlineData(0x14)]
    public void ShiftAndCapsLock_KeepIt(int virtualKey)
    {
        Focus("");
        Type("t");
        Press(Keys.Special(KeyKind.Other, virtualKey));
        Assert.Equal("tEh ", Type("Eh ")!.Text);
    }

    [Fact]
    public void AClick_ForgetsTheText()
    {
        Focus("");
        Type("hello ");
        _pointer++;
        Assert.Null(Type("teh "));
    }

    [Fact]
    public void AnotherWindow_ForgetsTheText()
    {
        Focus("");
        Type("hello ");
        _window = 2;
        Assert.Null(Type("teh "));
    }

    [Fact]
    public void AnotherLayoutInsideAWord_ForgetsTheText_ButNotBetweenWords()
    {
        Focus("");
        Type("hello ");
        _layout = "il";
        Assert.Equal("hello שלום ", Type("שלום ")!.Text);
        Type("של");
        _layout = "us";
        Assert.Null(Type("ab "));
    }

    [Fact]
    public void FocusOnAnotherField_ForgetsTheText_AndOnTheSameFieldDoesNot()
    {
        Focus("");
        Type("te");
        _tracker.FocusMovedTo(Fields.Text("te"));
        Assert.True(_tracker.IsKnown);
        _tracker.FocusMovedTo(Fields.Text("te") with { FieldId = "other" });
        Assert.False(_tracker.IsKnown);

        Focus("");
        _tracker.FocusMovedTo(null);
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AFieldTheKeysMustNotBeFollowedIn_ForgetsTheText()
    {
        Focus("");
        Type("te");
        Read((FocusedField?)null);
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AReadThatShowsOtherText_ForgetsIt()
    {
        Focus("");
        Type("teh ");
        Read("the ");
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AReadBehindTheKeys_CountsAgainstThemOnlyOnceTheHostHadTime()
    {
        Focus("so ");
        Type("teh");
        Read("so t");
        Assert.True(_tracker.IsKnown);
        _clock.Advance(TypedTextTracker.SettleTime);
        Read("so t");
        Assert.False(_tracker.IsKnown);
    }

    [Fact]
    public void AfterAPause_OlderCharactersAreOnlyContext()
    {
        Focus("");
        Type("hello te");
        _clock.Advance(TypedTextTracker.Pause);
        var commit = Type("h ");
        Assert.Equal("hello teh ", commit!.Text);
        Assert.Equal(2, commit.TypedChars);
        Assert.False(_tracker.TryReplace(commit, 4, "the "));
    }

    [Fact]
    public void AFix_IsFollowed_AndASlowHostMayStillShowTheOldText()
    {
        Focus("");
        var commit = Type("so untill ")!;
        var before = _tracker.Mark(_window, _pointer);
        Assert.True(_tracker.TryReplace(commit, "untill ".Length, "until "));
        // Read before the fix, with something nobody typed: too old to say anything.
        _tracker.Observe(before, Fields.Text("other"));
        Read("so untill ");
        Read("so unt");
        Read("so until ");
        Assert.True(_tracker.IsKnown);
        Assert.Equal("so until teh ", Type("teh ")!.Text);
    }

    [Fact]
    public void AFix_IsRefusedOnceAnythingHappenedSinceTheSpace()
    {
        Focus("");
        var commit = Type("teh ")!;
        Assert.True(_tracker.IsCurrent(commit));
        Type("x");
        Assert.False(_tracker.IsCurrent(commit));
        Assert.False(_tracker.TryReplace(commit, 4, "the "));

        Focus("teh x");
        commit = Type(" teh ")!;
        _tracker.Forget();
        Assert.False(_tracker.TryReplace(commit, 4, "the "));
    }

    [Fact]
    public void SpacesAndPunctuation_EndNoWord()
    {
        Focus("");
        Assert.Null(Type("teh  "));
        Assert.Null(Type("teh, "));
        Assert.Null(Type("42 "));
    }

    [Fact]
    public void ALongDocumentReadThroughAMovingWindow_StaysKnown()
    {
        string window = string.Concat(Enumerable.Repeat("some words here ", 900));
        Focus(window[^14000..]);
        var commit = Type("teh ");
        Read((window + "teh ")[^14000..]);
        Assert.True(_tracker.IsKnown);
        Assert.EndsWith("here teh ", commit!.Text);
        Read((window + "the ")[^14000..]);
        Assert.False(_tracker.IsKnown);
    }

    [Theory]
    [InlineData("WINWORD", "", true)]
    [InlineData("chrome", "OmniboxViewViews", true)]
    [InlineData("chrome", "composer", false)]
    [InlineData("notepad", "", false)]
    public void FieldsThatRewriteTypedText_AreKnown(string process, string className, bool expected) =>
        Assert.Equal(
            expected, SelfEditingFieldDetector.EditsTypedText(Fields.Text("", process) with { ClassName = className }));
}
