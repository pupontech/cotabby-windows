using Cotabby.Core.Correction;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

/// <summary>
/// Fixes a word the moment a space ends it, from the keys typed instead of a read of the field,
/// which can take longer than the user needs to type on.
/// </summary>
/// <remarks>
/// The hook's callback only follows the key and begins a hold. It does not ask the engine or look
/// for the Retype app, which its deadline has no room for. The UI context does both, ahead of
/// anything else it does for the space, so no request can fix the same word meanwhile. When the
/// text is not known, or anything speaks against the fix, the space goes the usual way and the word
/// is checked once the field shows it.
/// </remarks>
public sealed partial class SuggestionCoordinator
{
    /// <summary>
    /// A space handled later than this is left to the usual check. The hold on the keys after it
    /// ends by itself after <see cref="KeyHold.MaxHold"/>, and an edit sent then would mix with them.
    /// </summary>
    private static readonly TimeSpan TypedFixDeadline = KeyHold.MaxHold / 2;

    private readonly TypedTextTracker _typedText;
    private readonly IPointerWatch? _pointer;
    private int _learningTypedText;

    /// <summary>True while the text before the caret is known from the keys.</summary>
    public bool KnowsTypedText => _typedText.IsKnown;

    /// <summary>True when a word may be fixed without asking the user. Read on the hook thread.</summary>
    private bool FixesTypedWords(SuggestionSettings settings) =>
        _retype is { StoodAside: false } && _keyboardLayout is not null && settings.Enabled && settings.RetypeEnabled
        && (settings.AutoSwitchKeyboardLayout
            || (settings.Typos.SuppressCompletionsOnTypo && settings.Typos.AutomaticallyFixTypos));

    /// <summary>Follows a key on its way to the host. Runs on the hook thread.</summary>
    private TypedCommit? TrackTypedKey(KeyboardEvent ev)
    {
        if (!FixesTypedWords(_settings))
        {
            _typedText.Forget();
            return null;
        }
        return _typedText.Key(
            ev, _keyboardLayout!.GetForegroundWindow(), _keyboardLayout.GetActiveLayoutCode(), _pointer?.Poll() ?? 0);
    }

    /// <summary>Reads the field and checks the typed text against it.</summary>
    private FocusedField? RefreshAndCompare()
    {
        if (!FixesTypedWords(_settings)) return _focus.Refresh();
        var mark = _typedText.Mark(_keyboardLayout!.GetForegroundWindow(), _pointer?.Poll() ?? 0);
        var field = _focus.Refresh();
        _typedText.Observe(mark, field is not null && MayFollowKeysIn(field) ? field : null);
        return field;
    }

    private bool MayFollowKeysIn(FocusedField field) =>
        SuggestionAvailability.DisabledReason(_settings, field) is null
        && field.ImeLanguageId == 0 && !field.HostIsPredicting
        && !SelfEditingFieldDetector.EditsTypedText(field);

    /// <summary>
    /// Reads a newly focused field once the last key has been applied, so the first word typed in
    /// it can be fixed as well.
    /// </summary>
    private void LearnTypedText(FocusedField? field)
    {
        if (field is null || _typedText.IsKnown || !FixesTypedWords(_settings) || !MayFollowKeysIn(field)) return;
        if (Interlocked.Exchange(ref _learningTypedText, 1) != 0) return;
        LogFailure(Task.Run(async () =>
        {
            try
            {
                var mark = _typedText.Mark(_keyboardLayout!.GetForegroundWindow(), _pointer?.Poll() ?? 0);
                // A little longer than the time asked for, since a timer may fire early by a tick.
                if (!mark.Settled) await Task.Delay(TypedTextTracker.SettleTime * 1.1, _clock).ConfigureAwait(false);
                RefreshAndCompare();
            }
            finally
            {
                Volatile.Write(ref _learningTypedText, 0);
            }
        }), "Reading the text of the focused field");
    }

    // Kept out of OnKeyEvent so its locals are not captured, which would allocate on every hook callback.
    private void PostTypedCommit(KeyboardEvent ev, TypedCommit commit, IKeyHold hold) => Post(() =>
    {
        Task? following = null;
        try
        {
            var advice = AdviseTyped(commit);
            HandleEvent(ev, fixesWord: advice is not null);
            if (advice is { } fix) following = ApplyTypedFix(ev, commit, fix);
        }
        finally
        {
            Interlocked.Decrement(ref _keysOnTheirWay);
            if (following is null) hold.Release();
            else LogFailure(ReleaseAfterAsync(following, hold), "Switching the keyboard layout");
        }
    });

    private static async Task ReleaseAfterAsync(Task work, IKeyHold hold)
    {
        try
        {
            await work.ConfigureAwait(false);
        }
        finally
        {
            hold.Release();
        }
    }

    /// <summary>The automatic fix for a word known from its keys, or null to leave it to the usual check.</summary>
    private RetypeAdvice? AdviseTyped(TypedCommit commit)
    {
        try
        {
            var settings = _settings;
            if (_clock.GetElapsedTime(commit.At) >= TypedFixDeadline || !_typedText.IsCurrent(commit)) return null;
            if (PausedReason() is not null || !MayFollowKeysIn(commit.Field) || _ime.LanguageId != 0) return null;
            // An accepted suggestion still on its way changes the text the word stands in.
            if (!_insertChain.IsCompleted || WasFixedBefore(commit.Text)) return null;
            if (_keyboardLayout!.GetForegroundWindow() != commit.Window
                || _keyboardLayout.GetActiveLayoutCode() != commit.Layout)
            {
                return null;
            }
            var advice = _retype!.Advise(commit.Text, settings);
            return advice.Decision.Action == TypoGateAction.ApplyCorrection
                && advice.Replacement is { } fix && fix.DeletingUtf16Count <= commit.TypedChars
                ? advice
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Checking a typed word failed.");
            return null;
        }
    }

    /// <summary>Sends the fix. Returns the layout switch to wait for before the held keys go on, or null.</summary>
    private Task? ApplyTypedFix(KeyboardEvent ev, TypedCommit commit, RetypeAdvice advice)
    {
        var fix = advice.Replacement!.Value;
        bool sent = false;
        try
        {
            sent = _clock.GetElapsedTime(commit.At) < TypedFixDeadline
                && _typedText.TryReplace(commit, fix.DeletingUtf16Count, fix.ReplacementText)
                && _inserter.TryReplaceTyped(FieldAt(commit), fix.DeletingUtf16Count, fix.ReplacementText);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fixing a typed word failed.");
        }
        if (!sent)
        {
            _logger.LogDebug("A typed word was left to be checked once the field shows it.");
            _typedText.Forget();
            SchedulePrediction(ev.Character);
            return null;
        }

        _logger.LogInformation("Fixed a word from its keys.");
        _lastAutoFixedText = commit.Text;
        CancelSession("a typed word was fixed", remember: false);
        // The host has likely not shown the word itself yet, so the read waits for the whole corrected text.
        var corrected = Edited(FieldAt(commit), fix);
        SetPublishBaseline(corrected);
        SchedulePrediction(typed: null, shows: corrected.PrecedingText);
        return advice.SwitchToLayout is { Length: > 0 } layout ? FollowLayoutAsync(layout, commit.Window) : null;
    }

    /// <summary>The field as it reads once the host shows the word and its space.</summary>
    private static FocusedField FieldAt(TypedCommit commit) =>
        commit.Field with { Text = commit.Text + commit.Field.TrailingText, CaretOffset = commit.Text.Length };

    /// <summary>True when the last automatic fix was applied to this very text, so the host ignored it or the user undid it.</summary>
    private bool WasFixedBefore(string preceding) =>
        _lastAutoFixedText is { } last
        && IsSameText(last, preceding);

    private static bool IsSameText(string one, string other) => TypedTextTracker.Same(
        SuggestionSessionReconciler.SpaceNormalized(one), SuggestionSessionReconciler.SpaceNormalized(other));
}
