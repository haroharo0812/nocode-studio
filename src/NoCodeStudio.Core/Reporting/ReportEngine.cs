using System.Data;
using System.Globalization;
using NoCodeStudio.Core.Data;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.Core.Reporting;

public enum DrawKind { Text, Line, Box }

/// <summary>1 ページ上の描画命令。座標は 1/100 インチ(印刷の既定単位)でページ左上が原点。</summary>
public sealed record DrawOp(DrawKind Kind, int X, int Y, int W, int H, string Text = "", float FontSize = 9f, bool Bold = false,
    TextAlign Align = TextAlign.Left, bool Border = false, string Fill = "");

public sealed class ReportDocument
{
    public int PageWidth { get; init; }
    public int PageHeight { get; init; }
    public bool Landscape { get; init; }
    public List<List<DrawOp>> Pages { get; } = [];
    public int RowCount { get; init; }
}

/// <summary>
/// バンド形式のレポートをページに割り付ける。描画(GDI+)とは分けてあり、ページ数や集計値を単体で検証できる。
/// 割付け順: レポートヘッダー → (グループヘッダー → 明細… → グループフッター)… → レポートフッター。
/// ページヘッダー/フッターは毎ページ。入らないバンドは次のページへ送る。
/// </summary>
public static class ReportEngine
{
    public const string ZebraFill = "#F2F4F7";

    /// <summary>レポートが使う項目を DB から読む。グループ → 並べ替え項目の順に並べる。</summary>
    public static DataTable LoadData(Db db, AppDef app, ReportDef def, DateTime? today = null)
    {
        var t = app.Table(def.TableKey) ?? throw new InvalidOperationException("レポートのテーブルを選んでください");
        var paths = UsedPaths(def).ToList();
        var order = new List<(string, bool)>();
        if (!string.IsNullOrWhiteSpace(def.GroupBy)) order.Add((def.GroupBy, false));
        if (!string.IsNullOrWhiteSpace(def.SortBy)) order.Add((def.SortBy, def.SortDesc));
        return SqlSource.Select(db, app, t, paths, def.Filters, order, 0, today);
    }

    public static IEnumerable<string> UsedPaths(ReportDef def)
    {
        if (!string.IsNullOrWhiteSpace(def.GroupBy)) yield return def.GroupBy;
        if (!string.IsNullOrWhiteSpace(def.SortBy)) yield return def.SortBy;
        foreach (var b in def.Bands)
            foreach (var i in b.Items)
                if (i.Kind is ReportItemKind.Field or ReportItemKind.Summary && !string.IsNullOrWhiteSpace(i.Field))
                    yield return i.Field;
    }

    public static Dictionary<string, FieldType> FieldTypes(AppDef app, ReportDef def)
    {
        var t = app.Table(def.TableKey);
        var d = new Dictionary<string, FieldType>(StringComparer.OrdinalIgnoreCase);
        if (t == null) return d;
        foreach (var p in UsedPaths(def).Distinct())
            if (FieldCatalog.Resolve(app, t, p) is { } f) d[p] = f.Type;
        return d;
    }

    public static ReportDocument Build(ReportDef def, DataTable data, IReadOnlyDictionary<string, FieldType> types, DateTime now)
    {
        def.Normalize();
        var doc = new ReportDocument { PageWidth = def.PageWidth, PageHeight = def.PageHeight, Landscape = def.Orientation == PageOrientation.Landscape, RowCount = data.Rows.Count };
        var rows = data.Rows.Cast<DataRow>().ToList();
        var left = def.Margin;
        var pageHeader = def.Band(BandKind.PageHeader);
        var pageFooter = def.Band(BandKind.PageFooter);
        var bottom = def.PageHeight - def.Margin - pageFooter.Height;
        List<DrawOp> page = null!;
        var y = 0;
        var groupText = "";

        var rh = def.Band(BandKind.ReportHeader);

        void NewPage()
        {
            page = [];
            doc.Pages.Add(page);
            y = def.Margin;
            // 1 ページ目はレポートヘッダー(表題)を先に置き、その下にページヘッダー(列見出し)
            if (doc.Pages.Count == 1 && rh.Height > 0)
            {
                Render(rh, null, rows, y);
                y += rh.Height;
            }
            if (pageHeader.Height > 0)
            {
                Render(pageHeader, null, rows, y);
                y += pageHeader.Height;
            }
        }

        void Ensure(int h)
        {
            var top = def.Margin + pageHeader.Height + (doc.Pages.Count == 1 ? rh.Height : 0);
            if (y + h > bottom && y > top) NewPage();
        }

        void Render(BandDef band, DataRow? row, IReadOnlyList<DataRow> scope, int top, bool zebra = false)
        {
            if (zebra) page.Add(new DrawOp(DrawKind.Box, left, top, def.BodyWidth, band.Height, Fill: ZebraFill));
            foreach (var it in band.Items)
            {
                var x = left + it.X;
                var iy = top + it.Y;
                switch (it.Kind)
                {
                    case ReportItemKind.Label:
                        page.Add(Text(it, x, iy, ReplaceTokens(it.Text, now, groupText)));
                        break;
                    case ReportItemKind.Field:
                    {
                        var r = row ?? (scope.Count > 0 ? scope[0] : null);
                        var v = r != null && data.Columns.Contains(it.Field) ? r[it.Field] : null;
                        types.TryGetValue(it.Field, out var ft);
                        page.Add(Text(it, x, iy, FormatValue(v, it.Format, ft)));
                        break;
                    }
                    case ReportItemKind.Summary:
                    {
                        types.TryGetValue(it.Field, out var ft);
                        var v = Aggregate(scope, it.Field, it.Func, data);
                        page.Add(Text(it, x, iy, FormatValue(v, it.Format, it.Func == AggregateFunc.Count ? FieldType.Integer : ft)));
                        break;
                    }
                    case ReportItemKind.Line:
                        page.Add(it.W >= it.H
                            ? new DrawOp(DrawKind.Line, x, iy + it.H / 2, it.W, 0)
                            : new DrawOp(DrawKind.Line, x + it.W / 2, iy, 0, it.H));
                        break;
                    case ReportItemKind.Box:
                        page.Add(new DrawOp(DrawKind.Box, x, iy, it.W, it.H, Border: true, Fill: it.BackColor));
                        break;
                }
            }
        }

        NewPage();

        var detail = def.Band(BandKind.Detail);
        var gh = def.Band(BandKind.GroupHeader);
        var gf = def.Band(BandKind.GroupFooter);
        var grouped = !string.IsNullOrWhiteSpace(def.GroupBy) && data.Columns.Contains(def.GroupBy);
        var groups = grouped
            ? rows.GroupBy(r => r[def.GroupBy] is DBNull ? "" : Convert.ToString(r[def.GroupBy], CultureInfo.CurrentCulture) ?? "").Select(g => g.ToList()).ToList()
            : [rows];
        foreach (var g in groups)
        {
            if (grouped)
            {
                types.TryGetValue(def.GroupBy, out var gt);
                groupText = g.Count > 0 ? FormatValue(g[0][def.GroupBy], "", gt) : "";
                if (gh.Height > 0) { Ensure(gh.Height + detail.Height); Render(gh, null, g, y); y += gh.Height; }
            }
            var n = 0;
            if (detail.Height > 0)
                foreach (var r in g)
                {
                    Ensure(detail.Height);
                    Render(detail, r, g, y, def.Zebra && n++ % 2 == 1);
                    y += detail.Height;
                }
            if (grouped && gf.Height > 0) { Ensure(gf.Height); Render(gf, null, g, y); y += gf.Height; }
        }
        groupText = "";
        var rf = def.Band(BandKind.ReportFooter);
        if (rf.Height > 0) { Ensure(rf.Height); Render(rf, null, rows, y); y += rf.Height; }

        if (pageFooter.Height > 0)
            foreach (var p in doc.Pages)
            {
                page = p;
                Render(pageFooter, null, rows, def.PageHeight - def.Margin - pageFooter.Height);
            }

        // ページ番号を埋める
        var total = doc.Pages.Count;
        for (var i = 0; i < total; i++)
        {
            var p = doc.Pages[i];
            for (var k = 0; k < p.Count; k++)
                if (p[k].Kind == DrawKind.Text && p[k].Text.Contains('{'))
                    p[k] = p[k] with { Text = p[k].Text.Replace("{Page}", (i + 1).ToString()).Replace("{Pages}", total.ToString()) };
        }
        return doc;
    }

    private static DrawOp Text(ReportItem it, int x, int y, string text)
        => new(DrawKind.Text, x, y, it.W, it.H, text, it.FontSize, it.Bold, it.Align, it.Border, it.BackColor);

    private static string ReplaceTokens(string s, DateTime now, string group)
        => s.Replace("{Today}", now.ToString("yyyy/MM/dd")).Replace("{Now}", now.ToString("yyyy/MM/dd HH:mm")).Replace("{Group}", group);

    public static object? Aggregate(IReadOnlyList<DataRow> rows, string field, AggregateFunc func, DataTable data)
    {
        if (func == AggregateFunc.Count) return rows.Count;
        if (string.IsNullOrWhiteSpace(field) || !data.Columns.Contains(field)) return null;
        var vals = rows.Select(r => r[field]).Where(v => v is not DBNull).ToList();
        if (vals.Count == 0) return null;
        if (vals[0] is DateTime)
        {
            var ds = vals.Select(Convert.ToDateTime).ToList();
            return func == AggregateFunc.Min ? ds.Min() : ds.Max();
        }
        var nums = vals.Select(v => Convert.ToDecimal(v, CultureInfo.InvariantCulture)).ToList();
        return func switch
        {
            AggregateFunc.Sum => nums.Sum(),
            AggregateFunc.Avg => nums.Average(),
            AggregateFunc.Max => nums.Max(),
            _ => nums.Min(),
        };
    }

    public static string FormatValue(object? v, string format, FieldType type)
    {
        if (v is null or DBNull) return "";
        if (!string.IsNullOrWhiteSpace(format) && v is IFormattable f)
        {
            try { return f.ToString(format, CultureInfo.GetCultureInfo("ja-JP")); }
            catch (FormatException) { /* 書式が正しくなければ既定へ */ }
        }
        return v switch
        {
            bool b => b ? "はい" : "いいえ",
            DateTime d => type == FieldType.DateTime ? d.ToString("yyyy/MM/dd HH:mm") : d.ToString("yyyy/MM/dd"),
            decimal m when type == FieldType.Money => m.ToString("#,0", CultureInfo.InvariantCulture),
            decimal m => m.ToString(m == decimal.Truncate(m) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture),
            int i when type == FieldType.Integer => i.ToString("#,0", CultureInfo.InvariantCulture),
            double dd => dd.ToString("#,0.##", CultureInfo.InvariantCulture),
            _ => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "",
        };
    }
}
