using SkiaSharp;

namespace MTL.Api.Printing;

internal abstract class A4Canvas : IDisposable
{
    protected const float Dots = 300 / 25.4f;
    protected const uint Ink = 0xff161f2d, Soft = 0xff49576a, Red = 0xffbb1629, Grey = 0xffb9c5d5;
    internal static SKTypeface Face(string name, SKFontStyle style)
    {
        if (OperatingSystem.IsWindows()) return SKTypeface.FromFamilyName("Arial", style);
        // SkiaSharp.NoDependencies does not use fontconfig.
        foreach (var folder in new[] { "liberation2", "liberation" })
        {
            var path = $"/usr/share/fonts/truetype/{folder}/LiberationSans-{name}.ttf";
            if (File.Exists(path) && SKTypeface.FromFile(path) is { } face) return face;
        }
        throw new InvalidDataException("Thiếu phông Liberation Sans trên máy chủ.");
    }
    protected readonly SKTypeface regular = Face("Regular", SKFontStyle.Normal);
    protected readonly SKTypeface bold = Face("Bold", SKFontStyle.Bold);
    protected readonly SKTypeface italic = Face("Italic", SKFontStyle.Italic);
    protected readonly Dictionary<(float, int), SKFont> fonts = [];
    protected readonly SKPaint paint = new() { IsAntialias = true };
    protected SKCanvas? canvas;
    protected SKBitmap? logo;

    protected SKFont Font(float size, int style)
    {
        if (!fonts.TryGetValue((size, style), out var font))
            fonts[(size, style)] = font = new SKFont(style switch { 1 => bold, 2 => italic, _ => regular }, size * 300 / 72);
        return font;
    }

    protected void Rule(float y, uint color = Grey, float thickness = .23f, float x = 14, float width = 182)
    {
        paint.Color = new SKColor(color);
        canvas?.DrawRect(x * Dots, y * Dots, width * Dots, thickness * Dots, paint);
    }

    protected void Accent(float y)
    {
        Rule(y, Ink, .3f);
        Rule(y - .25f, Red, .8f, 14, 27);
    }

    protected float Text(string? value, float x, float y, float width, float pt, int style = 0, uint color = Ink,
        SKTextAlign align = SKTextAlign.Left, float leading = 0)
    {
        if (string.IsNullOrWhiteSpace(value)) return y;
        var font = Font(pt, style);
        var step = leading > 0 ? leading : pt * .47f;
        paint.Color = new SKColor(color);
        var anchor = x + (align == SKTextAlign.Center ? width / 2 : align == SKTextAlign.Right ? width : 0);
        foreach (var part in Wrap(value, font, width))
        {
            canvas?.DrawText(part, anchor * Dots, y * Dots, align, font, paint);
            y += step;
        }
        return y;
    }

    protected static IEnumerable<string> Wrap(string value, SKFont font, float width)
    {
        foreach (var paragraph in value.ReplaceLineEndings("\n").Split('\n'))
        {
            var text = paragraph.Trim();
            if (text.Length == 0) { yield return ""; continue; }
            while (text.Length > 0)
            {
                int n = Math.Min(text.Length, (int)font.BreakText(text, width * Dots));
                if (n < 1) throw new InvalidDataException("Vùng chữ quá hẹp.");
                if (n < text.Length && !char.IsWhiteSpace(text[n]))
                {
                    var space = text.LastIndexOf(' ', n - 1);
                    if (space > 0) n = space;
                    if (char.IsHighSurrogate(text[n - 1])) n--;
                }
                if (n == 0) throw new InvalidDataException("Ký tự quá rộng.");
                yield return text[..n].TrimEnd();
                text = text[n..].TrimStart();
            }
        }
    }

    protected void DrawCode(string? bars)
    {
        if (canvas == null || bars is not { Length: > 0 and < 130 } pattern ||
            pattern.Any(c => c is < '1' or > '4')) return;
        int length = pattern.Sum(c => c - '0') * 3;
        if (length + 60 > 60 * Dots) return;
        float x = MathF.Round(169 * Dots - length / 2f);
        paint.Color = SKColors.Black;
        for (int i = 0; i < pattern.Length; i++)
        {
            int width = (pattern[i] - '0') * 3;
            if (i % 2 == 0) canvas.DrawRect(x, MathF.Round(15.5f * Dots), width, 132, paint);
            x += width;
        }
    }

    public void Dispose()
    {
        foreach (var font in fonts.Values) font.Dispose();
        regular.Dispose();
        bold.Dispose();
        italic.Dispose();
        paint.Dispose();
        logo?.Dispose();
    }
}
