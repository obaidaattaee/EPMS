namespace Epms.Kernel.Imports;

/// <summary>
/// Spreadsheet formula injection (CSV injection): text that starts with = + - @ tab or CR is prefixed with an apostrophe so Excel and
/// LibreOffice show it as text. Use it for every user- or data-derived text cell in CSV and XLSX exports (numbers stay numbers).
/// </summary>
public static class CellSafety
{
    public static string Neutralize(string? v) =>
        string.IsNullOrEmpty(v) ? "" : v[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + v : v;

    /// <summary>A neutralised CSV cell, quoted when it holds a comma, quote or line break.</summary>
    public static string Csv(string? v)
    {
        var s = Neutralize(v);
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
    }
}
