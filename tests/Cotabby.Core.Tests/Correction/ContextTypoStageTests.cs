using Cotabby.Core.Correction.Engine;

namespace Cotabby.Core.Tests.Correction;

/// <summary>Sentence-context rules ported from retype v0.3.9. The last word is the one just committed.</summary>
public class ContextTypoStageTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    [Theory]
    // Curated phrases.
    [InlineData("us", "i thnk", "think")]
    [InlineData("us", "sounds godo", "good")]
    [InlineData("us", "each dogs'", "dog's")]
    [InlineData("il", "אני ראוה", "רואה")]
    // Unknown words settled by the sentence model.
    [InlineData("us", "that woudl", "would")]
    [InlineData("us", "how can we slve", "solve")]
    [InlineData("us", "too low and offten", "often")]
    [InlineData("us", "an intuition that yhou", "you")]
    [InlineData("us", "we sfinished", "finished")]
    [InlineData("il", "זה מבאמת", "באמת")]
    // Rare and real words that do not fit.
    [InlineData("us", "confirm you relased", "released")]
    [InlineData("us", "i anm", "am")]
    [InlineData("us", "and weer", "were")]
    [InlineData("us", "i'd like tot", "to")]
    // A curly apostrophe reads like the plain one.
    [InlineData("us", "i\u2019d like tot", "to")]
    // The word alone is enough, whatever the sentence model prefers.
    [InlineData("us", "running dialy", "daily")]
    [InlineData("us", "if theroughput", "throughput")]
    public void FixesTheCommittedWord(string layout, string text, string expected)
    {
        var fix = Assert.IsType<WordDecision.TypoFix>(Decide(layout, text));
        Assert.Equal(text.Split(' ')[^1], fix.FromText);
        Assert.Equal(expected, fix.ToText);
    }

    [Theory]
    [InlineData("us", "thnk you", "thank you")]
    [InlineData("us", "Thnk you", "Thank you")]
    [InlineData("us", "where ware you", "are you")]
    [InlineData("il", "הוא במאת לא", "באמת לא")]
    public void FixesTheWordBeforeTheCommittedOne(string layout, string text, string expected)
    {
        var fix = Assert.IsType<WordDecision.BackCorrect>(Decide(layout, text));
        Assert.Equal(expected, fix.ToText);
        Assert.EndsWith(fix.FromText, text);
    }

    [Theory]
    [InlineData("us", "make more bets")]
    [InlineData("us", "an intuition that thou")]
    [InlineData("us", "an intuition that zhou")]
    [InlineData("us", "and veer")]
    [InlineData("us", "the mire")]
    [InlineData("us", "the landing pge")]
    [InlineData("us", "looks like thae")]
    [InlineData("us", "to foo")]
    [InlineData("us", "the aft")]
    // Correct words that retype v0.3.9 rewrites.
    [InlineData("us", "the king and a rook")]
    [InlineData("us", "belt), forcing a surface trough")]
    [InlineData("us", "studies have indicated a benefit of tart")]
    [InlineData("us", "Mount Bellenden Ker in the north-east")]
    // Deliberate or not prose.
    [InlineData("us", "yeah nooooo")]
    [InlineData("us", "call fclose")]
    [InlineData("us", "foo = ware you")]
    // An amount, not a swapped word.
    [InlineData("il", "עלה במאת אחוז")]
    public void LeavesTheSentenceAlone(string layout, string text) =>
        Assert.IsType<WordDecision.Keep>(Decide(layout, text));

    [Fact]
    public void WithoutTheSentenceModelOnlyTheWordCounts()
    {
        var engine = new WordDecisionEngine(
            fixture.Engine.TryGetEngine, layout => fixture.Engine.TryGetEngine(layout)?.Lexicon);
        Assert.IsType<WordDecision.Keep>(engine.DecideInSentence("us", ["that"], "woudl"));
        Assert.IsType<WordDecision.TypoFix>(engine.DecideInSentence("us", ["the"], "wrold"));
    }

    private WordDecision Decide(string layout, string text)
    {
        string[] words = text.Split(' ');
        return fixture.Engine.Decisions.DecideInSentence(layout, words[..^1], words[^1]);
    }
}
