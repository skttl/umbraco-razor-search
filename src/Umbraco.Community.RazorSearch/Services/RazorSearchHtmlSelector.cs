using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using System.Runtime.CompilerServices;

namespace Umbraco.Community.RazorSearch.Services;

internal sealed class RazorSearchHtmlSelector(string value)
{
    // Options reuse the same immutable strings until reload. Let old settings be collected.
    private static readonly ConditionalWeakTable<string, RazorSearchHtmlSelector> Validated = new();

    public string Value { get; } = value;
    public static bool TryParse(string value, out RazorSearchHtmlSelector? selector)
    {
        selector = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            selector = Validated.GetValue(value, static css =>
            {
                new HtmlParser().ParseDocument(string.Empty).QuerySelectorAll(css);
                return new RazorSearchHtmlSelector(css);
            });
            return true;
        }
        catch (DomException) { return false; }
    }
}
