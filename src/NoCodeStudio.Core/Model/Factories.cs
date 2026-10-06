using NoCodeStudio.Core.Query;

namespace NoCodeStudio.Core.Model;

/// <summary>項目の型に合う入力部品と、項目から画面を自動で並べる処理。</summary>
public static class FormFactory
{
    public const int Grid = 8;

    public static ControlKind KindFor(FieldType t) => t switch
    {
        FieldType.LongText => ControlKind.MultiLineText,
        FieldType.Integer or FieldType.Decimal or FieldType.Money or FieldType.Formula => ControlKind.Number,
        FieldType.Date or FieldType.DateTime => ControlKind.DatePicker,
        FieldType.YesNo => ControlKind.CheckBox,
        FieldType.Choice or FieldType.Lookup => ControlKind.DropDown,
        _ => ControlKind.TextBox,
    };

    /// <summary>項目 1 つ分(ラベル + 入力部品)を作る。</summary>
    public static List<ControlDef> FieldPair(ColumnDef c, int x, int y, int labelWidth = 112)
    {
        var kind = KindFor(c.Type);
        var w = kind switch
        {
            ControlKind.MultiLineText => 360,
            ControlKind.Number => 136,
            ControlKind.DatePicker => 136,
            ControlKind.CheckBox => 160,
            _ => c.Type == FieldType.Text && c.Length <= 20 ? 160 : 280,
        };
        var h = kind == ControlKind.MultiLineText ? 64 : 24;
        return
        [
            new ControlDef { Kind = ControlKind.Label, X = x, Y = y + 3, W = labelWidth - 8, H = 20, Text = c + (c.Required ? " *" : "") },
            new ControlDef { Kind = kind, X = x + labelWidth, Y = y, W = w, H = h, Field = c.Name, ReadOnly = c.Type == FieldType.Formula,
                Text = kind == ControlKind.CheckBox ? c.ToString() : "" },
        ];
    }

    /// <summary>テーブルの全項目を縦に並べ、操作ボタンと(子テーブルがあれば)明細一覧を付ける。</summary>
    public static void AutoLayout(AppDef app, TableDef t, FormDef f, Func<TableDef, string?>? childFormName = null)
    {
        f.Controls.Clear();
        f.TableKey = t.Key;
        var y = 16;
        f.Controls.Add(new ControlDef { Kind = ControlKind.Label, X = 16, Y = y, W = 400, H = 28, Text = t.ToString(), FontSize = 14, Bold = true });
        y += 44;
        foreach (var c in t.Columns)
        {
            var pair = FieldPair(c, 16, y);
            f.Controls.AddRange(pair);
            y += pair.Max(p => p.H) + 10;
        }
        var maxX = f.Controls.Max(c => c.X + c.W);
        foreach (var child in app.Tables.Where(ct => ct.Columns.Any(c => c.Type == FieldType.Lookup && c.RefTableKey == t.Key)))
        {
            y += 6;
            f.Controls.Add(new ControlDef { Kind = ControlKind.Label, X = 16, Y = y, W = 300, H = 20, Text = child + " の一覧", Bold = true });
            y += 24;
            f.Controls.Add(new ControlDef { Kind = ControlKind.SubGrid, X = 16, Y = y, W = Math.Max(560, maxX - 16), H = 160, ChildTableKey = child.Key, ChildForm = childFormName?.Invoke(child) ?? "" });
            y += 170;
            maxX = Math.Max(maxX, 16 + Math.Max(560, maxX - 16));
        }
        y += 8;
        var bx = 16;
        foreach (var (text, act) in new[] { ("新規", ButtonAction.New), ("保存", ButtonAction.Save), ("削除", ButtonAction.Delete) })
        {
            f.Controls.Add(new ControlDef { Kind = ControlKind.Button, X = bx, Y = y, W = 96, H = 30, Text = text, Action = act });
            bx += 104;
        }
        f.Width = Math.Max(480, maxX + 24);
        f.Height = y + 30 + 24;
        f.ListColumns = string.Join(",", t.Columns.Where(c => c.Type is not FieldType.LongText).Take(4).Select(c => c.Name));
    }
}

/// <summary>項目を選ぶだけで一覧表形式のレポートを組み立てる。</summary>
public static class ReportFactory
{
    /// <summary>「受注.受注日」→「受注日」。見出しは最後の区切りだけで足りる。</summary>
    public static string ShortName(string display) => display[(display.LastIndexOf('.') + 1)..];

    public static void Tabular(AppDef app, TableDef t, ReportDef r, IReadOnlyList<string> paths, string title)
    {
        r.TableKey = t.Key;
        r.Bands.Clear();
        r.Normalize();
        var body = r.BodyWidth;
        var fields = paths.Select(p => FieldCatalog.Resolve(app, t, p)).Where(f => f != null).Cast<FieldInfo>().ToList();
        int Weight(FieldInfo f) => f.IsNumeric ? 2 : f.IsDate ? 2 : f.Type == FieldType.YesNo ? 1 : 3;
        var totalW = Math.Max(1, fields.Sum(Weight));
        var xs = new List<(FieldInfo F, int X, int W)>();
        var x = 0;
        foreach (var f in fields)
        {
            var w = body * Weight(f) / totalW;
            xs.Add((f, x, w));
            x += w;
        }

        var rh = r.Band(BandKind.ReportHeader);
        rh.Height = 56;
        rh.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = 0, Y = 4, W = body - 200, H = 34, Text = title, FontSize = 16, Bold = true });
        rh.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = body - 200, Y = 14, W = 200, H = 20, Text = "出力日 {Today}", Align = TextAlign.Right });

        var ph = r.Band(BandKind.PageHeader);
        ph.Height = 28;
        foreach (var (f, fx, fw) in xs)
            ph.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = fx, Y = 4, W = fw, H = 20, Text = ShortName(f.Display), Bold = true, Align = f.IsNumeric ? TextAlign.Right : TextAlign.Left, BackColor = "#E8EEF6" });
        ph.Items.Add(new ReportItem { Kind = ReportItemKind.Line, X = 0, Y = 24, W = body, H = 2 });

        var d = r.Band(BandKind.Detail);
        d.Height = 22;
        foreach (var (f, fx, fw) in xs)
            d.Items.Add(new ReportItem { Kind = ReportItemKind.Field, X = fx, Y = 2, W = fw, H = 18, Field = f.Path, Align = f.IsNumeric ? TextAlign.Right : TextAlign.Left });

        // 単価・率は合計しても意味がないので小計・総合計の対象から外す
        var sums = xs.Where(v => v.F.Type is FieldType.Money or FieldType.Formula or FieldType.Decimal && !v.F.Display.Contains("単価") && !v.F.Display.EndsWith("率")).ToList();
        if (!string.IsNullOrWhiteSpace(r.GroupBy))
        {
            var gh = r.Band(BandKind.GroupHeader);
            gh.Height = 30;
            gh.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = 0, Y = 8, W = body, H = 20, Text = "■ {Group}", Bold = true, FontSize = 10 });
            var gf = r.Band(BandKind.GroupFooter);
            gf.Height = 30;
            gf.Items.Add(new ReportItem { Kind = ReportItemKind.Line, X = 0, Y = 0, W = body, H = 2 });
            gf.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = 0, Y = 6, W = 80, H = 20, Text = "小計", Bold = true });
            gf.Items.Add(new ReportItem { Kind = ReportItemKind.Summary, X = 80, Y = 6, W = 120, H = 20, Func = AggregateFunc.Count, Format = "#,0 件" });
            foreach (var (f, fx, fw) in sums)
                gf.Items.Add(new ReportItem { Kind = ReportItemKind.Summary, X = fx, Y = 6, W = fw, H = 20, Field = f.Path, Func = AggregateFunc.Sum, Align = TextAlign.Right, Bold = true });
        }

        var rf = r.Band(BandKind.ReportFooter);
        rf.Height = 36;
        rf.Items.Add(new ReportItem { Kind = ReportItemKind.Line, X = 0, Y = 4, W = body, H = 2 });
        rf.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = 0, Y = 12, W = 80, H = 20, Text = "総合計", Bold = true });
        rf.Items.Add(new ReportItem { Kind = ReportItemKind.Summary, X = 80, Y = 12, W = 120, H = 20, Func = AggregateFunc.Count, Format = "#,0 件", Bold = true });
        foreach (var (f, fx, fw) in sums)
            rf.Items.Add(new ReportItem { Kind = ReportItemKind.Summary, X = fx, Y = 12, W = fw, H = 20, Field = f.Path, Func = AggregateFunc.Sum, Align = TextAlign.Right, Bold = true });

        var pf = r.Band(BandKind.PageFooter);
        pf.Height = 24;
        pf.Items.Add(new ReportItem { Kind = ReportItemKind.Label, X = 0, Y = 4, W = body, H = 18, Text = "{Page} / {Pages} ページ", Align = TextAlign.Center });
    }
}
