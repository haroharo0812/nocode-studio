using System.Drawing.Drawing2D;
using System.Text.Json;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Schema;

namespace NoCodeStudio.App.Designers;

/// <summary>
/// DB 設計。テーブルを箱で表し(ER 図)、ツールボックスから項目の型をテーブルへドラッグして列を足す。
/// 参照(リレーション)は線で結ぶ。保存時に DB との差分 DDL を見せてから反映する。
/// </summary>
internal sealed class DbDesignerView : DesignerBase
{
    private const int BoxW = 250, HeadH = 34, RowH = 20;
    private readonly DesignCanvas _canvas = new();
    private readonly PropertyGrid _props = NewPropertyGrid();
    private readonly Label _hint = new() { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(8), ForeColor = Ui.TextSecondary, BackColor = Color.FromArgb(0xF6, 0xF8, 0xFB) };
    private ColumnDef? _selCol;

    public override string Title => "DB設計";

    public DbDesignerView(AppDef app) : base(app)
    {
        var tools = new List<Toolbox.Tool> { new("table", "テーブル", "▦", "キャンバスの空いた所へドラッグすると新しいテーブル") };
        tools.AddRange(Enum.GetValues<FieldType>().Select(t => new Toolbox.Tool("field:" + t, JpEnumConverter.Text(t), Glyph(t), "テーブルの上へドラッグすると項目を追加")));
        var box = new Toolbox("ツールボックス", tools);
        box.ToolActivated += (_, key) =>
        {
            var target = _canvas.Primary as TableDef;
            var p = target == null ? NextFreePoint() : new Point(target.X + 10, target.Y + HeadH + 5);
            Drop(key, p);
        };
        var left = new Panel();
        _hint.Text = "型をテーブルにドラッグ → 項目を追加\n項目をクリック → 右で名前・型を変更\n「DBに反映」で SQL Server に作成";
        left.Controls.Add(box);
        box.Dock = DockStyle.Fill;
        left.Controls.Add(_hint);

        _canvas.ItemsSource = () => App.Tables;
        _canvas.GetItemBounds = o => BoxBounds((TableDef)o);
        _canvas.SetItemBounds = (o, r) => { var t = (TableDef)o; t.X = r.X; t.Y = r.Y; };
        _canvas.CanResize = _ => false;
        _canvas.DrawItem = (g, o, r) => DrawTable(g, (TableDef)o, r);
        _canvas.DrawBackground = DrawRelations;
        _canvas.ShowGrid = false;
        _canvas.SelectionChanged += (_, _) => { if (_canvas.Primary == null) _selCol = null; ShowProps(); };
        _canvas.ItemMouseDown += (_, e) =>
        {
            var t = (TableDef)e.Item;
            var row = (e.Surface.Y - t.Y - HeadH) / RowH - 1; // 先頭行は ID
            _selCol = e.Surface.Y > t.Y + HeadH && row >= 0 && row < t.Columns.Count ? t.Columns[row] : null;
            ShowProps();
            _canvas.Invalidate();
        };
        _canvas.Changed += (_, _) => { Commit(); ResizeSurface(); };
        _canvas.DeleteRequested += (_, _) => DeleteSelected();
        _canvas.DropReceived += (_, e) =>
        {
            if (e.Data.GetData(DesignCanvas.ToolFormat) is string key) Drop(key, e.Surface);
        };
        _canvas.ItemDoubleClick += (_, _) => _props.Focus();
        HookCommonKeys(_canvas);
        _canvas.ContextMenuStrip = BuildContextMenu();

        _props.PropertyValueChanged += (_, e) =>
        {
            // 表示名だけ入れた新しい項目は、英数字が含まれていれば物理名の候補にする
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(ColumnDef.DisplayName) && _selCol is { AppliedName: null } c && c.Name.StartsWith("Field"))
            {
                var t = OwnerOf(c)!;
                var s = SqlNames.Suggest(c.DisplayName, "Field", t.Columns.Where(x => x != c).Select(x => x.Name));
                if (!s.StartsWith("Field")) c.Name = s;
            }
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(TableDef.DisplayName) && _props.SelectedObject is TableDef { AppliedName: null } nt && nt.Name.StartsWith("Table"))
            {
                var s = SqlNames.Suggest(nt.DisplayName, "Table", App.Tables.Where(x => x != nt).Select(x => x.Name));
                if (!s.StartsWith("Table")) nt.Name = s;
            }
            _props.Refresh();
            _canvas.Invalidate();
            Commit();
        };

        var right = new Panel();
        _props.Dock = DockStyle.Fill;
        right.Controls.Add(_props);

        var top = Ui.ToolStrip(
            Ui.Button("💾 保存してDBに反映", (_, _) => Save(), "定義を保存し、SQL Server のテーブルを作成・変更します", Keys.Control | Keys.S),
            Ui.Button("SQLを確認", (_, _) => PreviewSql()),
            new ToolStripSeparator(),
            Ui.Button("↶ 元に戻す", (_, _) => Undo(), null, Keys.Control | Keys.Z),
            Ui.Button("↷ やり直し", (_, _) => Redo(), null, Keys.Control | Keys.Y),
            new ToolStripSeparator(),
            Ui.Button("項目を上へ", (_, _) => MoveColumn(-1)),
            Ui.Button("項目を下へ", (_, _) => MoveColumn(1)),
            Ui.Button("削除", (_, _) => DeleteSelected(), "選んだ項目(なければテーブル)を削除"),
            new ToolStripSeparator(),
            Ui.Button("自動整列", (_, _) => AutoArrange()),
            Ui.Button("変更履歴", (_, _) => ShowHistory()));
        Layout3(left, _canvas, right, top, 200, 320);
        DesignContext.Set(App, null, 0);
        ResizeSurface();
        ResetUndo();
        ShowProps();
    }

    private static string Glyph(FieldType t) => t switch
    {
        FieldType.Text => "Aa", FieldType.LongText => "¶", FieldType.Integer => "#", FieldType.Decimal => "0.0", FieldType.Money => "¥",
        FieldType.Date => "📅", FieldType.DateTime => "⏱", FieldType.YesNo => "☑", FieldType.Choice => "▾", FieldType.Lookup => "→", _ => "ƒx",
    };

    private static Rectangle BoxBounds(TableDef t) => new(t.X, t.Y, BoxW, HeadH + RowH * (t.Columns.Count + 1) + 8);

    private TableDef? OwnerOf(ColumnDef c) => App.Tables.FirstOrDefault(t => t.Columns.Contains(c));

    private void ResizeSurface()
    {
        var w = App.Tables.Count == 0 ? 0 : App.Tables.Max(t => BoxBounds(t).Right);
        var h = App.Tables.Count == 0 ? 0 : App.Tables.Max(t => BoxBounds(t).Bottom);
        _canvas.SurfaceSize = new Size(Math.Max(1200, w + 300), Math.Max(800, h + 300));
    }

    private Point NextFreePoint()
    {
        var x = 40;
        while (App.Tables.Any(t => Math.Abs(t.X - x) < BoxW && t.Y < 300)) x += BoxW + 60;
        return new Point(x, 40);
    }

    private void ShowProps()
    {
        _props.SelectedObject = (object?)_selCol ?? _canvas.Primary;
        _hint.Text = _selCol != null
            ? $"項目「{_selCol}」({JpEnumConverter.Text(_selCol.Type)})\n{(_selCol.AppliedName == null ? "未反映(新規)" : "反映済み: " + _selCol.AppliedName)}"
            : _canvas.Primary is TableDef t ? $"テーブル「{t}」 項目 {t.Columns.Count}\n{(t.AppliedName == null ? "未反映(新規)" : "反映済み: " + App.SchemaName + "." + t.AppliedName)}"
            : "型をテーブルにドラッグ → 項目を追加\n項目をクリック → 右で名前・型を変更\n「DBに反映」で SQL Server に作成";
    }

    // ─────────── 描画 ───────────

    private void DrawTable(Graphics g, TableDef t, Rectangle r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var sh = new SolidBrush(Color.FromArgb(25, 0, 0, 0))) g.FillRectangle(sh, r.X + 3, r.Y + 3, r.Width, r.Height);
        g.FillRectangle(Brushes.White, r);
        var head = new Rectangle(r.X, r.Y, r.Width, HeadH);
        using (var hb = new SolidBrush(t.AppliedName == null ? Color.FromArgb(0x4C, 0x8F, 0xE0) : Ui.Accent)) g.FillRectangle(hb, head);
        using (var hf = new Font(Ui.FontName, 10f, FontStyle.Bold))
            Ui.Text(g, t.ToString(), hf, new Rectangle(r.X + 8, r.Y + 2, r.Width - 16, 18), Color.White, TextFormatFlags.EndEllipsis);
        using var small = new Font(Ui.FontName, 7.5f);
        Ui.Text(g, t.Name + (t.AppliedName == null ? "  (未反映)" : t.AppliedName != t.Name ? $"  ({t.AppliedName} から改名)" : ""), small,
            new Rectangle(r.X + 8, r.Y + 18, r.Width - 16, 14), Color.FromArgb(0xDD, 0xE8, 0xF8), TextFormatFlags.EndEllipsis);
        using var f = new Font(Ui.FontName, 8.5f);
        var y = r.Y + HeadH + 2;
        Ui.Text(g, "🔑 ID", f, new Rectangle(r.X + 8, y, 120, RowH), Ui.TextMuted, TextFormatFlags.VerticalCenter);
        Ui.Text(g, "自動採番", small, new Rectangle(r.X + 8, y, r.Width - 16, RowH), Ui.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        y += RowH;
        foreach (var c in t.Columns)
        {
            var row = new Rectangle(r.X + 1, y, r.Width - 2, RowH);
            if (c == _selCol)
                using (var sb = new SolidBrush(Color.FromArgb(0xE3, 0xEE, 0xFB))) g.FillRectangle(sb, row);
            var name = c + (c.Required ? " *" : "");
            var color = c.AppliedName == null || c.AppliedSignature != SqlTypes.Signature(t, c) || c.AppliedName != c.Name ? Color.FromArgb(0xB0, 0x5A, 0x00) : Ui.TextPrimary;
            Ui.Text(g, Glyph(c.Type) + " " + name, f, new Rectangle(r.X + 8, y, 150, RowH), color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            var typeText = c.Type == FieldType.Lookup ? "→ " + (App.Table(c.RefTableKey)?.ToString() ?? "(未選択)") : JpEnumConverter.Text(c.Type);
            Ui.Text(g, typeText, small, new Rectangle(r.X + 150, y, r.Width - 158, RowH), Ui.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            y += RowH;
        }
        using var bp = new Pen(_canvas.Selected.Contains(t) ? Ui.Accent : Ui.Border);
        g.DrawRectangle(bp, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    private void DrawRelations(Graphics g, Point off)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(0x7A, 0x9C, 0xC6), 1.6f);
        foreach (var t in App.Tables)
            for (var i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                if (c.Type != FieldType.Lookup || App.Table(c.RefTableKey) is not { } rt) continue;
                var from = BoxBounds(t);
                var to = BoxBounds(rt);
                from.Offset(off);
                to.Offset(off);
                var fy = from.Y + HeadH + 2 + RowH * (i + 1) + RowH / 2;
                var ty = to.Y + HeadH / 2;
                var leftSide = to.X + to.Width / 2 < from.X + from.Width / 2;
                float fx = leftSide ? from.Left : from.Right;
                float tx = leftSide ? to.Right : to.Left;
                if (rt == t) { fx = from.Right; tx = from.Right; }
                var mid = rt == t ? from.Right + 30 : (fx + tx) / 2;
                using var path = new GraphicsPath();
                path.AddBezier(fx, fy, mid, fy, mid, ty, tx, ty);
                g.DrawPath(pen, path);
                // 多側(参照する側)に三叉、1 側に縦線
                var dir = leftSide ? -1 : 1;
                g.DrawLine(pen, fx, fy, fx + dir * 10, fy - 5);
                g.DrawLine(pen, fx, fy, fx + dir * 10, fy + 5);
                var tdir = leftSide ? 1 : -1;
                g.DrawLine(pen, tx + tdir * 6, ty - 5, tx + tdir * 6, ty + 5);
            }
    }

    // ─────────── 操作 ───────────

    private void Drop(string key, Point p)
    {
        if (key == "table")
        {
            var t = new TableDef
            {
                Name = SqlNames.Suggest("", "Table", App.Tables.Select(x => x.Name)), DisplayName = "新しいテーブル", X = p.X, Y = p.Y,
            };
            t.Columns.Add(new ColumnDef { Name = "Name", DisplayName = "名前", Type = FieldType.Text, Required = true });
            t.DisplayColumn = "Name";
            App.Tables.Add(t);
            _selCol = null;
            _canvas.Select([t]);
            Commit();
            ResizeSurface();
            return;
        }
        if (!key.StartsWith("field:") || !Enum.TryParse<FieldType>(key[6..], out var type)) return;
        var target = _canvas.HitTest(p) as TableDef;
        if (target == null)
        {
            Ui.Info(FindForm(), "項目はテーブルの箱の上にドロップしてください。");
            return;
        }
        var col = new ColumnDef
        {
            Name = SqlNames.Suggest("", "Field", target.Columns.Select(c => c.Name)),
            DisplayName = "新しい" + JpEnumConverter.Text(type), Type = type,
        };
        if (type == FieldType.Choice) col.Choices = "選択肢1\n選択肢2";
        if (type == FieldType.Formula)
        {
            var nums = target.Columns.Where(c => c.Type is FieldType.Integer or FieldType.Decimal or FieldType.Money).Take(2).ToList();
            col.Expression = nums.Count == 2 ? $"[{nums[0].DisplayName}] * [{nums[1].DisplayName}]" : nums.Count == 1 ? $"[{nums[0].DisplayName}] * 1" : "1";
        }
        if (type == FieldType.Lookup)
        {
            var refT = ChooseTable("参照先のテーブルを選んでください", target);
            if (refT == null) return;
            col.RefTableKey = refT.Key;
            col.Name = SqlNames.Suggest(refT.Name, "Field", target.Columns.Select(c => c.Name));
            col.DisplayName = refT.ToString();
        }
        // ドロップした行の位置に差し込む
        var row = (p.Y - target.Y - HeadH) / RowH - 1;
        var idx = row >= 0 && row < target.Columns.Count ? row + 1 : target.Columns.Count;
        target.Columns.Insert(idx, col);
        _selCol = col;
        _canvas.Select([target]);
        ShowProps();
        Commit();
        ResizeSurface();
    }

    private TableDef? ChooseTable(string title, TableDef? except = null)
    {
        using var f = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(320, 300), FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false };
        var lb = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        foreach (var t in App.Tables) lb.Items.Add(t);
        if (except != null && lb.Items.Count > 1) lb.SelectedIndex = App.Tables.FindIndex(t => t != except);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 32 };
        f.Controls.Add(lb);
        f.Controls.Add(ok);
        f.AcceptButton = ok;
        lb.DoubleClick += (_, _) => { f.DialogResult = DialogResult.OK; };
        return f.ShowDialog(FindForm()) == DialogResult.OK ? lb.SelectedItem as TableDef : null;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var m = new ContextMenuStrip();
        m.Opening += (_, e) =>
        {
            m.Items.Clear();
            if (_canvas.Primary is not TableDef t) { m.Items.Add("新しいテーブル", null, (_, _) => Drop("table", NextFreePoint())); return; }
            var refMenu = new ToolStripMenuItem("参照する項目を追加");
            foreach (var other in App.Tables)
            {
                var o = other;
                refMenu.DropDownItems.Add(o.ToString(), null, (_, _) =>
                {
                    t.Columns.Add(new ColumnDef { Name = SqlNames.Suggest(o.Name, "Field", t.Columns.Select(c => c.Name)), DisplayName = o.ToString(), Type = FieldType.Lookup, RefTableKey = o.Key });
                    Commit();
                    _canvas.Invalidate();
                });
            }
            m.Items.Add(refMenu);
            m.Items.Add("項目を追加(テキスト)", null, (_, _) => Drop("field:Text", new Point(t.X + 5, t.Y + BoxBounds(t).Height - 4)));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(_selCol != null ? $"項目「{_selCol}」を削除" : $"テーブル「{t}」を削除", null, (_, _) => DeleteSelected());
        };
        return m;
    }

    private void DeleteSelected()
    {
        if (_selCol != null && OwnerOf(_selCol) is { } owner)
        {
            if (App.Tables.Any(t => t.Columns.Any(c => c.Type == FieldType.Formula && c.Expression.Contains(_selCol.DisplayName))) &&
                !Ui.Confirm(FindForm(), $"「{_selCol}」は計算式で使われている可能性があります。削除しますか?")) return;
            owner.Columns.Remove(_selCol);
            _selCol = null;
        }
        else if (_canvas.Selected.Count > 0)
        {
            var ts = _canvas.Selected.Cast<TableDef>().ToList();
            var referenced = App.Tables.Where(o => !ts.Contains(o)).SelectMany(o => o.Columns.Where(c => c.Type == FieldType.Lookup && ts.Any(t => t.Key == c.RefTableKey)).Select(c => $"「{o}」の「{c}」")).ToList();
            if (referenced.Count > 0) { Ui.Info(FindForm(), "次の項目から参照されているため削除できません。先に参照を外してください。\n" + string.Join("\n", referenced)); return; }
            if (!Ui.Confirm(FindForm(), $"テーブル {string.Join("、", ts)} を削除します。DB に反映するとデータも消えます。よろしいですか?")) return;
            foreach (var t in ts) App.Tables.Remove(t);
            _canvas.ClearSelection();
        }
        else return;
        ShowProps();
        Commit();
        _canvas.Invalidate();
    }

    private void MoveColumn(int d)
    {
        if (_selCol == null || OwnerOf(_selCol) is not { } t) return;
        var i = t.Columns.IndexOf(_selCol);
        var j = i + d;
        if (j < 0 || j >= t.Columns.Count) return;
        (t.Columns[i], t.Columns[j]) = (t.Columns[j], t.Columns[i]);
        Commit();
        _canvas.Invalidate();
    }

    private void AutoArrange()
    {
        // 参照される側を左に置く(参照の深さで列を分ける)
        int Depth(TableDef t, HashSet<TableDef> seen)
        {
            if (!seen.Add(t)) return 0;
            var refs = t.Columns.Where(c => c.Type == FieldType.Lookup).Select(c => App.Table(c.RefTableKey)).Where(x => x != null && x != t).ToList();
            return refs.Count == 0 ? 0 : 1 + refs.Max(r => Depth(r!, [.. seen]));
        }
        var groups = App.Tables.GroupBy(t => Depth(t, [])).OrderBy(g => g.Key);
        foreach (var g in groups)
        {
            var y = 40;
            foreach (var t in g)
            {
                t.X = 40 + g.Key * (BoxW + 90);
                t.Y = y;
                y += BoxBounds(t).Height + 40;
            }
        }
        Commit();
        ResizeSurface();
        _canvas.Invalidate();
    }

    // ─────────── 保存 ───────────

    private void PreviewSql()
    {
        var plan = AppServices.Repo.PlanDdl(App);
        using var dlg = new DdlPreviewDialog(plan, false);
        dlg.ShowDialog(FindForm());
    }

    protected override bool DoSave()
    {
        var plan = AppServices.Repo.PlanDdl(App);
        if (plan.Errors.Count > 0)
        {
            using var err = new DdlPreviewDialog(plan, false);
            err.ShowDialog(FindForm());
            return false;
        }
        if (plan.Steps.Count == 0)
        {
            AppServices.Repo.SaveTables(App);
            _canvas.Invalidate();
            return true;
        }
        using var dlg = new DdlPreviewDialog(plan, true);
        var r = dlg.ShowDialog(FindForm());
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Ignore)
        {
            AppServices.Repo.SaveTables(App);
            return true;
        }
        AppServices.Repo.ApplyDdl(App, plan);
        ResetUndo();
        _canvas.Invalidate();
        ShowProps();
        return true;
    }

    private void ShowHistory()
    {
        using var f = new Form { Text = "DB への反映履歴", Size = new Size(900, 500), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, DataSource = AppServices.Repo.DdlHistory(App.Id), AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, RowHeadersVisible = false };
        f.Controls.Add(grid);
        f.ShowDialog(FindForm());
    }

    protected override object UndoState => App.Tables;

    protected override void RestoreUndo(string json)
    {
        App.Tables = JsonSerializer.Deserialize<List<TableDef>>(json, AppRepository.Json)!;
        _selCol = null;
        _canvas.ClearSelection();
        ResizeSurface();
        _canvas.Invalidate();
    }

    public override void DropForShot(string format, string value, Point p) => _canvas.SimulateDrop(p, format, value);

    /// <summary>自動撮影用: テーブルと項目を選んだ状態にする。</summary>
    public void SelectForShot(string table, string? column)
    {
        var t = App.TableByName(table);
        if (t == null) return;
        _canvas.Select([t]);
        _selCol = column == null ? null : t.Column(column);
        ShowProps();
    }

    public DesignCanvas Canvas => _canvas;
}

/// <summary>反映する SQL の確認。破壊的な変更(列の削除・型変更・表の削除)は赤で示す。</summary>
internal sealed class DdlPreviewDialog : Form
{
    public DdlPreviewDialog(DdlPlan plan, bool canApply)
    {
        Text = plan.Errors.Count > 0 ? "定義に誤りがあります" : "DB への反映内容";
        Size = new Size(860, 560);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        var list = new ListView { Dock = DockStyle.Top, Height = 220, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        list.Columns.Add("", 26);
        list.Columns.Add(plan.Errors.Count > 0 ? "直してください" : "実行する内容", 780);
        if (plan.Errors.Count > 0)
            foreach (var e in plan.Errors) list.Items.Add(new ListViewItem(["✖", e]) { ForeColor = Ui.Danger });
        else if (plan.Steps.Count == 0) list.Items.Add(new ListViewItem(["✓", "DB は定義どおりです。反映する変更はありません。"]));
        else
            foreach (var s in plan.Steps)
                list.Items.Add(new ListViewItem([s.Destructive ? "⚠" : "", s.Description]) { ForeColor = s.Destructive ? Ui.Danger : Ui.TextPrimary });
        var sql = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f), Text = plan.Script.Replace("\r\n", "\n").Replace("\n", "\r\n"), BackColor = Color.White };
        Shown += (_, _) => { sql.SelectionStart = 0; sql.SelectionLength = 0; list.Focus(); };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var close = new Button { Text = canApply ? "キャンセル" : "閉じる", DialogResult = DialogResult.Cancel, Width = 100, Height = 30 };
        bottom.Controls.Add(close);
        if (canApply)
        {
            var apply = new Button { Text = "DBに反映して保存", DialogResult = DialogResult.OK, Width = 150, Height = 30, BackColor = Ui.Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var only = new Button { Text = "定義だけ保存", DialogResult = DialogResult.Ignore, Width = 120, Height = 30 };
            bottom.Controls.Add(apply);
            bottom.Controls.Add(only);
            AcceptButton = apply;
            if (plan.HasDestructive)
                bottom.Controls.Add(new Label { Text = "⚠ 赤い行はデータが消える・変わる可能性があります", AutoSize = true, ForeColor = Ui.Danger, Padding = new Padding(0, 8, 12, 0) });
        }
        CancelButton = close;
        Controls.Add(sql);
        Controls.Add(new Label { Text = "実行される SQL", Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 0, 0), ForeColor = Ui.TextSecondary });
        Controls.Add(list);
        Controls.Add(bottom);
    }
}
