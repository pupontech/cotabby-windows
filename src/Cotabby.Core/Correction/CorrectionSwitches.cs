namespace Cotabby.Core.Correction;

/// <summary>
/// The two correction features the tray switches, over the three settings behind them. Both need
/// the engine, and turning one on must not bring the other back with it.
/// </summary>
/// <param name="Engine">The retype engine runs at all.</param>
/// <param name="Typos">Typos are looked for when the engine runs.</param>
/// <param name="Layouts">Wrong-layout words are looked for when the engine runs.</param>
public readonly record struct CorrectionSwitches(bool Engine, bool Typos, bool Layouts)
{
    public bool FixesTypos => Engine && Typos;

    public bool SwitchesLayouts => Engine && Layouts;

    /// <summary>Turning typo correction off leaves the engine on for layout switching.</summary>
    public CorrectionSwitches WithTypos(bool on) =>
        on ? new(Engine: true, Typos: true, Layouts: SwitchesLayouts) : this with { Typos = false };

    public CorrectionSwitches WithLayouts(bool on) =>
        on ? new(Engine: true, Typos: FixesTypos, Layouts: true) : this with { Layouts = false };

    /// <summary>What Cotabby still does with writing completions off, and whether that is anything.</summary>
    public (bool Ready, string Text) StatusWithoutCompletions(bool retypeAppRunning) => (FixesTypos, SwitchesLayouts) switch
    {
        (false, false) => (false, "Autocomplete and typo correction are off"),
        _ when retypeAppRunning => (false, RetypeAppPresence.Note),
        (true, true) => (true, "Typo correction and Hebrew / English switching only"),
        (true, false) => (true, "Typo correction only"),
        (false, true) => (true, "Hebrew / English switching only"),
    };
}
