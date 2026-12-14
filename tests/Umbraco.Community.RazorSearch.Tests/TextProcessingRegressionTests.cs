using Umbraco.Community.RazorSearch.Configuration;
using Umbraco.Community.RazorSearch.Searching;
using Umbraco.Community.RazorSearch.Services;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class TextProcessingRegressionTests
{
    [Theory]
    [InlineData("First", "later")]
    [InlineData("later", "First")]
    public void FirstMatchAtStartWinsRegardlessOfTermOrder(string a, string b)
    {
        string text = "First " + new string('x', 400) + " later";
        string snippet = RazorSearchSummaryBuilder.Build(text, [a, b], "<mark>{0}</mark>");
        Assert.StartsWith("<mark>First</mark> ", snippet);
        Assert.EndsWith("...", snippet);
    }

    [Fact]
    public void EarlierLongTermMayExtendPastAnAlreadyFoundShortTerm()
    {
        string text = new string('x', 90) + "abcdefghij";
        string snippet = RazorSearchSummaryBuilder.Build(text, ["ij", "abcdefghij"], "<mark>{0}</mark>");
        Assert.Equal("..." + new string('x', 70) + "<mark>abcdefghij</mark>", snippet);
    }

    [Fact]
    public void WhitespaceAndEscapingSurviveHighlighting()
    {
        string snippet = RazorSearchSummaryBuilder.Build("  <a>\n\t A & B  ", ["a & b"], "<em>{0}</em>");
        Assert.Equal("&lt;a&gt; <em>A &amp; B</em>", snippet);
    }

    [Fact]
    public void RemovalOrderAndChangesToSourcesAreObserved()
    {
        const string html = "<main><i>remove</i><b>next</b><em>keep</em></main>";
        var options = new RazorSearchSnapshotExtractionOptions
        {
            RemoveSelectors = ["i", "b:first-child"],
            BodySources = [new() { Selector = "main" }],
        };
        string Extract() => RazorSearchSnapshotTextSanitizer.ExtractSnapshotContent(
            html, "/", null, extractionOptions: options).BodyText;

        Assert.Equal("keep", Extract());
        options.RemoveSelectors[1] = "em";
        Assert.Equal("next", Extract());
        options.BodySources[0].Selector = "em";
        Assert.Empty(Extract());
    }
}
