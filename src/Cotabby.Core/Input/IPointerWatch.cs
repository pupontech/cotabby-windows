namespace Cotabby.Core.Input;

/// <summary>
/// Notices the mouse being used between two looks. A click can move the caret with no key and no
/// focus event, so what was typed before it says nothing about the text before the caret any more.
/// </summary>
public interface IPointerWatch
{
    /// <summary>
    /// How many times a look found that the mouse had been clicked or moved since the look before
    /// it. Cheap enough for the keyboard hook's callback, and safe to use from any thread.
    /// </summary>
    int Poll();
}
