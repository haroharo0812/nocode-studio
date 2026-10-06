using System.Text.Json;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Bi;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.App.Designers;

/// <summary>
/// BI ダッシュボードの設計。グラフ部品を置き、項目をグラフへドラッグすると
/// 数値項目は「集計する項目(合計)」、それ以外は「分類(軸)」になる(Shift を押しながらだと「系列」)。
/// 設計中も実データで描くので、見たままの結果になる。
/// </summary>
internal sealed class DashboardDesignerView : DesignerBase
{
    private readonly DesignCanvas _canvas = new();
    private readonly PropertyGrid _props = NewPropertyGrid();
    private readonly FieldList _fields = new("項目");
    private readonly ComboBox _table = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly Dictionary<WidgetDef, BiResult> _cache = [];
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 350 };
    private string _savedName;
    private static string? _clipboard;

    public DashboardDef Def { get; private set; }
    public override string Title => "ダッシュボード: " + Def.Name;

    public DashboardDesignerView(AppDef app, DashboardDef def) : base(app)
    {
        Def = def;
        _savedName = def.Name;
        var tools = new Toolbox("グラフ部品", Enum.GetValues<WidgetKind>().Select(k => new Toolbox.Tool(k.ToString(), JpEnumConverter.Text(k), Glyph(k))));
        tools.ToolActivated += (_, k) => Drop(DesignCanvas.ToolFormat, k, NextFree());
        _fields.FieldActivated += (_, p) => Drop(DesignCanvas.FieldFormat, p, _canvas.Primary is WidgetDef w ? new Point(w.X + 4, w.Y + 4) : NextFree());
        foreach (var t in App.Tables) _table.Items.Add(t);
        _table.SelectedIndexChanged += (_, _) => { if (_table.SelectedItem is TableDef t) ShowFields(t.Key); };
        var fieldPanel = new Panel();
        _fields.Dock = DockStyle.Fill;
        fieldPanel.Controls.Add(_fields);
        fieldPanel.Controls.Add(_table);
        fieldPanel.Controls.Add(new Label { Text = "データ元テーブル", Dock = DockStyle.Top, Height = 20, Padding = new Padding(6, 4, 0, 0), ForeColor = Ui.TextSecondary });
        var left = Stack2(tools, fieldPanel, 210);

        _canvas.ItemsSource = () => Def.Widgets;
        _canvas.GetItemBounds = o => { var w = (WidgetDef)o; return new Rectangle(w.X, w.Y, w.W, w.H); };
        _canvas.SetItemBounds = (o, r) => { var w = (WidgetDef)o; (w.X, w.Y, w.W, w.H) = (r.X, r.Y, Math.Max(120, r.Width), Math.Max(80, r.Height)); };
        _canvas.DrawItem = (g, o, r) => { var w = (WidgetDef)o; ChartRenderer.Draw(g, r, w, Result(w)); };
        _canvas.SelectionChanged += (_, _) => ShowProps();
        _canvas.Changed += (_, _) => { _props.Refresh(); GrowToFit(); Commit(); };
        _canvas.DeleteRequested += (_, _) => DeleteSelected();
        _canvas.DropReceived += (_, e) =>
        {
            if (e.Data.GetData(DesignCanvas.ToolFormat) is string k) Drop(DesignCanvas.ToolFormat, k, e.Surface);
            else if (e.Data.GetData(DesignCanvas.FieldFormat) is string f) Drop(DesignCanvas.FieldFormat, f, e.Surface);
        };
        HookCommonKeys(_canvas);
        _props.PropertyValueChanged += (_, e) =>
        {
            if (_props.SelectedObject is WidgetDef w)
            {
                if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(WidgetDef.TableName)) { w.Dimension = w.Series = w.Measure = ""; w.Filters.Clear(); ShowFields(w.TableKey); }
                _cache.Remove(w);
            }
            if (e.ChangedItem?.Parent?.Value is FilterCond || _props.SelectedObject is WidgetDef) _cache.Clear();
            _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
            _refresh.Stop();
            _refresh.Start();
            Commit();
        };
        _refresh.Tick += (_, _) => { _refresh.Stop(); _canvas.Invalidate(); };

        var top = Ui.ToolStrip(
            Ui.Button("💾 保存", (_, _) => Save(), null, Keys.Control | Keys.S),
            Ui.Button("▶ 表示", (_, _) => Preview(), "保存して閲覧画面で開きます"),
            Ui.Button("⟳ 最新データで更新", (_, _) => { _cache.Clear(); _canvas.Invalidate(); }),
            new ToolStripSeparator(),
            Ui.Button("↶ 元に戻す", (_, _) => Undo(), null, Keys.Control | Keys.Z),
            Ui.Button("↷ やり直し", (_, _) => Redo(), null, Keys.Control | Keys.Y),
            new ToolStripSeparator(),
            AlignMenu(_canvas),
            Ui.Button("削除", (_, _) => DeleteSelected(), null, Keys.Delete));
        _props.Dock = DockStyle.Fill;
        Layout3(left, _canvas, _props, top);
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        _canvas.BackColor = Color.FromArgb(0xE9, 0xEC, 0xF1);
        var firstKey = Def.Widgets.FirstOrDefault()?.TableKey;
        _table.SelectedItem = App.Table(firstKey) ?? App.Tables.FirstOrDefault();
        ResetUndo();
        ShowProps();
    }

    public static string Glyph(WidgetKind k) => k switch
    {
        WidgetKind.Kpi => "123", WidgetKind.Column => "▥", WidgetKind.Bar => "☰", WidgetKind.Line => "∿", WidgetKind.Pie => "◔", _ => "▦",
    };

    private BiResult Result(WidgetDef w)
    {
        if (!_cache.TryGetValue(w, out var r)) _cache[w] = r = BiEngine.Run(AppServices.Db, App, w);
        return r;
    }

    private void ShowFields(string? tableKey)
    {
        var t = App.Table(tableKey);
        if (t != null && _table.SelectedItem != t) _table.SelectedItem = t;
        _fields.SetFields(t == null ? [] : FieldCatalog.Fields(App, t, 2));
        DesignContext.Set(App, tableKey, 2);
    }

    private void ShowProps()
    {
        if (_canvas.Selected.Count == 1 && _canvas.Selected[0] is WidgetDef w)
        {
            ShowFields(w.TableKey);
            _props.SelectedObject = w;
        }
        else if (_canvas.Selected.Count > 1) _props.SelectedObjects = _canvas.Selected.ToArray();
        else _props.SelectedObject = Def;
    }

    private Point NextFree()
    {
        var y = Def.Widgets.Count == 0 ? 16 : Def.Widgets.Max(w => w.Y + w.H) + 16;
        return new Point(16, y);
    }

    private void GrowToFit()
    {
        if (Def.Widgets.Count == 0) return;
        Def.Width = Math.Max(Def.Width, Def.Widgets.Max(w => w.X + w.W) + 16);
        Def.Height = Math.Max(Def.Height, Def.Widgets.Max(w => w.Y + w.H) + 16);
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
    }

    private TableDef? CurrentTable => _table.SelectedItem as TableDef;

    private void Drop(string format, string value, Point p)
    {
        var t = CurrentTable;
        if (t == null) { Ui.Info(FindForm(), "先に DB設計 でテーブルを作ってください。"); return; }
        if (format == DesignCanvas.ToolFormat && Enum.TryParse<WidgetKind>(value, out var kind))
        {
            var w = new WidgetDef { Kind = kind, X = p.X, Y = p.Y, TableKey = t.Key, Title = JpEnumConverter.Text(kind) };
            if (kind == WidgetKind.Kpi) { w.W = 240; w.H = 120; w.Title = $"{t} の件数"; }
            else
            {
                // 分類に向く項目(選択肢 → 参照 → 日付)を最初から入れておく
                var dim = t.Columns.FirstOrDefault(c => c.Type == FieldType.Choice) ?? t.Columns.FirstOrDefault(c => c.Type == FieldType.Lookup) ?? t.Columns.FirstOrDefault(c => c.Type is FieldType.Date or FieldType.DateTime);
                w.Dimension = dim?.Name ?? "";
                w.Title = dim == null ? $"{t} の件数" : $"{dim}別 件数";
                if (kind == WidgetKind.Pie) w.Sort = WidgetSort.ValueDesc;
                if (kind is WidgetKind.Table) { w.W = 320; }
            }
            Def.Widgets.Add(w);
            GrowToFit();
            _canvas.Select([w]);
            Commit();
            return;
        }
        if (format != DesignCanvas.FieldFormat) return;
        var f = FieldCatalog.Resolve(App, t, value);
        if (f == null) return;
        var target = _canvas.HitTest(p) as WidgetDef;
        if (target == null)
        {
            target = f.IsNumeric
                ? new WidgetDef { Kind = WidgetKind.Kpi, X = p.X, Y = p.Y, W = 240, H = 120, TableKey = t.Key, Func = AggregateFunc.Sum, Measure = f.Path, Title = f.Display + "の合計" }
                : new WidgetDef { Kind = WidgetKind.Column, X = p.X, Y = p.Y, TableKey = t.Key, Dimension = f.Path, Title = f.Display + "別 件数" };
            Def.Widgets.Add(target);
        }
        else
        {
            if (target.TableKey != t.Key) { target.TableKey = t.Key; target.Dimension = target.Series = target.Measure = ""; target.Filters.Clear(); target.Func = AggregateFunc.Count; }
            if (f.IsNumeric && f.Column != null)
            {
                target.Measure = f.Path;
                if (target.Func == AggregateFunc.Count) target.Func = AggregateFunc.Sum;
            }
            else if ((ModifierKeys & Keys.Shift) != 0 && target.Kind != WidgetKind.Kpi) target.Series = f.Path;
            else
            {
                target.Dimension = f.Path;
                if (target.Kind == WidgetKind.Kpi) target.Kind = WidgetKind.Column;
            }
            target.Title = AutoTitle(target);
        }
        _cache.Remove(target);
        GrowToFit();
        _canvas.Select([target]);
        Commit();
    }

    private string AutoTitle(WidgetDef w)
    {
        var t = App.Table(w.TableKey)!;
        var m = BiEngine.MeasureLabel(App, w);
        var d = string.IsNullOrEmpty(w.Dimension) ? "" : (FieldCatalog.Resolve(App, t, w.Dimension)?.Display ?? w.Dimension) + "別 ";
        var s = string.IsNullOrEmpty(w.Series) ? "" : (FieldCatalog.Resolve(App, t, w.Series)?.Display ?? w.Series) + "別 ";
        return d + s + m;
    }

    private void DeleteSelected()
    {
        foreach (WidgetDef w in _canvas.Selected) { Def.Widgets.Remove(w); _cache.Remove(w); }
        _canvas.ClearSelection();
        Commit();
    }

    protected override void Copy()
    {
        if (_canvas.Selected.Count > 0) _clipboard = JsonSerializer.Serialize(_canvas.Selected.Cast<WidgetDef>().ToList(), AppRepository.Json);
    }

    protected override void Paste()
    {
        if (_clipboard == null) return;
        var list = JsonSerializer.Deserialize<List<WidgetDef>>(_clipboard, AppRepository.Json)!;
        foreach (var w in list) { w.X += 24; w.Y += 24; }
        Def.Widgets.AddRange(list);
        GrowToFit();
        _canvas.Select(list);
        Commit();
    }

    private void Preview()
    {
        if (Dirty && !Save()) return;
        new Runtime.DashboardViewerForm(App, Def).Show(FindForm());
    }

    protected override bool DoSave()
    {
        if (string.IsNullOrWhiteSpace(Def.Name)) throw new ValidationException(["ダッシュボード名を入れてください"]);
        AppServices.Repo.SaveDesign(App.Id, DesignRecord.Dashboard, Def.Name, Def, _savedName);
        _savedName = Def.Name;
        return true;
    }

    protected override object UndoState => Def;

    protected override void RestoreUndo(string json)
    {
        Def = JsonSerializer.Deserialize<DashboardDef>(json, AppRepository.Json)!;
        _cache.Clear();
        _canvas.ClearSelection();
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        ShowProps();
    }

    public override void DropForShot(string format, string value, Point p) => Drop(format, value, p);

    public DesignCanvas Canvas => _canvas;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
