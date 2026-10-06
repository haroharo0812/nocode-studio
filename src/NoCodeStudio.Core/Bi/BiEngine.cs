using System.Data;
using System.Globalization;
using NoCodeStudio.Core.Data;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.Core.Bi;

/// <summary>集計結果。分類 × 系列 の値の表。系列が無いときは系列 1 つ(名前は集計名)。</summary>
public sealed class BiResult
{
    public List<string> Categories { get; } = [];
    public List<string> Series { get; } = [];
    public double?[,] Values { get; set; } = new double?[0, 0];
    public double? Total { get; set; }
    public string? Error { get; set; }
    public string MeasureLabel { get; set; } = "";

    public double? Get(int cat, int ser) => Values[cat, ser];
    public double CategoryTotal(int cat) => Enumerable.Range(0, Series.Count).Sum(s => Values[cat, s] ?? 0);
}

/// <summary>ダッシュボードの部品(ウィジェット)の定義から集計 SQL を作り、結果を整える。</summary>
public static class BiEngine
{
    public const string Other = "その他";
    public const string Empty = "(空)";
    public const int MaxSeries = 8;

    public static string MeasureLabel(AppDef app, WidgetDef w)
    {
        var t = app.Table(w.TableKey);
        var f = t == null || string.IsNullOrEmpty(w.Measure) ? null : FieldCatalog.Resolve(app, t, w.Measure);
        return w.Func == AggregateFunc.Count || f == null ? "件数" : $"{f.Display}の{JpEnumConverter.Text(w.Func)}";
    }

    public static BiResult Run(Db db, AppDef app, WidgetDef w, DateTime? today = null)
    {
        var res = new BiResult { MeasureLabel = MeasureLabel(app, w) };
        try
        {
            var t = app.Table(w.TableKey) ?? throw new InvalidOperationException("テーブルを選んでください");
            var src = new SqlSource(app, t) { Today = today ?? DateTime.Today };
            var agg = AggExpr(src, w);
            var where = src.Where(w.Filters);
            var useDim = w.Kind != WidgetKind.Kpi && !string.IsNullOrWhiteSpace(w.Dimension);
            if (!useDim)
            {
                var v = db.Table($"SELECT {agg} AS V FROM {src.From} WHERE {where}", src.Parameters).Rows[0]["V"];
                res.Total = v is DBNull ? null : Convert.ToDouble(v, CultureInfo.InvariantCulture);
                res.Categories.Add(res.MeasureLabel);
                res.Series.Add(res.MeasureLabel);
                res.Values = new double?[1, 1];
                res.Values[0, 0] = res.Total;
                return res;
            }
            var dim = CategoryExpr(src, w.Dimension, w.DateGroup);
            var useSeries = !string.IsNullOrWhiteSpace(w.Series) && w.Kind != WidgetKind.Pie;
            var ser = useSeries ? CategoryExpr(src, w.Series, w.DateGroup) : "N''";
            var dt = db.Table($"SELECT {dim} AS D, {ser} AS S, {agg} AS V FROM {src.From} WHERE {where} GROUP BY {dim}{(useSeries ? ", " + ser : "")}", src.Parameters);
            var rows = dt.Rows.Cast<DataRow>().Select(r => (D: r["D"] as string ?? Empty, S: r["S"] as string ?? Empty,
                V: r["V"] is DBNull ? (double?)null : Convert.ToDouble(r["V"], CultureInfo.InvariantCulture))).ToList();
            var dimField = src.Field(w.Dimension);
            Shape(res, rows, w, useSeries ? null : res.MeasureLabel, dimField?.IsNumeric == true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or Microsoft.Data.SqlClient.SqlException or ArgumentException)
        {
            res.Error = ex.Message;
        }
        return res;
    }

    private static string AggExpr(SqlSource src, WidgetDef w)
    {
        if (w.Func == AggregateFunc.Count) return "COUNT(*)";
        if (string.IsNullOrWhiteSpace(w.Measure)) throw new InvalidOperationException("集計する項目を選んでください(件数以外)");
        var f = src.Field(w.Measure) ?? throw new InvalidOperationException($"項目 '{w.Measure}' が見つかりません");
        if (!f.IsNumeric) throw new InvalidOperationException($"「{f.Display}」は数値ではないので{JpEnumConverter.Text(w.Func)}できません");
        var e = $"CAST({src.Expr(w.Measure)} AS DECIMAL(38,6))";
        return w.Func switch
        {
            AggregateFunc.Sum => $"SUM({e})",
            AggregateFunc.Avg => $"AVG({e})",
            AggregateFunc.Max => $"MAX({e})",
            _ => $"MIN({e})",
        };
    }

    /// <summary>分類・系列に使う式。日付はまとめ方に応じた文字列(並べ替えできる形)にする。</summary>
    public static string CategoryExpr(SqlSource src, string path, DateGrouping g)
    {
        var f = src.Field(path) ?? throw new InvalidOperationException($"項目 '{path}' が見つかりません");
        var e = src.Expr(path);
        if (f.IsDate)
            return g switch
            {
                DateGrouping.Year => $"CAST(YEAR({e}) AS NVARCHAR(4))",
                DateGrouping.Quarter => $"CAST(YEAR({e}) AS NVARCHAR(4)) + N'-Q' + CAST(DATEPART(QUARTER, {e}) AS NVARCHAR(1))",
                DateGrouping.Month => $"CONVERT(NVARCHAR(7), {e}, 126)",
                DateGrouping.Day => $"CONVERT(NVARCHAR(10), {e}, 23)",
                _ => f.Type == FieldType.Date ? $"CONVERT(NVARCHAR(10), {e}, 23)" : $"CONVERT(NVARCHAR(19), {e}, 120)",
            };
        if (f.Type == FieldType.YesNo) return $"CASE WHEN {e} = 1 THEN N'はい' WHEN {e} = 0 THEN N'いいえ' END";
        return $"CAST({e} AS NVARCHAR(4000))";
    }

    /// <summary>行(分類, 系列, 値)を表に組み、並べ替え・上位 N 件・系列の上限をかける。</summary>
    public static void Shape(BiResult res, List<(string D, string S, double? V)> rows, WidgetDef w, string? singleSeriesName, bool numericCategory)
    {
        var foldable = w.Func is AggregateFunc.Count or AggregateFunc.Sum or AggregateFunc.Max or AggregateFunc.Min;
        double? Fold(double? a, double? b) => a == null ? b : b == null ? a : w.Func switch
        {
            AggregateFunc.Max => Math.Max(a.Value, b.Value),
            AggregateFunc.Min => Math.Min(a.Value, b.Value),
            _ => a + b,
        };

        // 系列: 合計の大きい順に最大 8。超えた分は「その他」
        var seriesTotals = rows.GroupBy(r => r.S).Select(g => (S: g.Key, T: g.Sum(x => x.V ?? 0))).OrderByDescending(x => x.T).ThenBy(x => x.S, StringComparer.Ordinal).ToList();
        var series = seriesTotals.Select(x => x.S).ToList();
        if (series.Count > MaxSeries)
        {
            var keep = series.Take(MaxSeries - 1).ToHashSet();
            rows = rows.Select(r => keep.Contains(r.S) ? r : (r.D, Other, r.V)).ToList();
            if (!foldable) rows = rows.Where(r => r.S != Other).ToList();
            series = [.. series.Take(MaxSeries - 1), .. foldable ? new[] { Other } : []];
        }
        else series.Sort(StringComparer.Ordinal);
        if (singleSeriesName != null) { rows = rows.Select(r => (r.D, singleSeriesName, r.V)).ToList(); series = [singleSeriesName]; }

        // 分類: 並べ替えと上位 N 件
        var cats = rows.GroupBy(r => r.D).Select(g => (D: g.Key, T: g.Select(x => x.V).Aggregate((double?)null, Fold) ?? 0)).ToList();
        IEnumerable<(string D, double T)> ordered = w.Sort switch
        {
            WidgetSort.ValueDesc => cats.OrderByDescending(c => c.T).ThenBy(c => c.D, StringComparer.Ordinal),
            WidgetSort.ValueAsc => cats.OrderBy(c => c.T).ThenBy(c => c.D, StringComparer.Ordinal),
            _ => numericCategory
                ? cats.OrderBy(c => double.TryParse(c.D, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : double.MaxValue).ThenBy(c => c.D, StringComparer.Ordinal)
                : cats.OrderBy(c => c.D == Empty ? 1 : 0).ThenBy(c => c.D, StringComparer.Ordinal),
        };
        var catList = ordered.Select(c => c.D).ToList();
        if (w.TopN > 0 && catList.Count > w.TopN)
        {
            var top = cats.OrderByDescending(c => c.T).Take(w.TopN).Select(c => c.D).ToHashSet();
            catList = catList.Where(top.Contains).ToList();
            if (foldable)
            {
                rows = rows.Select(r => top.Contains(r.D) ? r : (Other, r.S, r.V)).ToList();
                catList.Add(Other);
            }
        }

        res.Categories.AddRange(catList);
        res.Series.AddRange(series);
        res.Values = new double?[catList.Count, series.Count];
        var ci = catList.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);
        var si = series.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i);
        foreach (var r in rows)
            if (ci.TryGetValue(r.D, out var c) && si.TryGetValue(r.S, out var s))
                res.Values[c, s] = Fold(res.Values[c, s], r.V);
        res.Total = rows.Count == 0 ? null : rows.Select(r => r.V).Aggregate((double?)null, Fold);
    }
}
