using Cotabby.Core.Input;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Input;

/// <summary>
/// Tells whether the mouse was used since the last look, without a mouse hook, which would slow
/// every movement of the mouse.
/// </summary>
/// <remarks>
/// Windows remembers a press since the last time any program asked, so another program can take
/// that answer away. The pointer having moved gives most of those clicks away as well.
/// </remarks>
public sealed class PointerWatch : IPointerWatch
{
    /// <summary>Movement a knock on the desk makes, in pixels.</summary>
    private const int Jitter = 3;

    // Left, right, middle and the two side buttons.
    private static readonly int[] Buttons = [0x01, 0x02, 0x04, 0x05, 0x06];

    private readonly Lock _gate = new();
    private POINT _at;
    private int _uses;

    public int Poll()
    {
        lock (_gate)
        {
            bool used = false;
            // Every button is asked, so none leaves an old press for the next look.
            foreach (int button in Buttons) used |= GetAsyncKeyState(button) != 0;
            if (!GetCursorPos(out var at)) used = true;
            else if (Math.Abs(at.x - _at.x) > Jitter || Math.Abs(at.y - _at.y) > Jitter)
            {
                used = true;
                _at = at;
            }
            return used ? ++_uses : _uses;
        }
    }
}
