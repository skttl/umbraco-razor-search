using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Umbraco.Community.RazorSearch.Services;

internal sealed class RazorSearchHtmlDocument
{
    private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "br", "dd", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr",
        "li", "main", "nav", "ol", "p", "pre", "section", "table", "tbody", "td", "th", "thead", "tr", "ul",
    };
    private RazorSearchHtmlDocument(IDocument document) => Root = document;
    public IDocument Root { get; }
    public static RazorSearchHtmlDocument Parse(string html) => new(new HtmlParser(new HtmlParserOptions { IsScripting = true }).ParseDocument(html));
    public string ExtractText(INode node)
    {
        StringBuilder text = new();
        bool pendingSpace = false;
        AppendText(node, text, ref pendingSpace);
        // AngleSharp has already decoded character references; do not decode a second time.
        return text.ToString();
    }
    public string ExtractText(IEnumerable<IElement> elements) => string.Join(Environment.NewLine, elements.Select(ExtractText).Where(x => x.Length > 0));
    private static void AppendText(INode node, StringBuilder text, ref bool pendingSpace)
    {
        if (node is IText value)
        {
            foreach (char character in value.Data)
            {
                if (char.IsWhiteSpace(character))
                {
                    pendingSpace = true;
                    continue;
                }
                if (pendingSpace && text.Length != 0) text.Append(' ');
                pendingSpace = false;
                text.Append(character);
            }
            return;
        }
        bool block = node is IElement element && BlockElements.Contains(element.LocalName);
        if (block) pendingSpace = true;
        foreach (INode child in node.ChildNodes) AppendText(child, text, ref pendingSpace);
        if (block) pendingSpace = true;
    }
}
