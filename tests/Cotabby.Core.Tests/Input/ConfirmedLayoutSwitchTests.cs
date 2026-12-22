using Cotabby.Core.Input;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Input;

public sealed class ConfirmedLayoutSwitchTests
{
    private readonly ManualClock _clock = new();
    private readonly FakeLayouts _layouts = new("us") { FollowsRequests = false };

    private Task<LayoutSwitchOutcome> Switch(nint window = 1) =>
        ConfirmedLayoutSwitch.RunAsync(_layouts, "il", window, _clock).WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task EndsOnceTheWindowReportsTheLayout()
    {
        int reads = 0;
        _layouts.BeforeRead = () =>
        {
            if (++reads == 3) _layouts.Active = "il";
        };
        Assert.Equal(LayoutSwitchOutcome.Confirmed, await Switch());
        Assert.Equal(3, reads);
        Assert.Equal(["il"], _layouts.Switches);
    }

    [Fact]
    public async Task GivesUpAfterTheLongestWait()
    {
        int reads = 0;
        _layouts.BeforeRead = () =>
        {
            reads++;
            _clock.Advance(TimeSpan.FromMilliseconds(100));
        };
        Assert.Equal(LayoutSwitchOutcome.Unconfirmed, await Switch());
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task AnotherWindowInFront_IsNotSwitched()
    {
        Assert.Equal(LayoutSwitchOutcome.WindowChanged, await Switch(window: 2));
        Assert.Empty(_layouts.Switches);
    }

    [Fact]
    public async Task AWindowThatLeavesTheFrontMeanwhile_IsNotWaitedFor()
    {
        _layouts.BeforeRead = () => _layouts.Foreground = 2;
        Assert.Equal(LayoutSwitchOutcome.WindowChanged, await Switch());
    }

    [Fact]
    public async Task ARefusedRequest_IsNotWaitedFor()
    {
        _layouts.RefusesRequests = true;
        Assert.Equal(LayoutSwitchOutcome.Refused, await Switch());
    }
}
