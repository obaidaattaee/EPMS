using System.Text;
using ClosedXML.Excel;

namespace Epms.Kernel.Imports;

/// <summary>Reads and writes XLSX/CSV as rows of strings.</summary>
internal static class Tabular
{
    public static List<string?[]> Read(byte[] content, string name)
    {
        var isCsv = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        return isCsv ? ReadCsv(Encoding.UTF8.GetString(content).TrimStart('﻿')) : ReadXlsx(content);
    }

    private static List<string?[]> ReadXlsx(byte[] content)
    {
        using var ms = new MemoryStream(content);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        var rows = new List<string?[]>();
        if (used is null) return rows;
        var lastCol = used.LastColumn().ColumnNumber();
        foreach (var row in ws.RowsUsed())
        {
            var cells = new string?[lastCol];
            for (var c = 1; c <= lastCol; c++)
            {
                var cell = row.Cell(c);
                cells[c - 1] = cell.IsEmpty() ? null : cell.DataType == XLDataType.DateTime
                    ? cell.GetDateTime().ToString("yyyy-MM-dd") : cell.GetFormattedString();
            }
            rows.Add(cells);
        }
        return rows;
    }

    internal static List<string?[]> ReadCsv(string text)
    {
        var rows = new List<string?[]>();
        var row = new List<string?>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else sb.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { row.Add(sb.ToString()); sb.Clear(); }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(sb.ToString()); sb.Clear();
                if (row.Any(c => !string.IsNullOrEmpty(c))) rows.Add([.. row]);
                row.Clear();
            }
            else sb.Append(ch);
        }
        row.Add(sb.ToString());
        if (row.Any(c => !string.IsNullOrEmpty(c))) rows.Add([.. row]);
        return rows;
    }

    public static byte[] WriteXlsx(string sheet, IEnumerable<IReadOnlyList<string?>> rows, int headerRows, bool rightToLeft = false)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(sheet);
        ws.RightToLeft = rightToLeft;
        var r = 1;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Count; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.SetValue(row[c] ?? "");
                cell.Style.NumberFormat.Format = "@"; // text: keep codes like 0012 intact
                if (r <= headerRows) cell.Style.Font.Bold = true;
            }
            r++;
        }
        ws.Columns().AdjustToContents(1, Math.Max(1, headerRows), 10, 60);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] WriteCsv(IEnumerable<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder("﻿");
        foreach (var row in rows)
            sb.AppendLine(string.Join(',', row.Select(v =>
            {
                v ??= "";
                return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? '"' + v.Replace("\"", "\"\"") + '"' : v;
            })));
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
