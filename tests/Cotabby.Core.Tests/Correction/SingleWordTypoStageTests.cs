using Cotabby.Core.Correction.Engine;

namespace Cotabby.Core.Tests.Correction;

/// <summary>
/// The single-word rules ported from retype v0.3.9. Expected fixes come from retype's own
/// <c>golden_cases.json</c> and <c>parity.rs</c> unless a comment says otherwise.
/// </summary>
public class SingleWordTypoStageTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    [Theory]
    // Wrong or stray neighbouring key.
    [InlineData("coffew", "coffee")]
    [InlineData("havw", "have")]
    [InlineData("followint", "following")]
    [InlineData("syudy", "study")]
    [InlineData("myt", "my")]
    [InlineData("prioroitized", "prioritized")]
    [InlineData("whajt", "what")]
    [InlineData("somethinge", "something")]
    // Transpositions and rollovers.
    [InlineData("nto", "not")]
    [InlineData("amde", "made")]
    [InlineData("godo", "good")]
    [InlineData("dialy", "daily")]
    [InlineData("stravation", "starvation")]
    [InlineData("bootstrapepd", "bootstrapped")]
    [InlineData("blocerk", "blocker")]
    [InlineData("ohsuld", "should")]
    // Missing letters and spelling patterns.
    [InlineData("unque", "unique")]
    [InlineData("beter", "better")]
    [InlineData("autnomously", "autonomously")]
    [InlineData("theroughput", "throughput")]
    [InlineData("updateing", "updating")]
    [InlineData("makeing", "making")]
    [InlineData("justificable", "justifiable")]
    public void FixesEnglishSingleWordTypos(string word, string expected) => AssertFix("us", word, expected);

    [Theory]
    [InlineData("תכעסבי", "תכעסי")]
    [InlineData("להםיץ", "להפיץ")]
    public void FixesHebrewSingleWordTypos(string word, string expected) => AssertFix("il", word, expected);

    [Fact]
    public void KeepsOuterPunctuationAndTitleCase()
    {
        AssertFix("us", "(amde),", "(made),");
        AssertFix("us", "Dialy", "Daily");
    }

    [Theory]
    // Real words and names retype guards explicitly.
    [InlineData("us", "bets")]
    [InlineData("us", "being")]
    [InlineData("us", "seeing")]
    [InlineData("us", "queueing")]
    [InlineData("us", "thou")]
    [InlineData("us", "zhou")]
    [InlineData("us", "veer")]
    [InlineData("us", "gelt")]
    [InlineData("us", "abetter")]
    [InlineData("us", "tailscale")]
    // Two readings are equally likely without the sentence.
    [InlineData("us", "fomr")]
    // Code names: retype v0.3.9 drops the first letter of these, Cotabby must not.
    [InlineData("us", "fclose")]
    [InlineData("us", "fgets")]
    [InlineData("us", "ftell")]
    // Hebrew typed on the English layout is a layout mistake, not a typo.
    [InlineData("us", "akuo")]
    [InlineData("us", "euk")]
    [InlineData("us", "pgnnhho")]
    // A Hebrew abbreviation typed without gershayim.
    [InlineData("il", "שתפ")]
    public void LeavesOtherWordsAlone(string layout, string word) =>
        Assert.IsType<WordDecision.Keep>(fixture.Engine.Decisions.DecideWord(layout, word));

    private void AssertFix(string layout, string word, string expected)
    {
        var fix = Assert.IsType<WordDecision.TypoFix>(fixture.Engine.Decisions.DecideWord(layout, word));
        Assert.Equal(word, fix.FromText);
        Assert.Equal(expected, fix.ToText);
        Assert.NotEmpty(fix.Keys);
    }
}
