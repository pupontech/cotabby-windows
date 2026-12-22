using Cotabby.Core.Correction;

namespace Cotabby.Core.Tests.Correction;

public sealed class CorrectionSwitchesTests
{
    public static TheoryData<bool, bool, bool> AllStates()
    {
        var states = new TheoryData<bool, bool, bool>();
        for (int i = 0; i < 8; i++) states.Add((i & 1) != 0, (i & 2) != 0, (i & 4) != 0);
        return states;
    }

    [Theory]
    [MemberData(nameof(AllStates))]
    public void SwitchingOneFeature_NeverChangesTheOther(bool engine, bool typos, bool layouts)
    {
        var before = new CorrectionSwitches(engine, typos, layouts);
        foreach (bool on in new[] { true, false })
        {
            Assert.Equal(before.SwitchesLayouts, before.WithTypos(on).SwitchesLayouts);
            Assert.Equal(on, before.WithTypos(on).FixesTypos);
            Assert.Equal(before.FixesTypos, before.WithLayouts(on).FixesTypos);
            Assert.Equal(on, before.WithLayouts(on).SwitchesLayouts);
        }
    }

    [Theory]
    [InlineData(true, true, false, true, "Typo correction and Hebrew / English switching only")]
    [InlineData(true, false, false, true, "Typo correction only")]
    [InlineData(false, true, false, true, "Hebrew / English switching only")]
    [InlineData(false, false, false, false, "Autocomplete and typo correction are off")]
    [InlineData(true, true, true, false, RetypeAppPresence.Note)]
    [InlineData(false, true, true, false, RetypeAppPresence.Note)]
    [InlineData(false, false, true, false, "Autocomplete and typo correction are off")]
    public void StatusWithoutCompletions_SaysWhatStillRuns(bool typos, bool layouts, bool retypeApp, bool ready, string text) =>
        Assert.Equal((ready, text), new CorrectionSwitches(true, typos, layouts).StatusWithoutCompletions(retypeApp));

    [Fact]
    public void Status_IsOffWhenTheEngineIs() =>
        Assert.False(new CorrectionSwitches(false, true, true).StatusWithoutCompletions(false).Ready);
}
