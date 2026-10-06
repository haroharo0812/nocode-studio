using System.Data;
using System.Text.Json;
using NoCodeStudio.Core.Bi;
using NoCodeStudio.Core.Query;
using NoCodeStudio.Core.Reporting;
using NoCodeStudio.Core.Schema;

namespace NoCodeStudio.Tests;

internal static class M
{
    public static ColumnDef C(string name, FieldType t, string disp = "", string? refKey = null, string expr = "", string choices = "")
        => new() { Name = name, DisplayName = disp == "" ? name : disp, Type = t, RefTableKey = refKey, Expression = expr, Choices = choices };

    /// <summary>顧客 ← 受注 ← 明細 の 3 表。</summary>
    public static AppDef Sales()
    {
        var cust = new TableDef { Name = "Customer", DisplayName = "顧客", DisplayColumn = "Name", Columns = [C("Name", FieldType.Text, "顧客名"), C("Region", FieldType.Choice, "地域", choices: "東\n西")] };
        var order = new TableDef { Name = "SalesOrder", DisplayName = "受注", DisplayColumn = "No", Columns = [C("No", FieldType.Text, "番号"), C("OrderDate", FieldType.Date, "受注日"), C("Customer", FieldType.Lookup, "顧客", cust.Key)] };
        var line = new TableDef { Name = "Line", DisplayName = "明細", Columns = [C("SalesOrder", FieldType.Lookup, "受注", order.Key), C("Qty", FieldType.Integer, "数量"), C("Price", FieldType.Money, "単価"), C("Amount", FieldType.Formula, "金額", expr: "[数量]*[単価]")] };
        return new AppDef { Id = 1, Name = "t", Tables = [cust, order, line] };
    }

    public static PhysicalState Applied(AppDef app)
    {
        DdlPlanner.MarkApplied(app);
        var s = new PhysicalState();
        foreach (var t in app.Tables)
        {
            var cols = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["Id"] = false, ["CreatedAt"] = false, ["UpdatedAt"] = false };
            foreach (var c in t.Columns) cols[c.Name] = c.Type == FieldType.Formula;
            s.Tables[t.Name] = cols;
            foreach (var c in t.Columns.Where(c => c.Type == FieldType.Lookup))
                s.ForeignKeys.Add(new($"FK_{t.Name}_{c.Name}", t.Name, c.Name, app.Table(c.RefTableKey)!.Name));
        }
        return s;
    }
}

public class FormulaTests
{
    private static readonly TableDef T = new()
    {
        Name = "L", Columns = [M.C("Qty", FieldType.Integer, "数量"), M.C("Price", FieldType.Money, "単価"), M.C("D", FieldType.Date, "日付"), M.C("Amt", FieldType.Formula, "金額", expr: "[Qty]*[Price]")],
    };

    [Fact]
    public void 表示名と物理名の両方で参照できる()
    {
        Assert.Null(FormulaTranslator.Translate(T, "[数量] * [Price] + 1.5", out var sql));
        Assert.Equal("[Qty] * [Price] + 1.5", sql);
    }

    [Fact]
    public void 関数とTODAYと文字列()
    {
        Assert.Null(FormulaTranslator.Translate(T, "DATEDIFF(day, [日付], TODAY())", out var sql));
        Assert.Equal("DATEDIFF(DAY , [D] , CAST(GETDATE() AS DATE))", sql);
        Assert.Null(FormulaTranslator.Translate(T, "IIF([数量] >= 10, '大口', 「小口」)", out sql));
        Assert.Contains("N'大口'", sql);
        Assert.Contains("N'小口'", sql);
        Assert.Contains(">=", sql);
        Assert.Null(FormulaTranslator.Translate(T, "CONCAT('it''s', [数量])", out sql));
        Assert.Contains("N'it''s'", sql);
    }

    [Theory]
    [InlineData("[無い項目]*2", "がありません")]
    [InlineData("EXEC([Qty])", "は使えません")]
    [InlineData("[Qty]; DROP TABLE x", "使えない文字")]
    [InlineData("([Qty]", "かっこ")]
    [InlineData("[金額]*2", "計算式の中で計算式")]
    [InlineData("  ", "空")]
    [InlineData("'abc", "閉じていません")]
    public void 不正な式はエラー(string expr, string msg)
    {
        var err = FormulaTranslator.Translate(T, expr, out _);
        Assert.NotNull(err);
        Assert.Contains(msg, err);
    }
}

public class NameTests
{
    [Theory]
    [InlineData("Customer", true)]
    [InlineData("a_1", true)]
    [InlineData("1abc", false)]
    [InlineData("顧客", false)]
    [InlineData("a b", false)]
    [InlineData("a]", false)]
    public void 物理名の検証(string n, bool ok) => Assert.Equal(ok, SqlNames.IsValid(n));

    [Fact]
    public void 物理名の候補()
    {
        Assert.Equal("Field1", SqlNames.Suggest("数量", "Field", []));
        Assert.Equal("Field2", SqlNames.Suggest("単価", "Field", ["Field1"]));
        Assert.Equal("EEmail", SqlNames.Suggest("Eメール Email", "Field", []));
        Assert.Equal("Id1", SqlNames.Suggest("Id", "Field", []));
        Assert.Equal("Field9x", SqlNames.Suggest("9x", "Field", []));
    }
}

public class DdlPlannerTests
{
    [Fact]
    public void 新規は作成と外部キーと計算列()
    {
        var app = M.Sales();
        var plan = DdlPlanner.Plan(app, new PhysicalState());
        Assert.Empty(plan.Errors);
        var sql = plan.Script;
        Assert.Contains("CREATE TABLE [app001].[Customer]", sql);
        Assert.Contains("[Name] NVARCHAR(100) NULL", sql);
        Assert.Contains("ADD [Amount] AS ([Qty] * [Price])", sql);
        Assert.Contains("FOREIGN KEY ([Customer]) REFERENCES [app001].[Customer]([Id])", sql);
        Assert.False(plan.HasDestructive);
        // 外部キーは表を全部作った後
        Assert.True(plan.Steps.FindLastIndex(s => s.Sql.StartsWith("CREATE TABLE")) < plan.Steps.FindIndex(s => s.Sql.Contains("FOREIGN KEY")));
    }

    [Fact]
    public void 変更が無ければ空()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        var plan = DdlPlanner.Plan(app, st);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void 列の改名と型変更と削除()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        var cust = app.Tables[0];
        cust.Columns[0].Name = "CustomerName";
        cust.Columns[0].Length = 200;
        cust.Columns.RemoveAt(1);
        var plan = DdlPlanner.Plan(app, st);
        Assert.Contains(plan.Steps, s => s.Sql == "EXEC sp_rename N'app001.Customer.Name', N'CustomerName', 'COLUMN'");
        Assert.Contains(plan.Steps, s => s.Sql.Contains("ALTER COLUMN [CustomerName] NVARCHAR(200) NULL") && s.Destructive);
        Assert.Contains(plan.Steps, s => s.Sql.Contains("DROP COLUMN [Region]") && s.Destructive);
        // 改名は型変更より前
        Assert.True(plan.Steps.FindIndex(s => s.Sql.StartsWith("EXEC sp_rename")) < plan.Steps.FindIndex(s => s.Sql.Contains("ALTER COLUMN")));
    }

    [Fact]
    public void 計算列のある表を変えると計算列を外して付け直す()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        app.Tables[2].Columns[1].Type = FieldType.Decimal; // Qty
        var plan = DdlPlanner.Plan(app, st);
        var drop = plan.Steps.FindIndex(s => s.Sql.Contains("DROP COLUMN [Amount]"));
        var alter = plan.Steps.FindIndex(s => s.Sql.Contains("ALTER COLUMN [Qty] DECIMAL(18,2)"));
        var add = plan.Steps.FindIndex(s => s.Sql.Contains("ADD [Amount] AS"));
        Assert.True(drop >= 0 && drop < alter && alter < add);
    }

    [Fact]
    public void 計算式だけ変えても付け直す()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        app.Tables[2].Columns[3].Expression = "[数量]*[単価]*1.1";
        var plan = DdlPlanner.Plan(app, st);
        Assert.Contains(plan.Steps, s => s.Sql.Contains("ADD [Amount] AS ([Qty] * [Price] * 1.1)"));
    }

    [Fact]
    public void 表の改名は外部キーを張り直す()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        app.Tables[0].Name = "Client";
        var plan = DdlPlanner.Plan(app, st);
        Assert.Contains(plan.Steps, s => s.Sql.Contains("DROP CONSTRAINT [FK_SalesOrder_Customer]"));
        Assert.Contains(plan.Steps, s => s.Sql == "EXEC sp_rename N'app001.Customer', N'Client'");
        Assert.Contains(plan.Steps, s => s.Sql.Contains("REFERENCES [app001].[Client]([Id])"));
    }

    [Fact]
    public void 表を消すと先に外部キーを外してDROP()
    {
        var app = M.Sales();
        var st = M.Applied(app);
        app.Tables.RemoveAt(2);
        var plan = DdlPlanner.Plan(app, st);
        var fk = plan.Steps.FindIndex(s => s.Sql.Contains("DROP CONSTRAINT [FK_Line_SalesOrder]"));
        var drop = plan.Steps.FindIndex(s => s.Sql == "DROP TABLE [app001].[Line]");
        Assert.True(fk >= 0 && fk < drop);
        Assert.True(plan.HasDestructive);
    }

    [Fact]
    public void 定義の誤りは計画しない()
    {
        var app = M.Sales();
        app.Tables[0].Columns.Add(M.C("Id", FieldType.Text));
        app.Tables[1].Columns[2].RefTableKey = null;
        app.Tables[0].Columns.Add(M.C("bad name", FieldType.Text));
        app.Tables[0].Columns.Add(M.C("Kind", FieldType.Choice));
        var plan = DdlPlanner.Plan(app, new PhysicalState());
        Assert.Empty(plan.Steps);
        Assert.Equal(4, plan.Errors.Count);
    }
}

public class FieldCatalogTests
{
    [Fact]
    public void 参照を辿ったパス()
    {
        var app = M.Sales();
        var line = app.Tables[2];
        var fields = FieldCatalog.Fields(app, line, 2);
        Assert.Contains(fields, f => f.Path == "SalesOrder.Customer.Region" && f.Display == "受注.顧客.地域");
        Assert.Contains(fields, f => f.Path == "SalesOrder.Customer" && f.Type == FieldType.Text);
        var r = FieldCatalog.Resolve(app, line, "SalesOrder.OrderDate");
        Assert.Equal(FieldType.Date, r!.Type);
        Assert.Null(FieldCatalog.Resolve(app, line, "Qty.Foo"));
        Assert.Equal("受注.ID", FieldCatalog.Resolve(app, line, "SalesOrder.Id")!.Display);
    }

    [Fact]
    public void SQLは必要な分だけJOINし値はパラメータ()
    {
        var app = M.Sales();
        var src = new SqlSource(app, app.Tables[2]) { Today = new DateTime(2026, 10, 5) };
        Assert.Equal("j2.[Region]", src.Expr("SalesOrder.Customer.Region"));
        Assert.Equal("j1.[No]", src.Expr("SalesOrder"));
        Assert.Equal(2, src.From.Split("LEFT JOIN").Length - 1);
        var where = src.Where([new FilterCond { Field = "SalesOrder.OrderDate", Op = FilterOp.Eq, Value = "今月" }, new FilterCond { Field = "SalesOrder.Customer", Op = FilterOp.Contains, Value = "50%'" }]);
        Assert.Contains("j1.[OrderDate] >= @p0 AND j1.[OrderDate] < @p1", where);
        Assert.Equal(new DateTime(2026, 10, 1), src.Parameters["@p0"]);
        Assert.Equal(new DateTime(2026, 11, 1), src.Parameters["@p1"]);
        Assert.Equal("%50\\%'%", src.Parameters["@p2"]);
        Assert.DoesNotContain("50", where);
    }

    [Fact]
    public void 抽出条件の値の型変換()
    {
        Assert.Equal(1200m, SqlSource.Convert(FieldType.Money, "¥1,200"));
        Assert.Equal(new DateTime(2026, 4, 1), SqlSource.Convert(FieldType.Date, "2026/4/1"));
        Assert.Equal(true, SqlSource.Convert(FieldType.YesNo, "はい"));
        Assert.Throws<FormatException>(() => SqlSource.Convert(FieldType.Integer, "abc"));
    }
}

public class BiShapeTests
{
    private static List<(string D, string S, double? V)> Rows(params (string, string, double)[] r) => r.Select(x => (x.Item1, x.Item2, (double?)x.Item3)).ToList();

    [Fact]
    public void 上位N件と残りはその他()
    {
        var res = new BiResult();
        var w = new WidgetDef { Func = AggregateFunc.Sum, Sort = WidgetSort.ValueDesc, TopN = 2 };
        BiEngine.Shape(res, Rows(("A", "", 10), ("B", "", 30), ("C", "", 20), ("D", "", 5)), w, "合計", false);
        Assert.Equal(["B", "C", "その他"], res.Categories);
        Assert.Equal(15, res.Values[2, 0]);
        Assert.Equal(65, res.Total);
    }

    [Fact]
    public void 系列は8つまで()
    {
        var rows = Enumerable.Range(0, 10).Select(i => ("X", "S" + i, (double?)(i + 1))).ToList();
        var res = new BiResult();
        BiEngine.Shape(res, rows, new WidgetDef { Func = AggregateFunc.Count }, null, false);
        Assert.Equal(8, res.Series.Count);
        Assert.Equal("その他", res.Series[^1]);
        Assert.Equal(1 + 2 + 3, res.Values[0, 7]);
    }

    [Fact]
    public void 数値の分類は数値順_空は最後()
    {
        var res = new BiResult();
        BiEngine.Shape(res, Rows(("10", "", 1), ("9", "", 1), ("100", "", 1)), new WidgetDef(), "n", true);
        Assert.Equal(["9", "10", "100"], res.Categories);
        res = new BiResult();
        BiEngine.Shape(res, Rows(("(空)", "", 1), ("あ", "", 1)), new WidgetDef(), "n", false);
        Assert.Equal("(空)", res.Categories[^1]);
    }
}

public class ReportEngineTests
{
    private static (ReportDef, DataTable) Make(int rows, int groups)
    {
        var dt = new DataTable();
        dt.Columns.Add("G", typeof(string));
        dt.Columns.Add("Amt", typeof(decimal));
        for (var i = 0; i < rows; i++) dt.Rows.Add("G" + (i % groups), 100m);
        var sorted = dt.Select("", "G").CopyToDataTable();
        var r = new ReportDef { GroupBy = "G" };
        r.Normalize();
        r.Band(BandKind.PageHeader).Height = 30;
        r.Band(BandKind.PageHeader).Items.Add(new ReportItem { Kind = ReportItemKind.Label, Text = "見出し" });
        r.Band(BandKind.GroupHeader).Height = 20;
        r.Band(BandKind.GroupHeader).Items.Add(new ReportItem { Kind = ReportItemKind.Label, Text = "■{Group}" });
        r.Band(BandKind.Detail).Height = 20;
        r.Band(BandKind.Detail).Items.Add(new ReportItem { Kind = ReportItemKind.Field, Field = "Amt" });
        r.Band(BandKind.GroupFooter).Height = 20;
        r.Band(BandKind.GroupFooter).Items.Add(new ReportItem { Kind = ReportItemKind.Summary, Field = "Amt", Func = AggregateFunc.Sum, Text = "gsum" });
        r.Band(BandKind.ReportFooter).Height = 20;
        r.Band(BandKind.ReportFooter).Items.Add(new ReportItem { Kind = ReportItemKind.Summary, Field = "Amt", Func = AggregateFunc.Sum });
        r.Band(BandKind.PageFooter).Height = 20;
        r.Band(BandKind.PageFooter).Items.Add(new ReportItem { Kind = ReportItemKind.Label, Text = "{Page}/{Pages}" });
        return (r, sorted);
    }

    [Fact]
    public void 改ページとページ番号()
    {
        var (r, dt) = Make(120, 3);
        var doc = ReportEngine.Build(r, dt, new Dictionary<string, FieldType> { ["Amt"] = FieldType.Money }, new DateTime(2026, 10, 5));
        Assert.True(doc.Pages.Count >= 3);
        var n = doc.Pages.Count;
        for (var i = 0; i < n; i++)
        {
            Assert.Contains(doc.Pages[i], o => o.Text == $"{i + 1}/{n}");
            Assert.Contains(doc.Pages[i], o => o.Text == "見出し");
            // 本文はページフッターに重ならない
            Assert.All(doc.Pages[i].Where(o => o.Text is not ("" or "見出し") && !o.Text.Contains('/')), o => Assert.True(o.Y + o.H <= r.PageHeight - r.Margin - 20));
        }
        Assert.Equal(120, doc.Pages.Sum(p => p.Count(o => o.Text == "100")));
        Assert.Equal(3, doc.Pages.Sum(p => p.Count(o => o.Text == "4,000")));
        Assert.Contains(doc.Pages[^1], o => o.Text == "12,000");
        Assert.Contains(doc.Pages[0], o => o.Text == "■G0");
    }

    [Fact]
    public void 書式()
    {
        Assert.Equal("¥1,234", ReportEngine.FormatValue(1234m, "¥#,0", FieldType.Money));
        Assert.Equal("2026/10/05", ReportEngine.FormatValue(new DateTime(2026, 10, 5), "", FieldType.Date));
        Assert.Equal("はい", ReportEngine.FormatValue(true, "", FieldType.YesNo));
        Assert.Equal("1.5", ReportEngine.FormatValue(1.5m, "", FieldType.Decimal));
        Assert.Equal("", ReportEngine.FormatValue(DBNull.Value, "", FieldType.Text));
    }
}

public class CsvAndJsonTests
{
    [Fact]
    public void CSVの引用符と改行()
    {
        var rows = Csv.Read(new StringReader("﻿a,b,c\r\n\"x,1\",\"he said \"\"hi\"\"\",\"l1\nl2\"\r\n,,\n"));
        Assert.Equal(3, rows.Count);
        Assert.Equal("a", rows[0][0]);
        Assert.Equal("x,1", rows[1][0]);
        Assert.Equal("he said \"hi\"", rows[1][1]);
        Assert.Equal("l1\nl2", rows[1][2]);
        Assert.Equal("\"a,b\"", Csv.Escape("a,b"));
    }

    [Fact]
    public void デザインのJSON往復()
    {
        var d = new DashboardDef { Name = "x", Widgets = [new WidgetDef { Kind = WidgetKind.Pie, Dimension = "A.B", Filters = [new FilterCond { Field = "C", Op = FilterOp.Contains, Value = "v" }] }] };
        var json = JsonSerializer.Serialize(d, AppRepository.Json);
        Assert.Contains("\"Pie\"", json);
        Assert.DoesNotContain("DimensionDisplay", json);
        var back = JsonSerializer.Deserialize<DashboardDef>(json, AppRepository.Json)!;
        Assert.Equal(FilterOp.Contains, back.Widgets[0].Filters[0].Op);
        Assert.Equal("A.B", back.Widgets[0].Dimension);
    }

    [Fact]
    public void 改名の伝播はKeyで追う()
    {
        var oldApp = M.Sales();
        var newApp = JsonSerializer.Deserialize<AppDef>(JsonSerializer.Serialize(oldApp, AppRepository.Json), AppRepository.Json)!;
        newApp.Tables[1].Columns[2].Name = "Client";   // SalesOrder.Customer → Client
        newApp.Tables[0].Columns[1].Name = "Area";     // Customer.Region → Area
        Assert.Equal("SalesOrder.Client.Area", RenameRefs.Path(oldApp, newApp, oldApp.Tables[2], "SalesOrder.Customer.Region"));
        Assert.Equal("Qty", RenameRefs.Path(oldApp, newApp, oldApp.Tables[2], "Qty"));
    }

    [Fact]
    public void 画面の自動配置()
    {
        var app = M.Sales();
        var f = new FormDef();
        FormFactory.AutoLayout(app, app.Tables[1], f, _ => "明細入力");
        Assert.Contains(f.Controls, c => c.Kind == ControlKind.DropDown && c.Field == "Customer");
        Assert.Contains(f.Controls, c => c.Kind == ControlKind.DatePicker && c.Field == "OrderDate");
        Assert.Contains(f.Controls, c => c.Kind == ControlKind.SubGrid && c.ChildTableKey == app.Tables[2].Key && c.ChildForm == "明細入力");
        Assert.Equal(3, f.Controls.Count(c => c.Kind == ControlKind.Button));
        Assert.All(f.Controls, c => Assert.True(c.X + c.W <= f.Width && c.Y + c.H <= f.Height));
    }
}
