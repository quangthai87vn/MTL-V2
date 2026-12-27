using System.IO.Compression;
using System.Xml.Linq;
using System.Globalization;

namespace MTL.Api.Exports;

// One disk-backed sheet per stream. Only one row is represented in memory at a time.
internal sealed class Workbook(string root) : IDisposable
{
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private readonly Dictionary<string, Sheet> sheets = [];
    public Sheet Tab(string name, string headers)
    {
        if (!sheets.TryGetValue(name, out var sheet))
            sheets.Add(name, sheet = new Sheet(root, headers.Split('|')));
        return sheet;
    }

    internal sealed class Sheet : IDisposable
    {
        private readonly StreamWriter writer;
        private readonly int width;
        private int count;
        public Sheet(string root, string[] headers)
        {
            width = headers.Length;
            writer = new StreamWriter(new FileStream(Path.Combine(root, Path.GetRandomFileName()), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose));
            writer.Write($"""<worksheet xmlns="{Ns}"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols>""");
            for (int i = 1; i <= width; i++)
            {
                var size = headers[i - 1] switch
                {
                    "Tên" or "Hàng hóa" or "ID" or "Máy" or "Dịch vụ" or "Yêu cầu" or "Danh mục" or "Nguồn tiền" => 42,
                    "SL" or "ĐVT" => 10,
                    _ => Math.Max(21, headers[i - 1].Length + 4)
                };
                writer.Write($"<col min=\"{i}\" max=\"{i}\" width=\"{size}\" customWidth=\"1\"/>");
            }
            writer.Write("</cols><sheetData>");
            Row(headers);
        }
        public void Row(params object?[] values)
        {
            if (++count > 1048576 || width > 26 || values.Length != width) throw new InvalidDataException("EXCEL_SIZE");
            writer.Write($"<row r=\"{count}\">");
            foreach (var value in values)
            {
                if (value == null) writer.Write("<c/>");
                else if (value is DateOnly day)
                    writer.Write(FormattableString.Invariant($"<c s=\"4\"><v>{day.ToDateTime(TimeOnly.MinValue).ToOADate()}</v></c>"));
                else if (value is DateTimeOffset date)
                    writer.Write(FormattableString.Invariant($"<c s=\"2\"><v>{date.ToOffset(TimeSpan.FromHours(7)).DateTime.ToOADate()}</v></c>"));
                else if (value is decimal or long or int)
                {
                    int style = value is decimal n && n != decimal.Truncate(n) ? 0 : 3;
                    writer.Write($"<c s=\"{style}\"><v>{Convert.ToString(value, CultureInfo.InvariantCulture)}</v></c>");
                }
                else
                {
                    var text = value.ToString()!;
                    if (text.Length > 32767) throw new InvalidDataException("EXCEL_CELL");
                    var literal = new XElement("t", new XAttribute(XNamespace.Xml + "space", "preserve"), text);
                    writer.Write($"<c s=\"{(count == 1 ? 1 : 0)}\" t=\"inlineStr\"><is>{literal}</is></c>");
                }
            }
            writer.Write("</row>");
        }
        public void Finish(Stream output)
        {
            writer.Write($"</sheetData><autoFilter ref=\"A1:{(char)(64 + width)}{count}\"/></worksheet>");
            writer.Flush();
            writer.BaseStream.Position = 0;
            writer.BaseStream.CopyTo(output);
        }
        public void Dispose() => writer.Dispose();
    }
    public void Save(string file)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        void Put(string path, string xml)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write(xml);
        }
        var types = """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""";
        var book = $"<workbook xmlns=\"{Ns}\" xmlns:r=\"{R}\"><sheets>";
        var links = $"<Relationships xmlns=\"{P}\"><Relationship Id=\"style\" Type=\"{R}/styles\" Target=\"styles.xml\"/>";
        int id = 0;
        foreach (var (name, sheet) in sheets)
        {
            var target = $"worksheets/sheet{++id}.xml";
            types += $"<Override PartName=\"/xl/{target}\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>";
            book += $"<sheet name=\"{name}\" sheetId=\"{id}\" r:id=\"r{id}\"/>";
            links += $"<Relationship Id=\"r{id}\" Type=\"{R}/worksheet\" Target=\"{target}\"/>";
            using var entry = zip.CreateEntry("xl/" + target).Open();
            sheet.Finish(entry);
        }
        Put("[Content_Types].xml", types + "</Types>");
        Put("_rels/.rels", $"<Relationships xmlns=\"{P}\"><Relationship Id=\"r1\" Type=\"{R}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Put("xl/workbook.xml", book + "</sheets></workbook>");
        Put("xl/_rels/workbook.xml.rels", links + "</Relationships>");
        Put("xl/styles.xml", $"""
            <styleSheet xmlns="{Ns}">
            <numFmts count="2"><numFmt numFmtId="165" formatCode="dd/mm/yyyy"/><numFmt numFmtId="164" formatCode="dd/mm/yyyy hh:mm"/></numFmts>
            <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Calibri"/></font></fonts>
            <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF17304C"/><bgColor indexed="64"/></patternFill></fill></fills>
            <borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="5"><xf xfId="0"/><xf xfId="0" fontId="1" fillId="2" applyFont="1" applyFill="1"/><xf xfId="0" numFmtId="164" applyNumberFormat="1"/><xf xfId="0" numFmtId="3" applyNumberFormat="1"/><xf xfId="0" numFmtId="165" applyNumberFormat="1"/></cellXfs>
            <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
            """);
    }
    public void Dispose() { foreach (var sheet in sheets.Values) sheet.Dispose(); }
}
