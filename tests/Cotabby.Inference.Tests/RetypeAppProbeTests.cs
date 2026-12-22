using System.Security.AccessControl;
using System.Security.Principal;
using Cotabby.Win32.Input;

namespace Cotabby.Inference.Tests;

public class RetypeAppProbeTests
{
    [Fact]
    public void FindsTheMutexWhileItExistsAndNeverCreatesIt()
    {
        string name = $@"Local\CotabbyTest.{Guid.NewGuid():N}";
        var probe = new RetypeAppProbe(name);
        Assert.False(probe.IsRunning());
        Assert.False(probe.IsRunning());

        // Not owned, as Retype holds its own.
        using (new Mutex(initiallyOwned: false, name, out bool createdNew))
        {
            Assert.True(createdNew);
            Assert.True(probe.IsRunning());
        }
        Assert.False(probe.IsRunning());
    }

    [Fact]
    public void AMutexThatMayNotBeOpened_CountsAsRunning()
    {
        string name = $@"Local\CotabbyTest.{Guid.NewGuid():N}";
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Deny));
        using (MutexAcl.Create(initiallyOwned: false, name, out _, security))
        {
            Assert.True(new RetypeAppProbe(name).IsRunning());
        }
    }
}
