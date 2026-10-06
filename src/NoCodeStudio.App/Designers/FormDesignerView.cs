using System.Text.Json;
using System.Windows.Forms.VisualStyles;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.App.Designers;

/// <summary>
/// 画面の設計。部品をツールボックスから、または項目一覧から(ラベル+入力欄のセットで)ドラッグして置く。
/// 入力欄の上に項目をドロップすると、その欄の読み書き先を差し替える。
/// </summary>
internal sealed class FormDesignerView : DesignerBase
{
    private readonly DesignCanvas _canvas = new();
    private readonly PropertyGrid _props = NewPropertyGrid();
    private readonly FieldList _fields = new("項目(ドラッグで配置)");
    private string _savedName;
    private bool _resizingForm;
    private static string? _clipboard;

    public FormDef Def { get; private set; }
    public override string Title => "画面: " + Def.Name;

    public FormDesignerView(AppDef app, FormDef def) : base(app)
    {
        Def = def;
        _savedName = def.Name;
        var tools = new Toolbox("ツールボックス", Enum.GetValues<ControlKind>().Select(k => new Toolbox.Tool(k.ToString(), JpEnumConverter.Text(k), Glyph(k))));
        tools.ToolActivated += (_, key) => Drop(DesignCanvas.ToolFormat, key, new Point(24, Def.Controls.Count == 0 ? 24 : Def.Controls.Max(c => c.Y + c.H) + 12));
        _fields.FieldActivated += (_, path) => Drop(DesignCanvas.FieldFormat, path, new Point(24, Def.Controls.Count == 0 ? 24 : Def.Controls.Max(c => c.Y + c.H) + 12));
        var left = Stack2(tools, _fields, 330);

        _canvas.ItemsSource = () => Def.Controls;
        _canvas.GetItemBounds = o => { var c = (ControlDef)o; return new Rectangle(c.X, c.Y, c.W, c.H); };
        _canvas.SetItemBounds = (o, r) => { var c = (ControlDef)o; (c.X, c.Y, c.W, c.H) = (r.X, r.Y, r.Width, r.Height); };
        _canvas.DrawItem = (g, o, r) => DrawControl(g, (ControlDef)o, r, App, Def);
        _canvas.DrawOverlay = (g, o) =>
        {
            // 右下の三角をドラッグすると画面の大きさを変えられる
            var s = _canvas.SurfaceSize;
            g.FillPolygon(new SolidBrush(Ui.Accent), new[] { new Point(o.X + s.Width, o.Y + s.Height - 12), new Point(o.X + s.Width, o.Y + s.Height), new Point(o.X + s.Width - 12, o.Y + s.Height) });
        };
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
            var s = _canvas.SurfaceSize;
            if (Math.Abs(e.X - s.Width) < 14 && Math.Abs(e.Y - s.Height) < 14) { _resizingForm = true; e.Handled = true; }
        };
        _canvas.SurfaceMouseMove += (_, e) =>
        {
            if (!_resizingForm) return;
            Def.Width = Math.Max(200, _canvas.Snap(e.X));
            Def.Height = Math.Max(120, _canvas.Snap(e.Y));
            _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        };
        _canvas.SurfaceMouseUp += (_, _) => { if (_resizingForm) { _resizingForm = false; _props.Refresh(); Commit(); } };
        HookCommonKeys(_canvas);

        _props.PropertyValueChanged += (_, e) =>
        {
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(FormDef.TableName)) RefreshFields();
            _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
            _canvas.Invalidate();
            Commit();
        };

        var top = Ui.ToolStrip(
            Ui.Button("💾 保存", (_, _) => Save(), null, Keys.Control | Keys.S),
            Ui.Button("▶ プレビュー", (_, _) => Preview(), "保存してから実行画面で開きます"),
            new ToolStripSeparator(),
            Ui.Button("↶ 元に戻す", (_, _) => Undo(), null, Keys.Control | Keys.Z),
            Ui.Button("↷ やり直し", (_, _) => Redo(), null, Keys.Control | Keys.Y),
            new ToolStripSeparator(),
            AlignMenu(_canvas),
            Ui.Button("前面へ", (_, _) => ZOrder(true)),
            Ui.Button("背面へ", (_, _) => ZOrder(false)),
            Ui.Button("削除", (_, _) => DeleteSelected(), null, Keys.Delete),
            new ToolStripSeparator(),
            Ui.Button("全項目を自動配置", (_, _) => AutoLayout(), "今の部品を消して、テーブルの全項目を並べ直します"));
        _props.Dock = DockStyle.Fill;
        Layout3(left, _canvas, _props, top);
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        RefreshFields();
        ResetUndo();
        ShowProps();
    }

    private void RefreshFields()
    {
        DesignContext.Set(App, Def.TableKey, 0);
        var t = App.Table(Def.TableKey);
        _fields.SetFields(t == null ? [] : FieldCatalog.Fields(App, t, 0, false));
        _fields.Title = t == null ? "項目(先にテーブルを選択)" : $"「{t}」の項目";
    }

    private void ShowProps()
    {
        if (_canvas.Selected.Count == 0) _props.SelectedObject = Def;
        else if (_canvas.Selected.Count == 1) _props.SelectedObject = _canvas.Selected[0];
        else _props.SelectedObjects = _canvas.Selected.ToArray();
    }

    public static string Glyph(ControlKind k) => k switch
    {
        ControlKind.Label => "A", ControlKind.TextBox => "ab", ControlKind.MultiLineText => "¶", ControlKind.Number => "#", ControlKind.DatePicker => "📅",
        ControlKind.CheckBox => "☑", ControlKind.DropDown => "▾", ControlKind.Button => "▭", ControlKind.SubGrid => "▦", ControlKind.GroupBox => "□", _ => "—",
    };

    private void Drop(string format, string value, Point p)
    {
        var added = new List<ControlDef>();
        if (format == DesignCanvas.FieldFormat)
        {
            var t = App.Table(Def.TableKey);
            var col = t?.Column(value);
            if (t == null || col == null) return;
            // 入力欄の上なら読み書き先の差し替え
            if (_canvas.HitTest(p) is ControlDef target && target.Kind is not (ControlKind.Label or ControlKind.Button or ControlKind.SubGrid or ControlKind.GroupBox or ControlKind.Line))
            {
                target.Field = col.Name;
                _canvas.Select([target]);
                Commit();
                return;
            }
            added = FormFactory.FieldPair(col, p.X, p.Y);
        }
        else if (Enum.TryParse<ControlKind>(value, out var kind))
        {
            var c = new ControlDef { Kind = kind, X = p.X, Y = p.Y };
            switch (kind)
            {
                case ControlKind.Label: c.Text = "ラベル"; c.W = 120; c.H = 20; break;
                case ControlKind.MultiLineText: c.W = 320; c.H = 64; break;
                case ControlKind.Number or ControlKind.DatePicker: c.W = 136; break;
                case ControlKind.CheckBox: c.Text = "チェック"; c.W = 140; break;
                case ControlKind.Button: c.Text = "保存"; c.W = 96; c.H = 30; break;
                case ControlKind.SubGrid:
                    c.W = 520; c.H = 160;
                    var child = App.Tables.FirstOrDefault(x => x.Columns.Any(col => col.Type == FieldType.Lookup && col.RefTableKey == Def.TableKey));
                    c.ChildTableKey = child?.Key ?? "";
                    break;
                case ControlKind.GroupBox: c.Text = "グループ"; c.W = 320; c.H = 160; break;
                case ControlKind.Line: c.W = 320; c.H = 8; break;
            }
            added.Add(c);
        }
        if (added.Count == 0) return;
        if (added[0].Kind == ControlKind.GroupBox) Def.Controls.InsertRange(0, added); else Def.Controls.AddRange(added);
        GrowToFit(added);
        _canvas.Select(added.Where(a => a.Kind != ControlKind.Label || added.Count == 1).Cast<object>());
        Commit();
    }

    private void GrowToFit(IEnumerable<ControlDef> cs)
    {
        foreach (var c in cs)
        {
            Def.Width = Math.Max(Def.Width, c.X + c.W + 16);
            Def.Height = Math.Max(Def.Height, c.Y + c.H + 16);
        }
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
    }

    private void DeleteSelected()
    {
        if (_canvas.Selected.Count == 0) return;
        foreach (ControlDef c in _canvas.Selected) Def.Controls.Remove(c);
        _canvas.ClearSelection();
        Commit();
    }

    private void ZOrder(bool front)
    {
        var sel = _canvas.Selected.Cast<ControlDef>().ToList();
        if (sel.Count == 0) return;
        foreach (var c in sel) Def.Controls.Remove(c);
        if (front) Def.Controls.AddRange(sel); else Def.Controls.InsertRange(0, sel);
        Commit();
        _canvas.Invalidate();
    }

    protected override void Copy()
    {
        if (_canvas.Selected.Count > 0) _clipboard = JsonSerializer.Serialize(_canvas.Selected.Cast<ControlDef>().ToList(), AppRepository.Json);
    }

    protected override void Paste()
    {
        if (_clipboard == null) return;
        var list = JsonSerializer.Deserialize<List<ControlDef>>(_clipboard, AppRepository.Json)!;
        foreach (var c in list) { c.X += 16; c.Y += 16; }
        Def.Controls.AddRange(list);
        GrowToFit(list);
        _canvas.Select(list);
        _clipboard = JsonSerializer.Serialize(list, AppRepository.Json);
        Commit();
    }

    private void AutoLayout()
    {
        var t = App.Table(Def.TableKey);
        if (t == null) { Ui.Info(FindForm(), "先に右のプロパティで「テーブル」を選んでください。"); return; }
        if (Def.Controls.Count > 0 && !Ui.Confirm(FindForm(), "今の部品をすべて置き換えます。よろしいですか?(元に戻すで戻せます)")) return;
        var forms = AppServices.Repo.ListDesigns(App.Id, DesignRecord.Form).Select(d => (d.Name, Def: AppServices.Repo.LoadDesign<FormDef>(App.Id, DesignRecord.Form, d.Name))).ToList();
        FormFactory.AutoLayout(App, t, Def, child => forms.FirstOrDefault(f => f.Def?.TableKey == child.Key).Name);
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        _canvas.ClearSelection();
        Commit();
    }

    private void Preview()
    {
        if (Dirty && !Save()) return;
        new Runtime.RuntimeFormWindow(App, Def).Show(FindForm());
    }

    protected override bool DoSave()
    {
        if (string.IsNullOrWhiteSpace(Def.Name)) throw new ValidationException(["画面名を入れてください"]);
        if (App.Table(Def.TableKey) == null) throw new ValidationException(["画面のテーブルを選んでください(右のプロパティ)"]);
        AppServices.Repo.SaveDesign(App.Id, DesignRecord.Form, Def.Name, Def, _savedName);
        _savedName = Def.Name;
        return true;
    }

    protected override object UndoState => Def;

    protected override void RestoreUndo(string json)
    {
        Def = JsonSerializer.Deserialize<FormDef>(json, AppRepository.Json)!;
        _canvas.ClearSelection();
        _canvas.SurfaceSize = new Size(Def.Width, Def.Height);
        RefreshFields();
        ShowProps();
    }

    public override void DropForShot(string format, string value, Point p) => Drop(format, value, p);

    public DesignCanvas Canvas => _canvas;

    // ─────────── 部品の見た目(設計時) ───────────

    internal static void DrawControl(Graphics g, ControlDef c, Rectangle r, AppDef app, FormDef form)
    {
        var size = c.FontSize > 0 ? c.FontSize : 9f;
        using var font = new Font(Ui.FontName, size, c.Bold ? FontStyle.Bold : FontStyle.Regular);
        var fore = Ui.ParseColor(c.ForeColor) ?? Ui.TextPrimary;
        var back = Ui.ParseColor(c.BackColor);
        var table = app.Table(form.TableKey);
        var col = table?.Column(c.Field);
        var bound = string.IsNullOrEmpty(c.Field) ? "(項目未設定)" : col?.ToString() ?? $"(項目 {c.Field} がありません)";
        var boundColor = col == null ? Ui.Danger : Ui.TextMuted;
        if (back is { } bc && c.Kind is not ControlKind.Button)
            using (var bb = new SolidBrush(bc)) g.FillRectangle(bb, r);
        switch (c.Kind)
        {
            case ControlKind.Label:
                Ui.Text(g, c.Text, font, r, fore, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                break;
            case ControlKind.TextBox or ControlKind.MultiLineText or ControlKind.Number or ControlKind.DatePicker or ControlKind.DropDown:
            {
                g.FillRectangle(c.ReadOnly ? new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF6)) : Brushes.White, r);
                g.DrawRectangle(new Pen(Color.FromArgb(0xA8, 0xB0, 0xBC)), r.X, r.Y, r.Width - 1, r.Height - 1);
                var inner = new Rectangle(r.X + 4, r.Y, r.Width - 8 - (c.Kind is ControlKind.DropDown or ControlKind.DatePicker ? 18 : 0), c.Kind == ControlKind.MultiLineText ? 22 : r.Height);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (c.Kind == ControlKind.Number ? TextFormatFlags.Right : TextFormatFlags.Left);
                Ui.Text(g, "[" + bound + "]", font, inner, boundColor, flags);
                if (c.Kind is ControlKind.DropDown or ControlKind.DatePicker)
                    Ui.Text(g, c.Kind == ControlKind.DropDown ? "▾" : "📅", font, new Rectangle(r.Right - 20, r.Y, 18, r.Height), Ui.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                break;
            }
            case ControlKind.CheckBox:
                CheckBoxRenderer.DrawCheckBox(g, new Point(r.X, r.Y + (r.Height - 13) / 2), CheckBoxState.UncheckedNormal);
                Ui.Text(g, string.IsNullOrEmpty(c.Text) ? bound : c.Text, font, new Rectangle(r.X + 18, r.Y, r.Width - 18, r.Height), string.IsNullOrEmpty(c.Field) ? Ui.Danger : fore, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                break;
            case ControlKind.Button:
                // 部品付属の文字描画は平行移動を無視するので、枠だけ描いて文字は自前で描く
                ButtonRenderer.DrawButton(g, r, PushButtonState.Normal);
                Ui.Text(g, c.Text, font, r, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                using (var small = new Font(Ui.FontName, 7f))
                    Ui.Text(g, JpEnumConverter.Text(c.Action), small, new Rectangle(r.X, r.Bottom - 11, r.Width - 3, 10), Ui.TextMuted, TextFormatFlags.Right);
                break;
            case ControlKind.SubGrid:
            {
                g.FillRectangle(Brushes.White, r);
                g.DrawRectangle(new Pen(Color.FromArgb(0xA8, 0xB0, 0xBC)), r.X, r.Y, r.Width - 1, r.Height - 1);
                var child = app.Table(c.ChildTableKey);
                var head = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, 22);
                g.FillRectangle(new SolidBrush(Color.FromArgb(0xF0, 0xF3, 0xF7)), head);
                if (child == null)
                {
                    Ui.Text(g, "明細一覧: 子テーブルを選んでください", font, r, Ui.Danger, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    break;
                }
                var cols = child.Columns.Where(x => x.RefTableKey != form.TableKey).Take(6).ToList();
                var w = Math.Max(1, (r.Width - 2) / Math.Max(1, cols.Count));
                for (var i = 0; i < cols.Count; i++)
                    Ui.Text(g, cols[i].ToString(), font, new Rectangle(head.X + i * w + 4, head.Y, w - 6, head.Height), Ui.TextSecondary, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                using var lp = new Pen(Color.FromArgb(0xEC, 0xEE, 0xF2));
                for (var y = head.Bottom + 22; y < r.Bottom; y += 22) g.DrawLine(lp, r.X + 1, y, r.Right - 2, y);
                Ui.Text(g, $"{child} の明細 (追加・開く・削除)", font, new Rectangle(r.X, r.Bottom - 22, r.Width - 6, 20), Ui.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                break;
            }
            case ControlKind.GroupBox:
                GroupBoxRenderer.DrawGroupBox(g, r, GroupBoxState.Normal);
                var tw = TextRenderer.MeasureText(c.Text, font).Width;
                g.FillRectangle(Brushes.White, r.X + 6, r.Y, tw + 4, font.Height);
                Ui.Text(g, c.Text, font, new Rectangle(r.X + 8, r.Y - 2, tw + 4, font.Height + 2), fore, TextFormatFlags.NoPadding);
                break;
            case ControlKind.Line:
                g.DrawLine(new Pen(Ui.Border, 1), r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
                break;
        }
    }
}
