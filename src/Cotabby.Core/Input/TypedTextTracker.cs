using System.Globalization;
using System.Text;
using Cotabby.Core.Focus;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Input;

/// <summary>What a read of the field is compared with, taken before the read starts.</summary>
/// <param name="Epoch">Changes when the typed text is forgotten or replaced, which makes the read too old.</param>
/// <param name="Version">Changes with every key.</param>
/// <param name="Typed">How many typed characters were tracked. The host may still owe later ones.</param>
/// <param name="Settled">No key came for long enough that the host has shown them all.</param>
public readonly record struct TypedTextMark(int Epoch, long Version, int Typed, bool Settled);

/// <summary>A word a space just ended, known from the keys alone.</summary>
/// <param name="Text">The text before the caret, ending in the word and the space.</param>
/// <param name="TypedChars">How many characters at its end were typed as tracked keys, so an edit may delete them.</param>
/// <param name="Field">The field as it was last read.</param>
/// <param name="Window">The window the keys went to.</param>
/// <param name="At">When the space was typed, as a timestamp of the clock.</param>
public sealed record TypedCommit(
    long Version, string Text, int TypedChars, FocusedField Field, nint Window, string? Layout, long At);

/// <summary>
/// Follows the text before the caret from the keys typed, so a finished word is known without
/// waiting for a read of the field.
/// </summary>
/// <remarks>
/// <para>
/// The text is only known once a read of the field showed the tracked keys at the caret, which
/// gives the text before them. It is unknown again after anything that may move the caret or change
/// the text in a way the keys do not tell, and after a read that shows something else. Only
/// characters typed since are offered for an edit: the text a read gave is context, so a read that
/// was wrong never makes an edit delete what the user did not just type.
/// </para>
/// <para>
/// Keys arrive on the hook thread, reads on the thread pool and edits on the UI thread. Nothing
/// here calls out while it holds its lock.
/// </para>
/// </remarks>
public sealed class TypedTextTracker(TimeProvider? clock = null)
{
    /// <summary>How long the host may take to show a key before a read without it counts against the keys.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// After a pause this long the characters before it are only context, since a caret moved by
    /// touch or by the app in the meantime raises no key.
    /// </summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);

    private const int VkCapsLock = 0x14;

    /// <summary>Texts this long are read through a moving window, so only their ends are compared.</summary>
    private const int LongText = 8 * 1024;
    private const int ComparedTail = 1024;

    private const int MaxContext = 16 * 1024;
    private const int MaxTyped = 512;
    private const int MaxEarlier = 8;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();

    /// <summary>The text before the tracked keys, or null while it is not known.</summary>
    private string? _context;
    private readonly StringBuilder _typed = new();
    private FocusedField? _field;

    // Texts from before a Backspace or a fix that a slow host may still show, each with the length
    // that was typed before it.
    private readonly List<(string Text, int ContextLength)> _earlier = [];

    private int _epoch;
    private long _version;
    private int _pointerUses;
    private nint _window;
    private string? _layout;
    private long? _changedAt;

    /// <summary>True while the text before the caret is known from the keys.</summary>
    public bool IsKnown
    {
        get { lock (_gate) return _context is not null; }
    }

    /// <summary>Follows one key down that reaches the host. Returns the word it ended when the text is known.</summary>
    /// <param name="window">The window in front.</param>
    /// <param name="layout">That window's keyboard layout.</param>
    /// <param name="pointerUses">What <see cref="IPointerWatch.Poll"/> says now.</param>
    public TypedCommit? Key(KeyboardEvent ev, nint window, string? layout, int pointerUses)
    {
        lock (_gate)
        {
            _version++;
            ForgetIfMoved(window, pointerUses);
            if (_changedAt is { } last && _clock.GetElapsedTime(last) >= Pause) KeepAsContext();
            long now = _clock.GetTimestamp();
            _changedAt = now;
            if (layout != _layout)
            {
                if (_typed.Length > 0 && _typed[^1] != ' ') Clear();
                _layout = layout;
            }

            switch (ev.Kind)
            {
                case KeyKind.Character when !ev.HasNonShiftModifier && IsPlain(ev.Character):
                    Append(ev.Character);
                    break;
                case KeyKind.Backspace when !ev.HasNonShiftModifier && _typed.Length > 0:
                    Remember();
                    _typed.Length--;
                    return null;
                case KeyKind.Other when ev.VirtualKey is 0x10 or 0xA0 or 0xA1 or VkCapsLock:
                    return null;
                default:
                    Clear();
                    return null;
            }

            if (ev.Character != ' ' || _context is null || _field is not { } field
                || _typed.Length < 2 || !EndsWord(_typed[^2]))
            {
                return null;
            }
            return new TypedCommit(_version, Text(), _typed.Length, field, window, layout, now);
        }
    }

    /// <summary>Takes note of the keys so far, just before the field is read.</summary>
    public TypedTextMark Mark(nint window, int pointerUses)
    {
        lock (_gate)
        {
            if (ForgetIfMoved(window, pointerUses)) _changedAt = _clock.GetTimestamp();
            bool settled = _changedAt is not { } last || _clock.GetElapsedTime(last) >= SettleTime;
            return new TypedTextMark(_epoch, _version, _typed.Length, settled);
        }
    }

    /// <summary>Checks the keys against a read of the field, and learns the text before them from it.</summary>
    /// <param name="mark">Taken before the read started.</param>
    /// <param name="field">What was read, or null when the keys must not be followed there.</param>
    public void Observe(TypedTextMark mark, FocusedField? field)
    {
        string shown = field is null ? "" : SuggestionSessionReconciler.SpaceNormalized(field.PrecedingText);
        lock (_gate)
        {
            if (mark.Epoch != _epoch) return;
            if (field is null)
            {
                Clear();
                return;
            }
            if (_context is null)
            {
                // With no key to recognize, the text only counts once the last key has surely been applied.
                if (mark.Typed > 0 || mark.Settled) Learn(shown, mark.Typed, field);
                return;
            }
            if (!field.IsSameField(_field!))
            {
                Clear();
                return;
            }
            if (Same(Text(), shown))
            {
                _earlier.Clear();
                _field = field;
                return;
            }
            if ((mark.Settled && mark.Version == _version) || !MayStillShow(shown)) Clear();
        }
    }

    /// <summary>Focus moved. The keys are kept when it is still the field they were typed in.</summary>
    public void FocusMovedTo(FocusedField? field)
    {
        lock (_gate)
        {
            // Unknown text is only learned from a read that ends with it, wherever focus is.
            if (_context is null || (field is not null && field.IsSameField(_field!))) return;
            Clear();
        }
    }

    /// <summary>Records that Cotabby is about to replace the end of the text. False when the text moved on since.</summary>
    public bool TryReplace(TypedCommit commit, int deleteCount, string text)
    {
        lock (_gate)
        {
            if (commit.Version != _version || _context is null || deleteCount > _typed.Length) return false;
            Remember();
            _typed.Length -= deleteCount;
            _typed.Append(text);
            // Reads under way may show the text from before the edit.
            _epoch++;
            _version++;
            _changedAt = _clock.GetTimestamp();
            return true;
        }
    }

    /// <summary>True when nothing was typed or changed since the word ended.</summary>
    public bool IsCurrent(TypedCommit commit)
    {
        lock (_gate) return commit.Version == _version && _context is not null;
    }

    /// <summary>The text before the caret changed in a way the keys do not tell.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _version++;
            _changedAt = _clock.GetTimestamp();
            Clear();
        }
    }

    /// <summary>True when both are the same text before the caret, or its end for a long text.</summary>
    public static bool Same(ReadOnlySpan<char> one, ReadOnlySpan<char> other)
    {
        if (one.Length < LongText || other.Length < LongText) return one.SequenceEqual(other);
        return one[^ComparedTail..].SequenceEqual(other[^ComparedTail..]);
    }

    /// <summary>A character every host inserts as typed and one Backspace removes.</summary>
    private static bool IsPlain(char c) =>
        c == ' ' || (!char.IsWhiteSpace(c) && !char.IsControl(c) && !char.IsSurrogate(c) && c != '\uFFFD'
            && char.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.PrivateUse));

    private static bool EndsWord(char c) => char.IsLetter(c) || c is '\'' or '’' or '-';

    private string Text() => _context + _typed;

    private void Append(char c)
    {
        _typed.Append(c);
        if (_typed.Length > MaxTyped) KeepAsContext();
    }

    private bool ForgetIfMoved(nint window, int pointerUses)
    {
        if (window == _window && pointerUses == _pointerUses) return false;
        _window = window;
        _pointerUses = pointerUses;
        Clear();
        return true;
    }

    private void Learn(string shown, int atLeast, FocusedField field)
    {
        string typed = _typed.ToString();
        for (int count = typed.Length; count >= atLeast; count--)
        {
            if (!shown.AsSpan().EndsWith(typed.AsSpan(0, count), StringComparison.Ordinal)) continue;
            _context = shown[..^count];
            _field = field;
            return;
        }
    }

    /// <summary>True when the read is the text at an earlier key, which a slow host may still show.</summary>
    private bool MayStillShow(string shown)
    {
        if (IsStartOf(Text(), _context!.Length)) return true;
        foreach (var (text, contextLength) in _earlier)
        {
            if (IsStartOf(text, contextLength)) return true;
        }
        return false;

        bool IsStartOf(string text, int from)
        {
            for (int length = text.Length; length >= from; length--)
            {
                if (Same(text.AsSpan(0, length), shown)) return true;
            }
            return false;
        }
    }

    private void Remember()
    {
        if (_context is null) return;
        if (_earlier.Count == MaxEarlier) _earlier.RemoveAt(0);
        _earlier.Add((Text(), _context.Length));
    }

    /// <summary>Makes the typed characters context, which no edit deletes.</summary>
    private void KeepAsContext()
    {
        if (_typed.Length == 0) return;
        if (_context is null)
        {
            Clear();
            return;
        }
        Remember();
        _context = Text();
        if (_context.Length > MaxContext) _context = _context[^(MaxContext / 2)..];
        _typed.Clear();
    }

    private void Clear()
    {
        _context = null;
        _field = null;
        _typed.Clear();
        _earlier.Clear();
        _epoch++;
    }
}
