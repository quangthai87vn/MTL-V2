namespace MTL.PrintAgent;

internal static class Barcode
{
    // Code 128 B: bar and space widths in modules, indexed by symbol value.
    private static readonly string[] Symbols = (
        "212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 " +
        "221312 231212 112232 122132 122231 113222 123122 123221 223211 221132 " +
        "221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 " +
        "212123 212321 232121 111323 131123 131321 112313 132113 132311 211313 " +
        "231113 231311 112133 112331 132131 113123 113321 133121 313121 211331 " +
        "231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 " +
        "314111 221411 431111 111224 111422 121124 121421 141122 141221 112214 " +
        "112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 " +
        "111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 " +
        "214121 412121 111143 111341 131141 114113 114311 411113 411311 113141 " +
        "114131 311141 411131 211412 211214 211232 2331112").Split(' ');

    // A4 uses three dots per module at 300 dpi. Reserve 10 white modules on either side.
    internal static string? InvoicePattern(string value)
    {
        if (value.Length is < 1 or > 16 || value.Any(c => c is < ' ' or > '~')) return null;
        return Pattern(value);
    }

    internal static void Draw(string sku, int width, Action<int, int> drawBar)
    {
        if (sku.Length is < 1 or > 12 || sku.Any(c => c is < ' ' or > '~')) throw new InvalidDataException("SKU không vừa tem.");
        var pattern = Pattern(sku);
        int modules = pattern.Sum(c => c - '0');
        int unit = Math.Min(3, width / (modules + 20));
        if (unit < 2) throw new InvalidDataException("Vùng in không đủ rộng cho mã vạch.");
        int x = (width - modules * unit) / 2;
        bool black = true;
        foreach (char c in pattern)
        {
            int pixels = (c - '0') * unit;
            if (black) drawBar(x, pixels);
            x += pixels;
            black = !black;
        }
    }

    private static string Pattern(string value)
    {
        var codes = value.Select(c => c - 32).ToList();
        int checksum = 104 + codes.Select((n, i) => (i + 1) * n).Sum();
        codes.Insert(0, 104);
        codes.Add(checksum % 103);
        codes.Add(106);
        return string.Concat(codes.Select(n => Symbols[n]));
    }
}
