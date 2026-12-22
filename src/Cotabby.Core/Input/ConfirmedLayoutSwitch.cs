namespace Cotabby.Core.Input;

public enum LayoutSwitchOutcome
{
    /// <summary>The window reports the new layout.</summary>
    Confirmed,

    /// <summary>The window took the request but did not report the new layout in time.</summary>
    Unconfirmed,

    /// <summary>Another window came to the front, so nothing was asked of it, or nothing more is waited for.</summary>
    WindowChanged,

    /// <summary>The request could not be sent, as when the layout is not installed.</summary>
    Refused,
}

/// <summary>
/// Switches the keyboard layout and waits until the window reports it. Windows only takes the
/// request then and there, and the app acts on it later. Keys sent as virtual keys before that
/// come out in the old layout, both in the app and in the keyboard hook's own reading of them.
/// </summary>
public static class ConfirmedLayoutSwitch
{
    /// <summary>The longest wait. Typed keys are held for it, and their hold ends after a second in all.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    /// <param name="window">The window the corrected text went to. No other window is switched.</param>
    public static async Task<LayoutSwitchOutcome> RunAsync(
        IKeyboardLayoutService layouts, string targetLayoutCode, nint window, TimeProvider clock)
    {
        if (layouts.GetForegroundWindow() != window) return LayoutSwitchOutcome.WindowChanged;
        if (!layouts.SwitchLayout(targetLayoutCode, window)) return LayoutSwitchOutcome.Refused;

        // Measured, not counted in polls: Windows rounds a short delay up to its timer tick.
        long started = clock.GetTimestamp();
        while (true)
        {
            // The active layout is the foreground window's, so it says nothing about another one.
            if (layouts.GetForegroundWindow() != window) return LayoutSwitchOutcome.WindowChanged;
            if (layouts.GetActiveLayoutCode() == targetLayoutCode) return LayoutSwitchOutcome.Confirmed;
            if (clock.GetElapsedTime(started) >= MaxWait) return LayoutSwitchOutcome.Unconfirmed;
            await Task.Delay(PollInterval, clock).ConfigureAwait(false);
        }
    }
}
