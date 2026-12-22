namespace Cotabby.Core.Focus;

/// <summary>
/// Identifies fields that change typed text by themselves, through AutoCorrect or inline
/// completion. There the keys typed do not tell what stands before the caret, only a read does.
/// </summary>
public static class SelfEditingFieldDetector
{
    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Office and LibreOffice AutoCorrect words at the space that ends them. Excel also
        // completes a cell from its column.
        "WINWORD", "OUTLOOK", "olk", "POWERPNT", "ONENOTE", "EXCEL", "soffice", "soffice.bin",
        // Visual Studio completes a name at the space after it.
        "devenv",
    };

    /// <summary>Class of the address bar in Chromium browsers, which completes inline as the user types.</summary>
    private const string ChromiumAddressBar = "OmniboxViewViews";

    public static bool EditsTypedText(FocusedField field) =>
        ProcessNames.Contains(field.ProcessName) || field.ClassName == ChromiumAddressBar;
}
