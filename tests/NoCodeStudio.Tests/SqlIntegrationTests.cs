using NoCodeStudio.Core.Bi;
using NoCodeStudio.Core.Reporting;
using NoCodeStudio.Core.Schema;

namespace NoCodeStudio.Tests;

/// <summary>NoCodeStudioDb_Test を作り直し、サンプルアプリを入れた状態から始める。</summary>
public sealed class DbFixture : IDisposable
{
    public const string Cs = @"Server=.\SQLEXPRESS;Database=NoCodeStudioDb_Test;Integrated Security=True;TrustServerCertificate=True;Encrypt=False;";
    public Db Db { get; }
    public AppRepository Repo { get; }
    public DataService Data { get; }
    public static readonly DateTime Today = new(2026, 10, 5);

    public DbFixture()
    {
        DbInitializer.DropDatabase(Cs);
        DbInitializer.EnsureDatabase(Cs, withSample: false);
        Db = new Db(Cs);
        Repo = new AppRepository(Db);
        Data = new DataService(Db);
        SampleApp.Create(Repo, Data, Today);
    }

    public AppDef Sample => Repo.LoadApp(Repo.ListApps().First(a => a.Name == SampleApp.Name).Id);

    public void Dispose() { }
}

[CollectionDefinition("db")]
public class DbCollection : ICollectionFixture<DbFixture>;

[Collection("db")]
public class SampleAppTests(DbFixture fx)
{
    [Fact]
    public void サンプルの構成()
    {
        var app = fx.Sample;
        Assert.Equal(4, app.Tables.Count);
        Assert.All(app.Tables, t => Assert.Equal(t.Name, t.AppliedName));
        Assert.Equal(4, fx.Repo.ListDesigns(app.Id, DesignRecord.Form).Count);
        Assert.Equal(2, fx.Repo.ListDesigns(app.Id, DesignRecord.Report).Count);
        Assert.Single(fx.Repo.ListDesigns(app.Id, DesignRecord.Dashboard));
        Assert.Empty(fx.Repo.PlanDdl(app).Steps);
        Assert.True(fx.Data.Count(app, app.TableByName("SalesOrder")!) > 100);
    }

    [Fact]
    public void 計算列が効いている()
    {
        var app = fx.Sample;
        var line = app.TableByName("OrderLine")!;
        var dt = fx.Data.List(app, line, top: 5);
        foreach (System.Data.DataRow r in dt.Rows)
            Assert.Equal(Convert.ToDecimal(r["Qty"]) * Convert.ToDecimal(r["UnitPrice"]), Convert.ToDecimal(r["Amount"]));
        Assert.True(dt.Columns.Contains(DataService.DisplayAlias("Product")));
    }

    [Fact]
    public void ダッシュボードの全部品が集計できる()
    {
        var app = fx.Sample;
        var d = fx.Repo.LoadDesign<DashboardDef>(app.Id, DesignRecord.Dashboard, "売上ダッシュボード")!;
        foreach (var w in d.Widgets)
        {
            var r = BiEngine.Run(fx.Db, app, w, DbFixture.Today);
            Assert.True(r.Error == null, w.Title + ": " + r.Error);
            Assert.NotEmpty(r.Categories);
        }
        var bar = BiEngine.Run(fx.Db, app, d.Widgets.First(w => w.Kind == WidgetKind.Bar), DbFixture.Today);
        Assert.True(bar.Categories.Count <= 9);
        var month = BiEngine.Run(fx.Db, app, d.Widgets.First(w => w.Title == "月別売上"), DbFixture.Today);
        Assert.Equal(12, month.Categories.Count);
        Assert.Equal("2025-11", month.Categories[0]);
        // 円グラフの合計 = KPI の売上合計
        var kpi = BiEngine.Run(fx.Db, app, d.Widgets[0], DbFixture.Today);
        var pie = BiEngine.Run(fx.Db, app, d.Widgets.First(w => w.Kind == WidgetKind.Pie), DbFixture.Today);
        Assert.Equal(kpi.Total!.Value, pie.Total!.Value, 2);
    }

    [Fact]
    public void レポートの小計の合計が総合計()
    {
        var app = fx.Sample;
        var def = fx.Repo.LoadDesign<ReportDef>(app.Id, DesignRecord.Report, "顧客別 受注明細一覧")!;
        var data = ReportEngine.LoadData(fx.Db, app, def, DbFixture.Today);
        var doc = ReportEngine.Build(def, data, ReportEngine.FieldTypes(app, def), DbFixture.Today);
        Assert.True(doc.Pages.Count > 3);
        var total = data.Rows.Cast<System.Data.DataRow>().Sum(r => Convert.ToDecimal(r["Amount"]));
        Assert.Contains(doc.Pages[^1], o => o.Text == total.ToString("#,0"));
        var all = fx.Db.ScalarAs<decimal>("SELECT SUM(l.Amount) FROM app001.OrderLine l JOIN app001.SalesOrder o ON o.Id = l.SalesOrder WHERE o.Status <> N'キャンセル'");
        Assert.Equal(all, total);
    }
}

[Collection("db")]
public class SchemaChangeTests(DbFixture fx)
{
    private AppDef NewApp(string name)
    {
        var app = fx.Repo.CreateApp(name);
        var m = M.Sales();
        app.Tables = m.Tables;
        fx.Repo.SaveTables(app);
        fx.Repo.ApplyDdl(app, fx.Repo.PlanDdl(app));
        return fx.Repo.LoadApp(app.Id);
    }

    [Fact]
    public void 改名と型変更でデータが残り_デザインも追従する()
    {
        var app = NewApp("改名テスト");
        var cust = app.TableByName("Customer")!;
        var order = app.TableByName("SalesOrder")!;
        var cid = fx.Data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "A社", ["Region"] = "東" });
        fx.Data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "123", ["OrderDate"] = "2026/4/1", ["Customer"] = cid });
        fx.Repo.SaveDesign(app.Id, DesignRecord.Report, "r", new ReportDef { TableKey = order.Key, GroupBy = "Customer.Region", Bands = [new BandDef { Kind = BandKind.Detail, Height = 20, Items = [new ReportItem { Kind = ReportItemKind.Field, Field = "No" }] }] });

        cust.Columns.First(c => c.Name == "Region").Name = "Area";
        var no = order.Column("No")!;
        no.Name = "OrderNo";
        no.Type = FieldType.Integer;
        fx.Repo.SaveTables(app);
        var plan = fx.Repo.PlanDdl(app);
        Assert.True(plan.HasDestructive);
        fx.Repo.ApplyDdl(app, plan);

        app = fx.Repo.LoadApp(app.Id);
        Assert.Empty(fx.Repo.PlanDdl(app).Steps);
        var row = fx.Data.Get(app, app.TableByName("SalesOrder")!, 1)!;
        Assert.Equal(123, row["OrderNo"]);
        var r = fx.Repo.LoadDesign<ReportDef>(app.Id, DesignRecord.Report, "r")!;
        Assert.Equal("Customer.Area", r.GroupBy);
        Assert.Equal("OrderNo", r.Bands[0].Items[0].Field);
    }

    [Fact]
    public void 変換できない型変更は全部取り消す()
    {
        var app = NewApp("失敗テスト");
        var cust = app.TableByName("Customer")!;
        fx.Data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "文字です" });
        cust.Columns.Add(M.C("Memo", FieldType.Text));
        cust.Column("Name")!.Type = FieldType.Integer;
        var plan = fx.Repo.PlanDdl(app);
        var ex = Assert.Throws<InvalidOperationException>(() => fx.Repo.ApplyDdl(app, plan));
        Assert.Contains("Name", ex.Message);
        var phys = PhysicalState.Read(fx.Db, app.SchemaName);
        Assert.False(phys.Tables["Customer"].ContainsKey("Memo")); // 追加も取り消された
        Assert.Equal("文字です", fx.Data.Get(app, cust, 1)!["Name"]);
        Assert.Contains("失敗", fx.Repo.DdlHistory(app.Id).Rows[0]["結果"].ToString());
    }

    [Fact]
    public void 入力検査と参照中の削除()
    {
        var app = NewApp("検査テスト");
        var cust = app.TableByName("Customer")!;
        cust.Column("Name")!.Required = true;
        var order = app.TableByName("SalesOrder")!;
        var ve = Assert.Throws<ValidationException>(() => fx.Data.Save(app, cust, null, new Dictionary<string, object?> { ["Region"] = "北" }));
        Assert.Contains(ve.Errors, e => e.Contains("必須"));
        Assert.Contains(ve.Errors, e => e.Contains("選択肢"));
        ve = Assert.Throws<ValidationException>(() => fx.Data.Save(app, order, null, new Dictionary<string, object?> { ["OrderDate"] = "あした", ["Customer"] = 999 }));
        Assert.Contains(ve.Errors, e => e.Contains("日付"));
        var cid = fx.Data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "B社" });
        fx.Data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "1", ["Customer"] = cid });
        Assert.Throws<ValidationException>(() => fx.Data.Delete(app, cust, cid));
        fx.Data.Save(app, cust, cid, new Dictionary<string, object?> { ["Region"] = "西" });
        Assert.Equal("B社", fx.Data.Get(app, cust, cid)!["Name"]); // 渡さなかった列は変わらない
    }

    [Fact]
    public void CSV取込_参照は表示名でもよい_誤りがあれば1件も入れない()
    {
        var app = NewApp("CSVテスト");
        var cust = app.TableByName("Customer")!;
        var order = app.TableByName("SalesOrder")!;
        fx.Data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "C社" });
        var (n, errs) = fx.Data.ImportCsv(app, order, new StringReader("番号,受注日,顧客\nA1,2026/5/1,C社\nA2,2026/5/2,1\n"));
        Assert.Empty(errs);
        Assert.Equal(2, n);
        (n, errs) = fx.Data.ImportCsv(app, order, new StringReader("番号,受注日,顧客\nA3,2026/5/1,C社\nA4,xx,無い社\n"));
        Assert.Equal(0, n);
        Assert.Equal(2, errs.Count);
        Assert.Equal(2, fx.Data.Count(app, order));
        var dt = fx.Data.List(app, order, "C社");
        Assert.Equal(2, dt.Rows.Count);
    }

    [Fact]
    public void 書き出しと読み込みで定義とデータが復元される_アプリ削除でスキーマも消える()
    {
        var src = fx.Sample;
        var json = fx.Repo.Export(src.Id, true, fx.Data);
        var copy = fx.Repo.Import(json, fx.Data, "コピー");
        Assert.NotEqual(src.Id, copy.Id);
        foreach (var t in src.Tables)
            Assert.Equal(fx.Data.Count(src, t), fx.Data.Count(copy, copy.TableByName(t.Name)!));
        Assert.Equal(fx.Repo.ListDesigns(src.Id, null).Count, fx.Repo.ListDesigns(copy.Id, null).Count);
        var d = fx.Repo.LoadDesign<DashboardDef>(copy.Id, DesignRecord.Dashboard, "売上ダッシュボード")!;
        Assert.Null(BiEngine.Run(fx.Db, copy, d.Widgets[0], DbFixture.Today).Error);

        fx.Repo.DeleteApp(copy.Id);
        Assert.Null(fx.Db.Scalar("SELECT SCHEMA_ID(@s)", ("s", copy.SchemaName)));
        Assert.DoesNotContain(fx.Repo.ListApps(), a => a.Id == copy.Id);
    }

    [Fact]
    public void デザインの保存_改名_重複()
    {
        var app = NewApp("デザインテスト");
        fx.Repo.SaveDesign(app.Id, DesignRecord.Form, "a", new FormDef { Name = "a" });
        fx.Repo.SaveDesign(app.Id, DesignRecord.Form, "b", new FormDef { Name = "b" });
        Assert.Throws<InvalidOperationException>(() => fx.Repo.SaveDesign(app.Id, DesignRecord.Form, "b", new FormDef(), "a"));
        fx.Repo.SaveDesign(app.Id, DesignRecord.Form, "c", new FormDef { Name = "c", Width = 999 }, "a");
        Assert.Null(fx.Repo.LoadDesign<FormDef>(app.Id, DesignRecord.Form, "a"));
        Assert.Equal(999, fx.Repo.LoadDesign<FormDef>(app.Id, DesignRecord.Form, "c")!.Width);
    }
}
