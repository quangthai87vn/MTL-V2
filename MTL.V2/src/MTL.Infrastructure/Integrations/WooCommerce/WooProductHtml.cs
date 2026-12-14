using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace MTL.Infrastructure.Integrations.WooCommerce;

internal static partial class WooProductHtml
{
    // Imported Flatsome image blocks include a stylesheet per image. Woo can
    // strip the <style> tags and leave their CSS as visible product text.
    [GeneratedRegex(@"^\s*#(image_[0-9]+)\s*\{\s*width\s*:\s*100%\s*;?\s*\}\s*$")]
    private static partial Regex ImageWidthRule();

    public static string Prepare(string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains("<style", StringComparison.OrdinalIgnoreCase))
            return html ?? "";

        // Do not reserialize the full editor HTML. A parser may repair old
        // fragments by adding extra paragraphs and links.
        var parser = new HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true });
        using var document = parser.ParseDocument(html);
        var edits = new List<(int Index, int Length, string Value)>();
        var styled = new HashSet<int>();
        foreach (var style in document.QuerySelectorAll("style"))
        {
            var match = ImageWidthRule().Match(style.TextContent);
            if (!match.Success || style.Attributes.Length != 0 || style.SourceReference is null) continue;
            var targets = document.QuerySelectorAll("div.img#" + match.Groups[1].Value);
            if (targets.Length != 1 || targets[0].HasAttribute("style") || targets[0].SourceReference is not { } target)
                continue;
            var start = style.SourceReference.Position.Index;
            var end = html.IndexOf("</style>", start, StringComparison.OrdinalIgnoreCase);
            var div = target.Position.Index;
            if (end < 0 || !html.AsSpan(start).StartsWith("<style>", StringComparison.OrdinalIgnoreCase) ||
                !html.AsSpan(div).StartsWith("<div", StringComparison.OrdinalIgnoreCase)) continue;
            if (styled.Add(div)) edits.Add((div + 4, 0, " style=\"width: 100%\""));
            edits.Add((start, end + "</style>".Length - start, ""));
        }
        if (edits.Count == 0) return html;
        var result = new StringBuilder(html);
        foreach (var edit in edits.OrderByDescending(e => e.Index))
            result.Remove(edit.Index, edit.Length).Insert(edit.Index, edit.Value);
        return result.ToString();
    }

    public static bool Equivalent(string? stored, string? expected)
    {
        if (stored == expected) return true;
        return Canonical(stored) == Canonical(expected);
    }

    private static string Canonical(string? html)
    {
        // Parse before decoding entities so literal text like &lt;br&gt; is not
        // confused with markup. No scripts, external resources or CSS are loaded.
        using var document = new HtmlParser().ParseDocument("");
        var root = document.Body!;
        root.InnerHtml = (html ?? "").Trim().Normalize();
        foreach (var element in root.QuerySelectorAll("[style]"))
        {
            var value = element.GetAttribute("style")!.Trim();
            if (value.EndsWith(';')) value = value[..^1].TrimEnd();
            element.SetAttribute("style", value);
        }
        foreach (var image in root.QuerySelectorAll("img[src]"))
        {
            image.RemoveAttribute("decoding");
            if (!IsWordPressSizeSet(image.GetAttribute("src")!, image.GetAttribute("srcset"))) continue;
            image.RemoveAttribute("srcset");
            image.RemoveAttribute("sizes");
        }
        // Attribute order has no effect on the rendered element.
        foreach (var element in root.QuerySelectorAll("*"))
        {
            if (element.Attributes.Length < 2 || element.Attributes.Any(a => a.NamespaceUri != null)) continue;
            var attributes = element.Attributes.OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
            foreach (var attr in attributes)
            {
                element.RemoveAttribute(attr.Name);
                element.SetAttribute(attr.Name, attr.Value);
            }
        }
        return root.InnerHtml;
    }

    [GeneratedRegex(@"-[0-9]+x[0-9]+(?=\.[a-zA-Z0-9]+$)")]
    private static partial Regex ThumbnailSuffix();

    private static bool IsWordPressSizeSet(string src, string? srcset)
    {
        if (string.IsNullOrWhiteSpace(srcset) || !src.Contains("/wp-content/uploads/", StringComparison.Ordinal))
            return false;
        var original = ThumbnailSuffix().Replace(src, "");
        foreach (var candidate in srcset.Split(','))
        {
            var url = candidate.Trim().Split(' ', 2)[0];
            if (ThumbnailSuffix().Replace(url, "") != original) return false;
        }
        return true;
    }
}
