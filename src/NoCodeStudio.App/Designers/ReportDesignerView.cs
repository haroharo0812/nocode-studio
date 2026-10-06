using System.Text.Json;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.App.Designers;

/// <summary>
/// レポート(帳票)の設計。用紙をバンド(ヘッダー・明細・フッター…)に分け、部品や項目をドラッグして置く。
/// 明細へ項目を落とすと、ページヘッダーに見出しも自動で付く。フッターへ数値項目を落とすと合計になる。
/// バンドの下端をドラッグすると高さを変えられる。
/// </summary>
internal sealed class ReportDesignerView : DesignerBase
{
    private const int StripH = 18;
    private readonly DesignCanvas _canvas = new();
    private readonly PropertyGrid _props = NewPropertyGrid();
    private readonly FieldList _fields = new("項目");
    private string _savedName;
    private BandDef? _resizing;
    private int _resizeStartY, _resizeStartH;
    private static string? _clipboard;

    public ReportDef Def { get; private set; }
    public override string Title => "レポート: " + Def.Name;

    private static readonly Toolbox.Tool[] Tools =
    [
        new("Label", "ラベル", "A"), new("Field", "フィールド", "[ ]"), new("Summary", "集計(合計・件数)", "Σ"),
        new("Line", "線", "—"), new("Box", "枠", "□"), new("PageNo", "ページ番号", "#"), new("Date", "日付", "📅"),
    ];

    public ReportDesignerView(AppDef app, ReportDef def) : base(app)
    {
        Def = def;
        Def.Normalize();
        _savedName = def.Name;
        var tools = new Toolbox("ツールボックス", Tools);
        tools.ToolActivated += (_, k) => Drop(DesignCanvas.ToolFormat, k, new Point(0, BandTop(Def.Band(BandKind.Detail)) + 2));
        _fields.FieldActivated += (_, p) => Drop(DesignCanvas.FieldFormat, p, new Point(NextDetailX(), BandTop(Def.Band(BandKind.Detail)) + 2));
        var left = Stack2(tools, _fields, 230);

        _canvas.ItemsSource = () => Def.Bands.SelectMany(b => b.Items);
        _canvas.GetItemBounds = o => { var i = (ReportItem)o; var b = BandOf(i); return new Rectangle(i.X, BandTop(b) + i.Y, i.W, i.H); };
        _canvas.SetItemBounds = (o, r) => Place((ReportItem)o, r);
        _canvas.DrawItem = (g, o, r) => DrawItem(g, (ReportItem)o, r);
        _canvas.DrawBackground = DrawBands;
        _canvas.SelectionChanged += (_, _) => ShowProps();
        _canvas.Changed += (_, _) => { _props.Refresh(); Commit(); };
        _canvas.DeleteRequested += (_, _) => DeleteSelected();
        _canvas.DropReceived += (_, e) =>
        {
            if (e.Data.GetData(DesignCanvas.ToolFormat) is string k) Drop(DesignCanvas.ToolFormat, k, e.Surface);
            else if (e.Data.GetData(DesignCanvas.FieldFormat) is string f) Drop(DesignCanvas.FieldFormat, f, e.Surface);
        };
        _canvas.BackgroundMouseDown += (_, e) =>
        {
            foreach (var b in Def.Bands)
            {
                var bottom = BandTop(b) + b.Height;
                if (Math.Abs(e.Y - bottom) <= 4) { _resizing = b; _resizeStartY = e.Y; _resizeStartH = b.Height; e.Handled = true; return; }
                if (e.Y >= BandTop(b) - StripH && e.Y < BandTop(b)) { _canvas.ClearSelection(); _props.SelectedObject = b; e.Handled = true; return; }
            }
        };
        _canvas.SurfaceMouseMove += (_, e) =>
        {
            if (_resizing != null)
            {
                _resizing.Height = Math.Max(0, _canvas.Snap(_resizeStartH + e.Y - _resizeStartY));
                UpdateSurface();
            }
            else if (_canvas.Cursor == Cursors.Default || _canvas.Cursor == Cursors.HSplit)
                _canvas.Cursor = Def.Bands.Any(b => Math.Abs(e.Y - (BandTop(b) + b.Height)) <= 4) ? Cursors.HSplit : Cursors.Default;
        };
        _canvas.SurfaceMouseUp += (_, _) => { if (_resizing != null) { _resizing = null; _props.Refresh(); Commit(); } };
        HookCommonKeys(_canvas);

        _props.PropertyValueChanged += (_, e) =>
        {
            if (e.ChangedItem?.PropertyDescriptor?.Name is nameof(ReportDef.TableName)) RefreshFields();
            UpdateSurface();
            Commit();
        };

        var top = Ui.ToolStrip(
            Ui.Button("💾 保存", (_, _) => Save(), null, Keys.Control | Keys.S),
            Ui.Button("▶ プレビュー", (_, _) => Preview(), "保存して印刷プレビューを開きます"),
            new ToolStripSeparator(),
            Ui.Button("↶ 元に戻す", (_, _) => Undo(), null, Keys.Control | Keys.Z),
            Ui.Button("↷ やり直し", (_, _) => Redo(), null, Keys.Control | Keys.Y),
            new ToolStripSeparator(),
            AlignMenu(_canvas),
            Ui.Button("削除", (_, _) => DeleteSelected(), null, Keys.Delete),
            new ToolStripSeparator(),
            Ui.Button("一覧表を自動作成", (_, _) => AutoBuild(), "項目を選ぶだけで見出し・明細・合計を並べます"));
        _props.Dock = DockStyle.Fill;
        _canvas.GridSize = 4;
        Layout3(left, _canvas, _props, top);
        RefreshFields();
        UpdateSurface();
        ResetUndo();
        ShowProps();
    }

    private bool BandVisible(BandDef b) => b.Kind is not (BandKind.GroupHeader or BandKind.GroupFooter) || !string.IsNullOrWhiteSpace(Def.GroupBy) || b.Height > 0;

    /// <summary>バンドの内容領域の上端(見出し帯の下)。</summary>
    private int BandTop(BandDef band)
    {
        var y = 0;
        foreach (var b in Def.Bands)
        {
            y += StripH;
            if (b == band) return y;
            y += b.Height;
        }
        return y;
    }

    private BandDef BandOf(ReportItem i) => Def.Bands.First(b => b.Items.Contains(i));

    private void Place(ReportItem it, Rectangle r)
    {
        var cur = BandOf(it);
        var cy = r.Y + r.Height / 2;
        var target = Def.Bands.FirstOrDefault(b => cy >= BandTop(b) - StripH && cy < BandTop(b) + Math.Max(b.Height, 4)) ?? cur;
        if (target != cur) { cur.Items.Remove(it); target.Items.Add(it); }
        it.X = Math.Clamp(r.X, 0, Math.Max(0, Def.BodyWidth - 4));
        it.Y = Math.Max(0, r.Y - BandTop(target));
        it.W = Math.Min(r.Width, Def.BodyWidth - it.X);
        it.H = r.Height;
        if (it.Y + it.H > target.Height) target.Height = it.Y + it.H;
    }

    private void UpdateSurface()
    {
        _canvas.SurfaceSize = new Size(Def.BodyWidth, BandTop(Def.Bands[^1]) + Def.Bands[^1].Height + 2);
    }

    private void RefreshFields()
    {
        DesignContext.Set(App, Def.TableKey, 2);
        var t = App.Table(Def.TableKey);
        _fields.SetFields(t == null ? [] : FieldCatalog.Fields(App, t, 2));
        _fields.Title = t == null ? "項目(先にテーブルを選択)" : $"「{t}」の項目";
    }

    private void ShowProps()
    {
        if (_canvas.Selected.Count == 0) _props.SelectedObject = Def;
        else if (_canvas.Selected.Count == 1) _props.SelectedObject = _canvas.Selected[0];
        else _props.SelectedObjects = _canvas.Selected.ToArray();
    }

    private int NextDetailX()
    {
        var d = Def.Band(BandKind.Detail);
        return d.Items.Count == 0 ? 0 : Math.Min(Def.BodyWidth - 100, d.Items.Max(i => i.X + i.W) + 4);
    }

    private void Drop(string format, string value, Point p)
    {
        var band = Def.Bands.FirstOrDefault(b => p.Y >= BandTop(b) - StripH && p.Y < BandTop(b) + Math.Max(b.Height, 8)) ?? Def.Band(BandKind.Detail);
        var y = Math.Max(0, p.Y - BandTop(band));
        var added = new List<ReportItem>();
        if (format == DesignCanvas.FieldFormat)
        {
            var t = App.Table(Def.TableKey);
            var f = t == null ? null : FieldCatalog.Resolve(App, t, value);
            if (f == null) return;
            var align = f.IsNumeric ? TextAlign.Right : TextAlign.Left;
            var w = f.IsNumeric || f.IsDate ? 100 : 160;
            if (band.Kind is BandKind.GroupFooter or BandKind.ReportFooter or BandKind.PageFooter)
                added.Add(new ReportItem { Kind = ReportItemKind.Summary, Field = f.Path, X = p.X, Y = y, W = w, H = 20, Func = f.IsNumeric ? AggregateFunc.Sum : AggregateFunc.Count, Align = TextAlign.Right, Bold = true });
            else
            {
                added.Add(new ReportItem { Kind = ReportItemKind.Field, Field = f.Path, X = p.X, Y = y, W = w, H = 20, Align = align });
                if (band.Kind == BandKind.Detail)
                {
                    var ph = Def.Band(BandKind.PageHeader);
                    if (ph.Height < 24) ph.Height = 28;
                    var head = new ReportItem { Kind = ReportItemKind.Label, Text = ReportFactory.ShortName(f.Display), X = p.X, Y = 4, W = w, H = 20, Bold = true, Align = align, BackColor = "#E8EEF6" };
                    ph.Items.Add(head);
                }
            }
        }
        else
        {
            var it = new ReportItem { X = p.X, Y = y, W = 140, H = 20 };
            switch (value)
            {
                case "Label": it.Kind = ReportItemKind.Label; it.Text = "ラベル"; break;
                case "Field": it.Kind = ReportItemKind.Field; break;
                case "Summary": it.Kind = ReportItemKind.Summary; it.Func = AggregateFunc.Count; it.Format = "#,0 件"; it.Align = TextAlign.Right; break;
                case "Line": it.Kind = ReportItemKind.Line; it.W = Def.BodyWidth - p.X; it.H = 4; break;
                case "Box": it.Kind = ReportItemKind.Box; it.W = 200; it.H = 60; break;
                case "PageNo": it.Kind = ReportItemKind.Label; it.Text = "{Page} / {Pages}"; it.Align = TextAlign.Center; break;
                case "Date": it.Kind = ReportItemKind.Label; it.Text = "{Today}"; it.Align = TextAlign.Right; break;
                default: return;
            }
            added.Add(it);
        }
        foreach (var it in added)
        {
            it.W = Math.Min(it.W, Math.Max(20, Def.BodyWidth - it.X));
            if (!band.Items.Contains(it) && Def.Bands.All(b => !b.Items.Contains(it))) band.Items.Add(it);
            if (it.Y + it.H > band.Height) band.Height = it.Y + it.H + 2;
        }
        UpdateSurface();
        _canvas.Select(added);
        Commit();
    }

    private void DeleteSelected()
    {
        foreach (ReportItem i in _canvas.Selected) BandOf(i).Items.Remove(i);
        _canvas.ClearSelection();
        Commit();
    }

    protected override void Copy()
    {
        if (_canvas.Selected.Count > 0)
            _clipboard = JsonSerializer.Serialize(_canvas.Selected.Cast<ReportItem>().Select(i => (BandOf(i).Kind, i)).Select(x => new { Band = x.Kind, Item = x.i }).ToList(), AppRepository.Json);
    }

    private sealed record Clip(BandKind Band, ReportItem Item);

    protected override void Paste()
    {
        if (_clipboard == null) return;
        var list = JsonSerializer.Deserialize<List<Clip>>(_clipboard, AppRepository.Json)!;
        foreach (var c in list) { c.Item.X = Math.Min(c.Item.X + 8, Def.BodyWidth - c.Item.W); c.Item.Y += 4; Def.Band(c.Band).Items.Add(c.Item); }
        _canvas.Select(list.Select(c => c.Item));
        Commit();
    }

    private void AutoBuild()
    {
        var t = App.Table(Def.TableKey);
        if (t == null) { Ui.Info(FindForm(), "先に右のプロパティで「テーブル」を選んでください。"); return; }
        using var f = new Form { Text = "一覧表を自動作成", Size = new Size(420, 560), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false };
        var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        var fields = FieldCatalog.Fields(App, t, 2);
        foreach (var fi in fields) list.Items.Add(fi, fi.Column != null && fi.Owner == t && fi.Column.Type is not FieldType.LongText);
        list.DisplayMember = nameof(FieldInfo.Display);
        var ok = new Button { Text = "作成(今の部品は置き換え)", Dock = DockStyle.Bottom, Height = 34, DialogResult = DialogResult.OK };
        f.Controls.Add(list);
        f.Controls.Add(new Label { Text = "レポートに出す項目を選んでください(グループ化はプロパティの「グループ化する項目」)", Dock = DockStyle.Top, Height = 36, Padding = new Padding(6) });
        f.Controls.Add(ok);
        if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
        var paths = list.CheckedItems.Cast<FieldInfo>().Select(x => x.Path).ToList();
        if (paths.Count == 0) return;
        ReportFactory.Tabular(App, t, Def, paths, Def.Name);
        _canvas.ClearSelection();
        UpdateSurface();
        Commit();
    }

    private void Preview()
    {
        if (Dirty && !Save()) return;
        new Runtime.ReportPreviewForm(App, Def).Show(FindForm());
    }

    protected override bool DoSave()
    {
        if (string.IsNullOrWhiteSpace(Def.Name)) throw new ValidationException(["レポート名を入れてください"]);
        if (App.Table(Def.TableKey) == null) throw new ValidationException(["レポートのテーブルを選んでください(右のプロパティ)"]);
        AppServices.Repo.SaveDesign(App.Id, DesignRecord.Report, Def.Name, Def, _savedName);
        _savedName = Def.Name;
        return true;
    }

    protected override object UndoState => Def;

    protected override void RestoreUndo(string json)
    {
        Def = JsonSerializer.Deserialize<ReportDef>(json, AppRepository.Json)!;
        Def.Normalize();
        _canvas.ClearSelection();
        RefreshFields();
        UpdateSurface();
        ShowProps();
    }

    public override void DropForShot(string format, string value, Point p) => Drop(format, value, p);

    // ─────────── 描画 ───────────

    private void DrawBands(Graphics g, Point o)
    {
        using var strip = new SolidBrush(Color.FromArgb(0xE4, 0xE8, 0xEE));
        using var offBrush = new SolidBrush(Color.FromArgb(0xF4, 0xF5, 0xF7));
        using var f = new Font(Ui.FontName, 8f, FontStyle.Bold);
        using var dash = new Pen(Color.FromArgb(0xB8, 0xC0, 0xCC)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
        foreach (var b in Def.Bands)
        {
            var top = BandTop(b) + o.Y;
            var visible = BandVisible(b);
            g.FillRectangle(strip, o.X, top - StripH, Def.BodyWidth, StripH);
            var name = "▼ " + JpEnumConverter.Text(b.Kind) + (b.Kind is BandKind.GroupHeader or BandKind.GroupFooter && !string.IsNullOrWhiteSpace(Def.GroupBy) ? $"({DesignContext.PathDisplay(Def.GroupBy)})" : "")
                       + (visible ? "" : "  ※グループ化する項目を設定すると使えます") + (b.Height == 0 ? "  (高さ 0: 下端をドラッグで広げる)" : "");
            Ui.Text(g, name, f, new Rectangle(o.X + 4, top - StripH, Def.BodyWidth - 8, StripH), visible ? Ui.TextSecondary : Ui.TextMuted, TextFormatFlags.VerticalCenter);
            if (!visible) g.FillRectangle(offBrush, o.X, top, Def.BodyWidth, b.Height);
            g.DrawLine(dash, o.X, top + b.Height, o.X + Def.BodyWidth, top + b.Height);
        }
    }

    private static void DrawItem(Graphics g, ReportItem it, Rectangle r)
    {
        if (Ui.ParseColor(it.BackColor) is { } bc)
            using (var b = new SolidBrush(bc)) g.FillRectangle(b, r);
        using var font = new Font(Ui.FontName, it.FontSize > 0 ? it.FontSize : 9f, it.Bold ? FontStyle.Bold : FontStyle.Regular);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | it.Align switch { TextAlign.Center => TextFormatFlags.HorizontalCenter, TextAlign.Right => TextFormatFlags.Right, _ => TextFormatFlags.Left };
        switch (it.Kind)
        {
            case ReportItemKind.Label:
                Ui.Text(g, it.Text, font, r, Ui.TextPrimary, flags);
                break;
            case ReportItemKind.Field:
                using (var fb = new SolidBrush(Color.FromArgb(0xF2, 0xF7, 0xFE))) g.FillRectangle(fb, r);
                Ui.Text(g, "[" + (string.IsNullOrEmpty(it.Field) ? "項目未設定" : DesignContext.PathDisplay(it.Field)) + "]", font, r, string.IsNullOrEmpty(it.Field) ? Ui.Danger : Ui.AccentDark, flags);
                break;
            case ReportItemKind.Summary:
                using (var sb = new SolidBrush(Color.FromArgb(0xFD, 0xF5, 0xEC))) g.FillRectangle(sb, r);
                var what = it.Func == AggregateFunc.Count ? "件数" : $"{JpEnumConverter.Text(it.Func)}({DesignContext.PathDisplay(it.Field)})";
                Ui.Text(g, "Σ " + what, font, r, Color.FromArgb(0x9A, 0x4A, 0x00), flags);
                break;
            case ReportItemKind.Line:
                g.DrawLine(new Pen(Ui.TextPrimary, 1), r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
                break;
            case ReportItemKind.Box:
                g.DrawRectangle(new Pen(Ui.TextPrimary, 1), r.X, r.Y, r.Width - 1, r.Height - 1);
                break;
        }
        if (it.Border && it.Kind is not (ReportItemKind.Box or ReportItemKind.Line))
            g.DrawRectangle(Pens.Black, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    public DesignCanvas Canvas => _canvas;
}
