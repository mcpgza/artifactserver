using AngleSharp.Html.Dom;
using ArtifactServer.Application.Chats;
using Ganss.Xss;
using Markdig;

namespace ArtifactServer.Infrastructure.Chats;

/// <summary>
/// Markdown to HTML for agent chat messages. Raw HTML in the Markdown is shown as text (DisableHtml), and the output
/// goes through an allow-list sanitizer: no scripts, styles other than table alignment, images or non-http(s)/mailto
/// links. Links open in a new tab without a referrer, so the secret chat URL does not leak to the linked site.
/// </summary>
internal sealed class ChatMarkdownRenderer : IChatMarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .UseTaskLists()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    private static readonly string[] Tags =
    [
        "p", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6", "strong", "em", "del", "s", "sub", "sup", "mark", "ins",
        "code", "pre", "blockquote", "ul", "ol", "li", "a", "table", "thead", "tbody", "tr", "th", "td", "input",
    ];

    public string ToHtml(string markdown) => Sanitize(Markdown.ToHtml(markdown, Pipeline));

    internal static string Sanitize(string html)
    {
        // A new instance per call: cheap, and no assumption about the sanitizer's thread safety is needed.
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(Tags, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(["href", "class", "style", "type", "checked", "disabled", "start"], StringComparer.OrdinalIgnoreCase),
            AllowedCssProperties = new HashSet<string>(["text-align"], StringComparer.OrdinalIgnoreCase),
            AllowedSchemes = new HashSet<string>(["http", "https", "mailto"], StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href"], StringComparer.OrdinalIgnoreCase),
        });
        sanitizer.PostProcessNode += (_, e) =>
        {
            switch (e.Node)
            {
                case IHtmlAnchorElement a:
                    a.SetAttribute("target", "_blank");
                    a.SetAttribute("rel", "noopener noreferrer nofollow");
                    break;
                // Task list items only: a read-only checkbox.
                case IHtmlInputElement input when input.Type != "checkbox":
                    input.Remove();
                    break;
                case IHtmlInputElement input:
                    input.SetAttribute("disabled", "disabled");
                    break;
            }
        };
        return sanitizer.Sanitize(html);
    }
}
