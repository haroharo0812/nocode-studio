using NoCodeStudio.Core.Model;

namespace NoCodeStudio.Core.Data;

/// <summary>初回起動時に入れるサンプル「顧客・受注管理」。テーブル 4 つ・画面 4 つ・レポート 2 つ・ダッシュボード 1 つ。</summary>
public static class SampleApp
{
    public const string Name = "顧客・受注管理(サンプル)";

    public static AppDef Create(AppRepository repo, DataService data, DateTime today)
    {
        var app = repo.CreateApp(Name, "ノーコード開発スタジオの使い方を確かめるためのサンプル。自由に変更・削除してかまいません。");

        static ColumnDef C(string name, string disp, FieldType t, bool req = false, int len = 100, string choices = "", string? refKey = null, string expr = "")
            => new() { Name = name, DisplayName = disp, Type = t, Required = req, Length = len, Choices = choices, RefTableKey = refKey, Expression = expr };

        var customer = new TableDef
        {
            Name = "Customer", DisplayName = "顧客", DisplayColumn = "Name", X = 40, Y = 40,
            Columns =
            [
                C("Name", "顧客名", FieldType.Text, true),
                C("Region", "地域", FieldType.Choice, choices: "北海道\n東北\n関東\n中部\n近畿\n中国・四国\n九州"),
                C("Rank", "ランク", FieldType.Choice, len: 10, choices: "A\nB\nC"),
                C("Phone", "電話番号", FieldType.Text, len: 20),
                C("Email", "メール", FieldType.Text),
                C("Since", "取引開始日", FieldType.Date),
                C("Note", "備考", FieldType.LongText),
            ],
        };
        var product = new TableDef
        {
            Name = "Product", DisplayName = "商品", DisplayColumn = "Name", X = 40, Y = 330,
            Columns =
            [
                C("Name", "商品名", FieldType.Text, true),
                C("Category", "分類", FieldType.Choice, choices: "ハードウェア\nソフトウェア\nサービス\n消耗品"),
                C("UnitPrice", "単価", FieldType.Money, true),
                C("OnSale", "販売中", FieldType.YesNo),
            ],
        };
        var order = new TableDef
        {
            Name = "SalesOrder", DisplayName = "受注", DisplayColumn = "OrderNo", X = 360, Y = 40,
            Columns =
            [
                C("OrderNo", "受注番号", FieldType.Text, true, 20),
                C("OrderDate", "受注日", FieldType.Date, true),
                C("Customer", "顧客", FieldType.Lookup, true, refKey: customer.Key),
                C("Status", "状況", FieldType.Choice, true, 20, "見積\n受注\n出荷済\n請求済\nキャンセル"),
                C("DueDate", "納期", FieldType.Date),
                C("Note", "備考", FieldType.LongText),
            ],
        };
        var line = new TableDef
        {
            Name = "OrderLine", DisplayName = "受注明細", X = 680, Y = 200,
            Columns =
            [
                C("SalesOrder", "受注", FieldType.Lookup, true, refKey: order.Key),
                C("Product", "商品", FieldType.Lookup, true, refKey: product.Key),
                C("Qty", "数量", FieldType.Integer, true),
                C("UnitPrice", "単価", FieldType.Money, true),
                C("Amount", "金額", FieldType.Formula, expr: "ISNULL([数量], 0) * ISNULL([単価], 0)"),
            ],
        };
        app.Tables = [customer, product, order, line];
        repo.SaveTables(app);
        repo.ApplyDdl(app, repo.PlanDdl(app));

        // ───── データ ─────
        var rnd = new Random(42);
        string[] names = ["北星商事", "みちのく物産", "東都システム", "かながわ精機", "富士見工業", "名港ロジスティクス", "なにわ電機", "京阪サービス",
            "瀬戸内マリン", "博多フーズ", "さっぽろ建設", "湘南デザイン"];
        string[] regions = ["北海道", "東北", "関東", "関東", "中部", "中部", "近畿", "近畿", "中国・四国", "九州", "北海道", "関東"];
        var custIds = new List<int>();
        for (var i = 0; i < names.Length; i++)
            custIds.Add(data.Save(app, customer, null, new Dictionary<string, object?>
            {
                ["Name"] = names[i], ["Region"] = regions[i], ["Rank"] = i % 3 == 0 ? "A" : i % 3 == 1 ? "B" : "C",
                ["Phone"] = $"0{3 + i % 6}-{1000 + i * 37:0000}-{2000 + i * 91:0000}", ["Email"] = $"info{i + 1}@example.jp",
                ["Since"] = today.AddDays(-400 - i * 53),
            }));
        (string N, string C, int P)[] products =
        [
            ("ノートPC 14型", "ハードウェア", 168000), ("液晶モニター 27型", "ハードウェア", 42000), ("複合機リース(月額)", "ハードウェア", 18000),
            ("業務パッケージ ライセンス", "ソフトウェア", 240000), ("クラウド会計(年額)", "ソフトウェア", 96000), ("セキュリティ対策ソフト", "ソフトウェア", 7800),
            ("導入支援(1日)", "サービス", 80000), ("保守サポート(年額)", "サービス", 120000), ("トナーカートリッジ", "消耗品", 12800), ("コピー用紙 A4 5箱", "消耗品", 4500),
        ];
        var prodIds = products.Select((p, i) => (Id: data.Save(app, product, null, new Dictionary<string, object?>
        {
            ["Name"] = p.N, ["Category"] = p.C, ["UnitPrice"] = p.P, ["OnSale"] = i != 2,
        }), Price: p.P)).ToList();

        string[] statuses = ["請求済", "請求済", "請求済", "出荷済", "受注", "見積", "キャンセル"];
        var start = new DateTime(today.Year, today.Month, 1).AddMonths(-11);
        var no = 1;
        for (var d = start; d <= today; d = d.AddDays(1 + rnd.Next(0, 3)))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var recent = (today - d).TotalDays < 30;
            var status = recent ? (rnd.Next(3) == 0 ? "見積" : "受注") : statuses[rnd.Next(statuses.Length)];
            var oid = data.Save(app, order, null, new Dictionary<string, object?>
            {
                ["OrderNo"] = $"SO-{d:yyMM}-{no++:0000}", ["OrderDate"] = d, ["Customer"] = custIds[(int)Math.Floor(Math.Pow(rnd.NextDouble(), 1.6) * custIds.Count)],
                ["Status"] = status, ["DueDate"] = d.AddDays(14 + rnd.Next(0, 30)),
            });
            var lines = 1 + rnd.Next(0, 3);
            var used = new HashSet<int>();
            for (var k = 0; k < lines; k++)
            {
                var p = rnd.Next(prodIds.Count);
                if (!used.Add(p)) continue;
                var qty = prodIds[p].Price > 100000 ? 1 + rnd.Next(0, 3) : 1 + rnd.Next(0, 12);
                data.Save(app, line, null, new Dictionary<string, object?>
                {
                    ["SalesOrder"] = oid, ["Product"] = prodIds[p].Id, ["Qty"] = qty, ["UnitPrice"] = prodIds[p].Price,
                });
            }
        }

        // ───── 画面 ─────
        string? ChildForm(TableDef t) => t.Key == line.Key ? "受注明細入力" : null;
        foreach (var (t, name) in new[] { (customer, "顧客入力"), (product, "商品入力"), (order, "受注入力"), (line, "受注明細入力") })
        {
            var f = new FormDef { Name = name };
            FormFactory.AutoLayout(app, t, f, ChildForm);
            if (t == order) f.ListColumns = "OrderNo,OrderDate,Customer,Status";
            if (t == line) f.ListColumns = "SalesOrder,Product,Qty,Amount";
            repo.SaveDesign(app.Id, DesignRecord.Form, name, f);
        }

        // ───── レポート ─────
        var r1 = new ReportDef { Name = "顧客別 受注明細一覧", GroupBy = "SalesOrder.Customer", SortBy = "SalesOrder.OrderDate" };
        r1.Filters.Add(new FilterCond { Field = "SalesOrder.Status", Op = FilterOp.Ne, Value = "キャンセル" });
        ReportFactory.Tabular(app, line, r1, ["SalesOrder.OrderDate", "SalesOrder.OrderNo", "Product", "Qty", "UnitPrice", "Amount"], "顧客別 受注明細一覧");
        repo.SaveDesign(app.Id, DesignRecord.Report, r1.Name, r1);

        var r2 = new ReportDef { Name = "顧客台帳", SortBy = "Region", Orientation = PageOrientation.Landscape };
        ReportFactory.Tabular(app, customer, r2, ["Name", "Region", "Rank", "Phone", "Email", "Since"], "顧客台帳");
        repo.SaveDesign(app.Id, DesignRecord.Report, r2.Name, r2);

        // ───── ダッシュボード ─────
        static FilterCond NotCancel(string path) => new() { Field = path, Op = FilterOp.Ne, Value = "キャンセル" };
        var dash = new DashboardDef { Name = "売上ダッシュボード", Width = 1120, Height = 780 };
        dash.Widgets.AddRange(
        [
            new WidgetDef { Kind = WidgetKind.Kpi, Title = "売上合計(キャンセル除く)", X = 16, Y = 16, W = 260, H = 120, TableKey = line.Key, Func = AggregateFunc.Sum, Measure = "Amount", Format = "¥#,0", Filters = [NotCancel("SalesOrder.Status")] },
            new WidgetDef { Kind = WidgetKind.Kpi, Title = "今月の売上", X = 292, Y = 16, W = 260, H = 120, TableKey = line.Key, Func = AggregateFunc.Sum, Measure = "Amount", Format = "¥#,0",
                Filters = [NotCancel("SalesOrder.Status"), new FilterCond { Field = "SalesOrder.OrderDate", Op = FilterOp.Eq, Value = "今月" }] },
            new WidgetDef { Kind = WidgetKind.Kpi, Title = "受注件数", X = 568, Y = 16, W = 260, H = 120, TableKey = order.Key, Func = AggregateFunc.Count, Format = "#,0 件", Filters = [NotCancel("Status")] },
            new WidgetDef { Kind = WidgetKind.Kpi, Title = "顧客数", X = 844, Y = 16, W = 260, H = 120, TableKey = customer.Key, Func = AggregateFunc.Count, Format = "#,0 社" },
            new WidgetDef { Kind = WidgetKind.Column, Title = "月別売上", X = 16, Y = 152, W = 640, H = 300, TableKey = line.Key, Dimension = "SalesOrder.OrderDate", DateGroup = DateGrouping.Month,
                Func = AggregateFunc.Sum, Measure = "Amount", Format = "#,0", Filters = [NotCancel("SalesOrder.Status")], ShowValues = false },
            new WidgetDef { Kind = WidgetKind.Pie, Title = "商品分類別 売上構成", X = 672, Y = 152, W = 432, H = 300, TableKey = line.Key, Dimension = "Product.Category",
                Func = AggregateFunc.Sum, Measure = "Amount", Format = "#,0", Sort = WidgetSort.ValueDesc, Filters = [NotCancel("SalesOrder.Status")] },
            new WidgetDef { Kind = WidgetKind.Bar, Title = "顧客別 売上 上位 8 社", X = 16, Y = 468, W = 400, H = 296, TableKey = line.Key, Dimension = "SalesOrder.Customer",
                Func = AggregateFunc.Sum, Measure = "Amount", Format = "#,0", Sort = WidgetSort.ValueDesc, TopN = 8, Filters = [NotCancel("SalesOrder.Status")] },
            new WidgetDef { Kind = WidgetKind.Line, Title = "四半期別 地域別 受注件数", X = 432, Y = 468, W = 360, H = 296, TableKey = order.Key, Dimension = "OrderDate", DateGroup = DateGrouping.Quarter,
                Series = "Customer.Region", Func = AggregateFunc.Count, Format = "#,0", ShowValues = false },
            new WidgetDef { Kind = WidgetKind.Table, Title = "状況 × ランク 受注件数", X = 808, Y = 468, W = 296, H = 296, TableKey = order.Key, Dimension = "Status", Series = "Customer.Rank",
                Func = AggregateFunc.Count, Format = "#,0" },
        ]);
        repo.SaveDesign(app.Id, DesignRecord.Dashboard, dash.Name, dash);

        AddNotifyRules(repo, app.Id, order.Key);
        return repo.LoadApp(app.Id);
    }
    /// <summary>サンプルの通知ルール 3 つ(納期が近い受注 / 新しい受注 / キャンセル発生)。</summary>
    public static void AddNotifyRules(AppRepository repo, int appId, string orderKey)
    {
        // ───── 通知 ─────
        static FilterCond F(string f, FilterOp op, string v) => new() { Field = f, Op = op, Value = v };
        var n1 = new NotifyDef
        {
            Name = "納期が近い受注", TableKey = orderKey, Trigger = NotifyTrigger.Schedule, ScheduleTime = "08:30",
            Filters = [F("DueDate", FilterOp.Ge, "今日"), F("DueDate", FilterOp.Le, "今日+3"), F("Status", FilterOp.Ne, "出荷済"), F("Status", FilterOp.Ne, "請求済"), F("Status", FilterOp.Ne, "キャンセル")],
            Title = "【納期間近】{受注番号} {顧客} 様",
            Body = "受注番号: {受注番号}\n顧客: {顧客}(電話 {顧客.電話番号})\n納期: {納期}\n状況: {状況}\n\n納期まで 3 日以内です。出荷の準備を確認してください。",
        };
        var n2 = new NotifyDef
        {
            Name = "新しい受注", TableKey = orderKey, Trigger = NotifyTrigger.Created,
            Title = "新しい受注: {受注番号}", Body = "{顧客} 様から受注を登録しました。\n受注日: {受注日} / 納期: {納期} / 状況: {状況}",
        };
        var n3 = new NotifyDef
        {
            Name = "キャンセル発生", TableKey = orderKey, Trigger = NotifyTrigger.Updated, WatchField = "Status",
            Filters = [F("Status", FilterOp.Eq, "キャンセル")],
            Title = "【キャンセル】{受注番号} {顧客} 様", Body = "受注 {受注番号}(受注日 {受注日})がキャンセルになりました。",
        };
        foreach (var n in new[] { n1, n2, n3 })
            if (repo.LoadDesign<NotifyDef>(appId, DesignRecord.Notify, n.Name) == null) repo.SaveDesign(appId, DesignRecord.Notify, n.Name, n);
    }

    /// <summary>通知機能より前に作ったサンプルにも、通知ルールを 1 度だけ足す(削除されたら足し直さない)。</summary>
    public static void UpgradeExisting(AppRepository repo)
    {
        const string flag = "sample.notify.added";
        if (repo.Db.Scalar("SELECT Value FROM meta.Settings WHERE SettingKey = @k", ("k", flag)) != null) return;
        var sample = repo.ListApps().FirstOrDefault(a => a.Name == Name);
        if (sample != null)
        {
            var app = repo.LoadApp(sample.Id);
            if (app.TableByName("SalesOrder") is { } order && order.Column("DueDate") != null && order.Column("Status") != null && order.Column("Customer") != null
                && repo.ListDesigns(app.Id, DesignRecord.Notify).Count == 0)
                AddNotifyRules(repo, app.Id, order.Key);
        }
        repo.Db.Execute("INSERT INTO meta.Settings(SettingKey, Value) VALUES (@k, N'1')", ("k", flag));
    }
}
