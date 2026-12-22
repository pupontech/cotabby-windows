using Cotabby.Core.Correction;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Correction;

public sealed class RetypeAppPresenceTests
{
    [Fact]
    public void Answer_IsKeptForASecondAndThenAskedAgain()
    {
        var clock = new ManualClock();
        var app = new FakeRetypeApp { Running = true };
        var presence = new RetypeAppPresence(app, clock);
        Assert.True(presence.IsRunning);

        app.Running = false;
        clock.Advance(RetypeAppPresence.RecheckAfter - TimeSpan.FromMilliseconds(1));
        Assert.True(presence.IsRunning);
        Assert.Equal(1, app.Checks);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(presence.IsRunning);
        Assert.Equal(2, app.Checks);
    }

    [Fact]
    public void Changed_IsRaisedOnlyWhenTheAnswerDiffers()
    {
        var clock = new ManualClock();
        var app = new FakeRetypeApp();
        var presence = new RetypeAppPresence(app, clock);
        int changes = 0;
        // The tray asks again while it handles the change.
        presence.Changed += () =>
        {
            changes++;
            _ = presence.IsRunning;
        };

        void Ask()
        {
            clock.Advance(RetypeAppPresence.RecheckAfter);
            _ = presence.IsRunning;
        }

        Ask();
        Ask();
        Assert.Equal(0, changes);
        app.Running = true;
        Ask();
        Ask();
        Assert.Equal(1, changes);
        app.Running = false;
        Ask();
        Assert.Equal(2, changes);
    }
}
