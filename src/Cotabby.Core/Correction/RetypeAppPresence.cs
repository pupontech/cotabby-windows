namespace Cotabby.Core.Correction;

/// <summary>Asks Windows whether the separate Retype app is running.</summary>
public interface IRetypeAppProbe
{
    bool IsRunning();
}

/// <summary>
/// Whether the separate Retype app is running, which then has the typo fixes and layout switches to
/// itself. It has its own keyboard hook and corrects the same words, so both apps would edit one
/// word at the same moment.
/// </summary>
/// <remarks>
/// Asked for every committed word, so the answer is kept for <see cref="RecheckAfter"/>. It opens a
/// system object, so it must not be asked from the keyboard hook's callback.
/// </remarks>
public sealed class RetypeAppPresence(IRetypeAppProbe probe, TimeProvider? clock = null)
{
    /// <summary>What the tray and Settings say while Retype runs.</summary>
    public const string Note = "Retype is running and handles typo fixes";

    public static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private long _checkedAt;
    private bool? _running;
    private volatile bool _wasRunning;

    /// <summary>Raised on the asking thread when an answer differs from the one before it.</summary>
    public event Action? Changed;

    /// <summary>The last answer, without asking again. Safe in the keyboard hook's callback.</summary>
    public bool WasRunning => _wasRunning;

    public bool IsRunning
    {
        get
        {
            bool running;
            lock (_gate)
            {
                if (_running is { } known && _clock.GetElapsedTime(_checkedAt) < RecheckAfter) return known;
                running = probe.IsRunning();
                bool changed = _running is { } before && before != running;
                _running = running;
                _wasRunning = running;
                _checkedAt = _clock.GetTimestamp();
                if (!changed) return running;
            }
            Changed?.Invoke();
            return running;
        }
    }
}
