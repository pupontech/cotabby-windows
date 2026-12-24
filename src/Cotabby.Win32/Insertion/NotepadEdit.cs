using Cotabby.Core.Focus;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Insertion;

/// <summary>
/// Windows 11 Notepad can lose both backspaces and Unicode packets in a single SendInput.
/// Replace the verified range as one undoable edit. Never retry an uncertain edit with keys.
/// </summary>
internal static class NotepadEdit
{
    private const uint EM_GETSEL = 0xB0, EM_SETSEL = 0xB1, EM_LINEINDEX = 0xBB;
    private const uint EM_REPLACESEL = 0xC2, EM_GETLINE = 0xC4, EM_LINEFROMCHAR = 0xC9;
    private const int ES_PASSWORD = 0x20, ES_READONLY = 0x800;
    private const int MaxLine = 4096;

    public static bool AppliesTo(FocusedField field) =>
        field.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase)
        && field.ClassName.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);

    public static bool TryReplace(FocusedField field, int count, string text)
    {
        nint edit = field.NativeWindowHandle;
        if (!AppliesTo(field) || edit == 0 || field.HasSelection || !ForegroundTarget.CanEdit(field, field)
            || text.Contains('\0')) return false;
        uint thread = GetWindowThreadProcessId(edit, out uint pid);
        if (thread == 0 || pid != field.ProcessId) return false;
        bool Focused() => FocusedWindow(thread) == edit && GetAncestor(edit, GA_ROOT) == GetForegroundWindow()
            && (GetWindowLong(edit, GWL_STYLE) & (ES_MULTILINE | ES_PASSWORD | ES_READONLY)) == ES_MULTILINE;

        if (count <= 0 || count > field.PrecedingLength || !Focused()) return false;
        string expected = field.PrecedingText[^count..];
        // The hook can run just ahead of Notepad processing the committing space.
        if (!Matches(edit, expected, out int caret))
        {
            Thread.Sleep(12);
            if (!Focused() || !Matches(edit, expected, out caret)) return false;
        }
        return ReplaceSelection(edit, caret, count, text, Focused);
    }

    // EM_GETLINE returns display lines. A two-word correction may straddle a soft wrap.
    // Check backwards from the caret, with a bounded number of cross-process calls.
    internal static unsafe bool Matches(nint edit, string expected, out int caret)
    {
        if (!Selection(edit, out int start, out caret) || start != caret || caret < expected.Length
            || expected.Length == 0 || SyntheticKeys.HasLineBreak(expected)) return false;
        char* buffer = stackalloc char[MaxLine];
        int remaining = expected.Length;
        for (int lines = 0; lines < 3; lines++)
        {
            if (!Send(edit, EM_LINEFROMCHAR, start - 1, 0, out var line) || line < 0
                || !Send(edit, EM_LINEINDEX, line, 0, out var index) || index < 0) return false;
            int end = start - (int)index;
            if (end is <= 0 or > MaxLine) return false;
            int take = Math.Min(end, remaining);
            buffer[0] = (char)end;
            if (!Send(edit, EM_GETLINE, line, (nint)buffer, out var read) || read < end
                || !new ReadOnlySpan<char>(buffer + end - take, take)
                    .SequenceEqual(expected.AsSpan(remaining - take, take))) return false;
            remaining -= take;
            if (remaining == 0) return true;
            start -= take;
        }
        return false;
    }

    internal static unsafe bool ReplaceSelection(nint edit, int caret, int count, string text, Func<bool> focused)
    {
        int from = caret - count;
        if (!focused() || !Selection(edit, out int start, out int end) || start != caret || end != caret) return false;
        if (Send(edit, EM_SETSEL, from, caret, out _)
            && Selection(edit, out start, out end) && start == from && end == caret && focused())
        {
            fixed (char* value = text)
            {
                if (Send(edit, EM_REPLACESEL, 1, (nint)value, out _)) return true;
            }
        }
        // If focus moved, do not leave the typo selected for the next keystroke.
        if (Selection(edit, out start, out end) && start == from && end == caret)
            Send(edit, EM_SETSEL, caret, caret, out _);
        return false;
    }

    private static unsafe bool Selection(nint edit, out int start, out int end)
    {
        int a = -1, b = -1;
        bool ok = Send(edit, EM_GETSEL, (nint)(&a), (nint)(&b), out _);
        start = a;
        end = b;
        return ok && a >= 0 && b >= a;
    }

    private static bool Send(nint edit, uint message, nint w, nint l, out nint result) =>
        SendMessageTimeout(edit, message, w, l, SMTO_ABORTIFHUNG, 20, out result) != 0;
}
