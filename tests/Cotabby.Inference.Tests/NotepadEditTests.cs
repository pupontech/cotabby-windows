using System.Runtime.InteropServices;
using Cotabby.Win32.Insertion;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Inference.Tests;

public class NotepadEditTests
{
    [Theory]
    [InlineData("that woudl ", "woudl ", "would ", "that would ")]
    [InlineData("thnk you ", "thnk you ", "thank you ", "thank you ")]
    [InlineData("שלום teh ", "teh ", "the ", "שלום the ")]
    [InlineData("📚 teh ", "teh ", "the ", "📚 the ")]
    public void ReplacesOnlyTheVerifiedSuffixAndSupportsUndo(string before, string typo, string fix, string after)
    {
        using var host = new Document(before + "next");
        host.Select(before.Length, before.Length);
        Assert.True(NotepadEdit.Matches(host.Handle, typo, out int caret));
        Assert.True(NotepadEdit.ReplaceSelection(host.Handle, caret, typo.Length, fix, () => true));
        Assert.Equal(after + "next", WindowTitle(host.Handle));
        host.Undo();
        Assert.Equal(before + "next", WindowTitle(host.Handle));
    }

    [Fact]
    public void ASoftWrapCanSplitTheWordsOfACorrection()
    {
        // Find a width that wraps between the words with the machine's default font.
        for (int width = 32; width <= 160; width += 4)
        {
            using var host = new Document("ware you ", width);
            host.Select(9, 9);
            SendMessageTimeout(host.Handle, 0xC9, 8, 0, 0, 100, out var line);
            SendMessageTimeout(host.Handle, 0xBB, line, 0, 0, 100, out var start);
            if (start != 5) continue;
            Assert.True(NotepadEdit.Matches(host.Handle, "ware you ", out _));
            Assert.False(NotepadEdit.Matches(host.Handle, "were you ", out _));
            return;
        }
        Assert.Fail("RichEdit did not wrap the test phrase.");
    }

    [Fact]
    public void UsesTheCaretLineAndRejectsCrossLineReplacements()
    {
        using var host = new Document("first\r\nteh ");
        host.Select(-1, -1);
        Assert.True(NotepadEdit.Matches(host.Handle, "teh ", out _));
        Assert.False(NotepadEdit.Matches(host.Handle, "first\rteh ", out _));
    }

    [Fact]
    public void RejectsChangedTextSelectionsAndMovedCarets()
    {
        using var host = new Document("abc teh ");
        host.Select(8, 8);
        Assert.False(NotepadEdit.Matches(host.Handle, "the ", out _));
        Assert.True(NotepadEdit.Matches(host.Handle, "teh ", out int caret));
        host.Select(6, 8);
        Assert.False(NotepadEdit.Matches(host.Handle, "teh ", out _));
        host.Select(3, 3);
        Assert.False(NotepadEdit.ReplaceSelection(host.Handle, caret, 4, "the ", () => true));
        Assert.Equal("abc teh ", WindowTitle(host.Handle));
    }

    [Fact]
    public void RestoresCaretIfFocusLeavesBeforeReplacement()
    {
        using var host = new Document("teh ");
        host.Select(4, 4);
        int checks = 0;
        Assert.False(NotepadEdit.ReplaceSelection(host.Handle, 4, 4, "the ", () => ++checks == 1));
        Assert.True(NotepadEdit.Matches(host.Handle, "teh ", out int caret));
        Assert.Equal(4, caret);
    }

    // Real RichEdit, hidden and created on the calling thread. Never sends input to the user.
    private sealed class Document : IDisposable
    {
        private readonly nint _library = NativeLibrary.Load("msftedit.dll");
        public nint Handle { get; }

        public Document(string text, int width = 800)
        {
            const uint WS_POPUP = 0x80000000; // No title bar imposing a minimum width.
            Handle = CreateWindowEx(0, "RICHEDIT50W", text, WS_POPUP | ES_MULTILINE, 0, 0, width, 200, 0, 0, 0, 0);
            Assert.NotEqual(0, Handle);
        }

        public void Select(int start, int end) => SendMessageTimeout(Handle, 0xB1, start, end, 0, 100, out _);
        public void Undo() => SendMessageTimeout(Handle, 0x304, 0, 0, 0, 100, out _);

        public void Dispose()
        {
            DestroyWindow(Handle);
            NativeLibrary.Free(_library);
        }
    }
}
