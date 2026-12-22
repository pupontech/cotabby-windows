using System.IO;
using Cotabby.Core.Correction;

namespace Cotabby.Win32.Input;

/// <summary>
/// Finds the Retype app by the named mutex its daemon holds for as long as it runs
/// (<c>WINDOWS_SINGLE_INSTANCE_MUTEX</c> in retype's <c>platform_win.rs</c>).
/// </summary>
/// <remarks>
/// The mutex is only ever opened. Creating it would make Retype think it already runs.
/// </remarks>
public sealed class RetypeAppProbe(string mutexName = RetypeAppProbe.MutexName) : IRetypeAppProbe
{
    public const string MutexName = @"Local\RetypeSingleInstanceMutex";

    public bool IsRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(mutexName, out var mutex)) return false;
            // Closed at once, so this handle does not keep the name alive after Retype exits.
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // It exists, but its owner runs with more rights, such as an elevated Retype.
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
