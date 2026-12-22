using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace MTL.Infrastructure.Integrations.WooCommerce;

public sealed record WooDescriptionCheck(bool Matches, string? Reason = null, string? Local = null, string? Remote = null,
    int? FirstDifference = null, WooPreparationChange? Preparation = null);
public sealed record WooPreparationChange(int FirstDifference, string Original, string Prepared);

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

    // Pasted browser HTML contains integer RGB text colors. Woo may keep
    // them, serialize them as hex, or strip all of them on this store.
    [GeneratedRegex(@"^color\s*:\s*rgb\(\s*([0-9]{1,3})\s*,\s*([0-9]{1,3})\s*,\s*([0-9]{1,3})\s*\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RgbColor();

    private static string? NormalizeStyle(string value, bool image, bool filtered)
    {
        value = value.Trim();
        if (value.EndsWith(';')) value = value[..^1].TrimEnd();
        var fields = value.Split(';', StringSplitOptions.TrimEntries);
        var normalized = new List<string>();
        foreach (var field in fields)
        {
            if (SimpleDeclaration().IsMatch(field))
            {
                normalized.Add(string.Join(":", field.Split(':', StringSplitOptions.TrimEntries)));
                continue;
            }
            var rgb = RgbColor().Match(field);
            if (!rgb.Success || !byte.TryParse(rgb.Groups[1].Value, out var r) ||
                !byte.TryParse(rgb.Groups[2].Value, out var g) || !byte.TryParse(rgb.Groups[3].Value, out var b))
                return value;
            if (!filtered) normalized.Add($"color:#{r:x2}{g:x2}{b:x2}");
        }
        // The editor expands border:none to four declarations. Only discard
        // the default image reset on this specific borderless image pattern.
        if (image && normalized.Count(f => f.StartsWith("border", StringComparison.OrdinalIgnoreCase)) == 4 &&
            normalized.Contains("border-style:none") && normalized.Contains("border-width:medium") &&
            normalized.Contains("border-color:currentcolor"))
            normalized.Remove("border-image:none");
        return normalized.Count == 0 ? null : string.Join(";", normalized);
    }

    // One-way check only. Never strip anything on the remote side or match
    // changed colors, partial losses, missing text, links or image changes.
    private static bool FilteredMatch(string expected, string actual) =>
        expected.Contains("rgb(", StringComparison.OrdinalIgnoreCase) &&
        Canonical(expected, filtered: true) == actual;

    public static bool MatchesWrite(string? stored, string expected) =>
        Equivalent(stored, expected) || (expected.Contains("rgb(", StringComparison.OrdinalIgnoreCase) &&
            FilteredMatch(expected, Canonical(stored)));

    public static bool Equivalent(string? stored, string? expected)
    {
        if (stored == expected) return true;
        return Canonical(stored) == Canonical(expected);
    }

    public static bool MatchesSaved(string? stored, string? local) =>
        Equivalent(stored, local) || MatchesWrite(stored, Prepare(local));

    public static WooDescriptionCheck CompareForReview(string? local, string remote)
    {
        var original = Canonical(local);
        var actual = Canonical(remote);
        if (original == actual) return new(true);
        var prepared = Prepare(local);
        if (FilteredMatch(prepared, actual))
            return new(true, "WordPress đã bỏ màu chữ RGB. Nội dung, ảnh và liên kết khớp với MTL.");
        if (prepared == local) return Compare(original, actual);

        var expected = Canonical(prepared);
        var change = Compare(original, expected);
        var result = Compare(expected, actual);
        return change.Matches ? result : result with
        {
            Preparation = new(change.FirstDifference!.Value, change.Local!, change.Remote!)
        };
    }

    // Positions are 1-based Unicode code points in normalized HTML. Return excerpts only.
    private static WooDescriptionCheck Compare(string expected, string actual)
    {
        if (actual == expected) return new(true);
        var i = 0;
        while (i < Math.Min(actual.Length, expected.Length) && actual[i] == expected[i]) i++;
        if (i > 0 && char.IsHighSurrogate(expected[i - 1])) i--;
        var position = 1;
        foreach (var _ in expected.AsSpan(0, i).EnumerateRunes()) position++;
        string? TagAt(string value)
        {
            if (i >= value.Length) return null;
            var start = value.LastIndexOf('<', i);
            if (start < 0 || (i > 0 && value.LastIndexOf('>', i - 1) > start)) return null;
            var tag = value.AsSpan(start);
            if (tag.StartsWith("<img ")) return "img";
            if (tag.StartsWith("<a ")) return "a";
            return "html";
        }
        var left = TagAt(expected);
        var right = TagAt(actual);
        var reason = left == "img" || right == "img" ? "Khác thẻ ảnh hoặc thuộc tính ảnh" :
            left == "a" || right == "a" ? "Khác thẻ liên kết hoặc thuộc tính" :
            left != null || right != null ? "Khác thẻ HTML hoặc thuộc tính" :
            "Khác nội dung chữ hoặc khoảng trắng";
        string Window(string value)
        {
            var from = Math.Max(0, i - 36);
            var to = Math.Min(value.Length, i + 60);
            if (from > 0 && char.IsLowSurrogate(value[from])) from--;
            if (to < value.Length && char.IsLowSurrogate(value[to])) to++;
            return (from > 0 ? "…" : "") + value[from..to] + (to < value.Length ? "…" : "");
        }
        return new(false, reason, Window(expected), Window(actual), position);
    }

    private static bool PlainBlock(INode? node) => node is IElement element &&
        element.Attributes.Length == 0 && element.LocalName is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";

    // Only trim declaration separators in simple inline styles. Preserve order,
    // quoted strings, CSS functions, custom properties and whitespace inside values.
    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9-]*\s*:\s*[a-zA-Z0-9#.%!, +\-]+$")]
    private static partial Regex SimpleDeclaration();

    private static string Canonical(string? html, bool filtered = false)
    {
        // Parse before decoding entities so literal text like &lt;br&gt; is not
        // confused with markup. No scripts, external resources or CSS are loaded.
        using var document = new HtmlParser().ParseDocument("");
        var root = document.Body!;
        root.InnerHtml = (html ?? "").Trim().Normalize();
        // Restrict layout-only indentation to the gap between plain top-level paragraphs
        // and headings. Preserve spaces between inline elements and inside pre/code.
        foreach (var node in root.ChildNodes.OfType<IText>().ToArray())
            if (node.Data.Contains('\n') && node.Data.All(c => c is ' ' or '\t' or '\n') &&
                PlainBlock(node.PreviousSibling) && PlainBlock(node.NextSibling))
                root.RemoveChild(node);

        foreach (var element in root.QuerySelectorAll("[style]"))
        {
            var value = NormalizeStyle(element.GetAttribute("style")!, element.LocalName == "img", filtered);
            if (value == null) element.RemoveAttribute("style");
            else element.SetAttribute("style", value);
        }
        foreach (var image in root.QuerySelectorAll("img[src]"))
        {
            image.RemoveAttribute("decoding");
            // WordPress image loading hints do not change the resource or the caption.
            if (image.GetAttribute("loading") is "lazy" or "eager") image.RemoveAttribute("loading");
            if (image.GetAttribute("fetchpriority") is "high" or "low" or "auto") image.RemoveAttribute("fetchpriority");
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
        // Numeric character references are decoded by the parser, after input normalization.
        return root.InnerHtml.Normalize();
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
