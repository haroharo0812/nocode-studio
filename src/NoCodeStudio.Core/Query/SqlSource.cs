using System.Data;
using System.Globalization;
using System.Text;
using NoCodeStudio.Core.Data;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Schema;
using static NoCodeStudio.Core.Schema.SqlNames;

namespace NoCodeStudio.Core.Query;

/// <summary>
/// 項目パスから SELECT を組み立てる。参照(リレーション)は必要な分だけ LEFT JOIN し、
/// 値はすべてパラメータで渡す(利用者の入力を SQL 文に連結しない)。
/// </summary>
public sealed class SqlSource
{
    private readonly AppDef _app;
    private readonly TableDef _base;
    private readonly Dictionary<string, (string Alias, TableDef Table)> _joins = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _from = new();
    private int _aliasNo;

    public Dictionary<string, object?> Parameters { get; } = [];
    public DateTime Today { get; init; } = DateTime.Today;

    public SqlSource(AppDef app, TableDef baseTable)
    {
        _app = app;
        _base = baseTable;
        _from.Append(Table(app, baseTable.Name)).Append(" AS t0");
    }

    public string From => _from.ToString();

    /// <summary>パスの値を表す SQL 式。参照で終わるパスは参照先の表示項目になる。</summary>
    public string Expr(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("項目が指定されていません");
        var segs = path.Split('.');
        var alias = "t0";
        var t = _base;
        var prefix = "";
        for (var i = 0; i < segs.Length; i++)
        {
            var s = segs[i];
            var last = i == segs.Length - 1;
            if (last && FieldCatalog.SystemColumns.Contains(s, StringComparer.OrdinalIgnoreCase))
                return $"{alias}.{Q(FieldCatalog.SystemColumns.First(x => x.Equals(s, StringComparison.OrdinalIgnoreCase)))}";
            var c = t.Column(s) ?? throw new InvalidOperationException($"項目 '{path}' が見つかりません(テーブル「{t}」に '{s}' がありません)");
            if (c.Type != FieldType.Lookup)
            {
                if (!last) throw new InvalidOperationException($"項目 '{path}' の '{s}' は参照型ではありません");
                return $"{alias}.{Q(c.Name)}";
            }
            var rt = _app.Table(c.RefTableKey) ?? throw new InvalidOperationException($"'{s}' の参照先テーブルがありません");
            prefix = prefix.Length == 0 ? c.Name : prefix + "." + c.Name;
            if (!_joins.TryGetValue(prefix, out var j))
            {
                j = ($"j{++_aliasNo}", rt);
                _joins[prefix] = j;
                _from.Append($"\n  LEFT JOIN {Table(_app, rt.Name)} AS {j.Alias} ON {j.Alias}.[Id] = {alias}.{Q(c.Name)}");
            }
            alias = j.Alias;
            t = rt;
            if (last)
            {
                var dc = rt.ResolveDisplayColumn();
                return dc == null ? $"{alias}.[Id]" : $"{alias}.{Q(dc.Name)}";
            }
        }
        throw new InvalidOperationException($"項目 '{path}' を解釈できません");
    }

    public FieldInfo? Field(string path) => FieldCatalog.Resolve(_app, _base, path);

    private string Param(object? v)
    {
        var n = "@p" + Parameters.Count;
        Parameters[n] = v;
        return n;
    }

    /// <summary>抽出条件を WHERE 句(先頭の WHERE は含まない)にする。条件が無ければ "1=1"。</summary>
    public string Where(IEnumerable<FilterCond> filters)
    {
        var parts = new List<string>();
        foreach (var f in filters.Where(f => !string.IsNullOrWhiteSpace(f.Field)))
        {
            var fi = Field(f.Field) ?? throw new InvalidOperationException($"抽出条件の項目 '{f.Field}' が見つかりません");
            var e = Expr(f.Field);
            var isText = !fi.IsNumeric && !fi.IsDate && fi.Type != FieldType.YesNo;
            switch (f.Op)
            {
                case FilterOp.IsEmpty:
                    parts.Add(isText ? $"({e} IS NULL OR {e} = N'')" : $"{e} IS NULL");
                    continue;
                case FilterOp.IsNotEmpty:
                    parts.Add(isText ? $"({e} IS NOT NULL AND {e} <> N'')" : $"{e} IS NOT NULL");
                    continue;
                case FilterOp.Contains:
                    parts.Add($"CAST({e} AS NVARCHAR(4000)) LIKE {Param("%" + EscapeLike(f.Value) + "%")} ESCAPE '\\'");
                    continue;
            }
            if (fi.IsDate && RelativeRange(f.Value) is { } range)
            {
                // 「今月」等は範囲として扱う
                var (from, to) = range;
                parts.Add(f.Op switch
                {
                    FilterOp.Eq => $"({e} >= {Param(from)} AND {e} < {Param(to)})",
                    FilterOp.Ne => $"({e} < {Param(from)} OR {e} >= {Param(to)})",
                    FilterOp.Gt => $"{e} >= {Param(to)}",
                    FilterOp.Ge => $"{e} >= {Param(from)}",
                    FilterOp.Lt => $"{e} < {Param(from)}",
                    _ => $"{e} < {Param(to)}",
                });
                continue;
            }
            var v = Convert(fi.Type, f.Value);
            var op = f.Op switch
            {
                FilterOp.Eq => "=", FilterOp.Ne => "<>", FilterOp.Gt => ">", FilterOp.Ge => ">=", FilterOp.Lt => "<", _ => "<=",
            };
            parts.Add($"{e} {op} {Param(v)}");
        }
        return parts.Count == 0 ? "1=1" : string.Join(" AND ", parts);
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static readonly System.Text.RegularExpressions.Regex DayOffset =
        new(@"^(?:今日\s*([+＋\-－−])\s*(\d+)|(\d+)\s*日(後|前))$");

    /// <summary>「今日」「今月」「今日+3」「3日後」「7日前」などを日付の範囲にする。</summary>
    public (DateTime From, DateTime To)? RelativeRange(string v)
    {
        var t = Today.Date;
        var m = DayOffset.Match(v.Trim());
        if (m.Success)
        {
            var n = int.Parse(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value, CultureInfo.InvariantCulture);
            var minus = m.Groups[1].Success ? m.Groups[1].Value is "-" or "－" or "−" : m.Groups[4].Value == "前";
            var d = t.AddDays(minus ? -n : n);
            return (d, d.AddDays(1));
        }
        return v.Trim() switch
        {
            "今日" => (t, t.AddDays(1)),
            "昨日" => (t.AddDays(-1), t),
            "今月" => (new DateTime(t.Year, t.Month, 1), new DateTime(t.Year, t.Month, 1).AddMonths(1)),
            "先月" => (new DateTime(t.Year, t.Month, 1).AddMonths(-1), new DateTime(t.Year, t.Month, 1)),
            "今年" => (new DateTime(t.Year, 1, 1), new DateTime(t.Year + 1, 1, 1)),
            "昨年" or "去年" => (new DateTime(t.Year - 1, 1, 1), new DateTime(t.Year, 1, 1)),
            _ => null,
        };
    }

    /// <summary>抽出条件の文字を項目の型に合わせた値にする。</summary>
    public static object? Convert(FieldType type, string value)
    {
        var s = value.Trim();
        switch (type)
        {
            case FieldType.Integer:
            case FieldType.Decimal:
            case FieldType.Money:
            case FieldType.Formula:
                if (decimal.TryParse(s.Replace(",", "").Replace("¥", "").Replace("￥", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
                throw new FormatException($"'{value}' は数値ではありません");
            case FieldType.Date:
            case FieldType.DateTime:
                if (DateTime.TryParse(s, CultureInfo.GetCultureInfo("ja-JP"), DateTimeStyles.None, out var dt)) return dt;
                throw new FormatException($"'{value}' は日付ではありません");
            case FieldType.YesNo:
                return s is "はい" or "1" or "true" or "True" or "TRUE" or "✓" or "オン";
            default:
                return s;
        }
    }

    /// <summary>指定した項目だけを取り出す。結果の列名はパス。</summary>
    public static DataTable Select(Db db, AppDef app, TableDef table, IEnumerable<string> paths, IEnumerable<FilterCond>? filters,
        IEnumerable<(string Path, bool Desc)>? orderBy, int top = 0, DateTime? today = null)
    {
        var src = new SqlSource(app, table) { Today = today ?? DateTime.Today };
        var cols = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cols.Count == 0) cols.Add(FieldCatalog.IdField);
        var select = string.Join(",\n  ", cols.Select(p => $"{src.Expr(p)} AS {Q(p)}"));
        var where = src.Where(filters ?? []);
        var order = orderBy?.Where(o => !string.IsNullOrWhiteSpace(o.Path)).Select(o => src.Expr(o.Path) + (o.Desc ? " DESC" : "")).ToList() ?? [];
        order.Add("t0.[Id]");
        var sql = $"SELECT {(top > 0 ? $"TOP ({top}) " : "")}\n  {select}\nFROM {src.From}\nWHERE {where}\nORDER BY {string.Join(", ", order)}";
        return db.Table(sql, src.Parameters);
    }
}
