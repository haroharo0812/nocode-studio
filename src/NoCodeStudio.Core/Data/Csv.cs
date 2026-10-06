using System.Data;
using System.Globalization;
using System.Text;

namespace NoCodeStudio.Core.Data;

/// <summary>RFC 4180 形式の CSV(ダブルクォート・改行入りセル対応)。</summary>
public static class Csv
{
    public static List<List<string>> Read(TextReader reader)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuote = false;
        int ch;
        var any = false;
        while ((ch = reader.Read()) >= 0)
        {
            any = true;
            var c = (char)ch;
            if (inQuote)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { cell.Append('"'); reader.Read(); }
                    else inQuote = false;
                }
                else cell.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': inQuote = true; break;
                case ',': row.Add(cell.ToString()); cell.Clear(); break;
                case '\r': break;
                case '\n':
                    row.Add(cell.ToString()); cell.Clear();
                    rows.Add(row); row = [];
                    break;
                default: cell.Append(c); break;
            }
        }
        if (any && (cell.Length > 0 || row.Count > 0)) { row.Add(cell.ToString()); rows.Add(row); }
        // BOM を除く
        if (rows.Count > 0 && rows[0].Count > 0) rows[0][0] = rows[0][0].TrimStart('﻿');
        return rows;
    }

    public static string Escape(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>DataTable を CSV にする。headers を渡すと見出しを置き換える(列名 → 見出し)。</summary>
    public static string Write(DataTable dt, IReadOnlyDictionary<string, string>? headers = null, IEnumerable<string>? columns = null)
    {
        var cols = (columns ?? dt.Columns.Cast<DataColumn>().Select(c => c.ColumnName)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", cols.Select(c => Escape(headers != null && headers.TryGetValue(c, out var h) ? h : c))));
        foreach (DataRow r in dt.Rows)
            sb.AppendLine(string.Join(",", cols.Select(c => Escape(Format(r[c])))));
        return sb.ToString();
    }

    private static string Format(object v) => v switch
    {
        DBNull => "",
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy/MM/dd") : d.ToString("yyyy/MM/dd HH:mm:ss"),
        bool b => b ? "はい" : "いいえ",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}
