using System.Data;
using System.Globalization;

namespace NoCodeStudio.App.Runtime;

/// <summary>
/// 設計した画面を実際に動かすウィンドウ。左に一覧、右に設計どおりの入力欄。
/// 新規・保存・削除・前後移動は上のボタンと、画面に置いたボタンのどちらでもできる。
/// </summary>
internal sealed class RuntimeFormWindow : Form
{
    private readonly AppDef _app;
    private readonly FormDef _def;
    private readonly TableDef _table;
    private readonly Dictionary<string, Control> _inputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(ControlDef Def, DataGridView Grid, TableDef Child, ColumnDef Fk, Label Note)> _subGrids = [];
    private readonly DataGridView _list = new();
    private readonly ToolStripTextBox _search = new() { Width = 180 };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _pos = new();
    private readonly Dictionary<string, object?> _preset;
    private readonly bool _single;
    private int? _id;
    private bool _dirty;
    private bool _loading;

    /// <summary>レコードが保存・削除されたとき(明細一覧の更新用)。</summary>
    public event EventHandler? DataChanged;

    public RuntimeFormWindow(AppDef app, FormDef def, int? id = null, Dictionary<string, object?>? preset = null, bool single = false)
    {
        _app = app;
        _def = def;
        _table = app.Table(def.TableKey) ?? throw new InvalidOperationException($"画面「{def.Name}」のテーブルがありません");
        _preset = preset ?? [];
        _single = single;
        Text = $"{def.Name} - {app.Name}";
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Ui.FontName, 9f);
        KeyPreview = true;
        _search.TextBox.PlaceholderText = "検索(部分一致)";
        BackColor = Color.White;

        var ts = Ui.ToolStrip(
            Ui.Button("＋ 新規", (_, _) => New(), null, Keys.Control | Keys.N),
            Ui.Button("💾 保存", (_, _) => SaveRecord(), null, Keys.Control | Keys.S),
            Ui.Button("🗑 削除", (_, _) => DeleteRecord()),
            new ToolStripSeparator(),
            Ui.Button("◀ 前", (_, _) => Move(-1)),
            Ui.Button("次 ▶", (_, _) => Move(1)),
            new ToolStripSeparator(),
            _search,
            Ui.Button("⟳", (_, _) => ReloadList(), "一覧を読み直す"));
        var ss = new StatusStrip();
        ss.Items.Add(_status);
        ss.Items.Add(_pos);

        BuildControls();
        var bodyW = _def.Width + 24;
        if (!_single)
        {
            _list.Dock = DockStyle.Left;
            _list.Width = 340;
            _list.ReadOnly = true;
            _list.AllowUserToAddRows = false;
            _list.AllowUserToDeleteRows = false;
            _list.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _list.MultiSelect = false;
            _list.RowHeadersVisible = false;
            _list.BackgroundColor = Color.White;
            _list.BorderStyle = BorderStyle.None;
            _list.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _list.SelectionChanged += (_, _) =>
            {
                if (_loading || _list.CurrentRow?.DataBoundItem is not DataRowView rv) return;
                var id = (int)rv["Id"];
                if (id == _id) return;
                if (!ConfirmLeave()) { SelectListRow(_id); return; }
                LoadRecord(id);
            };
            Ui.DoubleBuffer(_list);
            _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ReloadList(); };
        }
        Controls.Add(_body);
        if (!_single)
        {
            Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 4, BackColor = Ui.Border });
            Controls.Add(_list);
        }
        Controls.Add(ts);
        Controls.Add(ss);
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(screen.Width - 80, bodyW + (_single ? 0 : 344)), Math.Min(screen.Height - 80, _def.Height + 24 + 56));
        MinimumSize = new Size(480, 300);

        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { SaveRecord(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.N) { New(); e.Handled = true; }
        };
        FormClosing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };

        if (!_single) ReloadList();
        if (id != null) { LoadRecord(id.Value); SelectListRow(id); }
        else if (_single || _list.Rows.Count == 0) New();
        else LoadRecord((int)((DataRowView)_list.Rows[0].DataBoundItem!)["Id"]);
    }

    private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 300 };

    // ─────────── 部品の生成 ───────────

    private void BuildControls()
    {
        _body.Controls.Clear();
        var canvas = new Panel { Location = new Point(8, 8), Size = new Size(_def.Width, _def.Height), BackColor = Color.White };
        _body.Controls.Add(canvas);
        // 後に置いた部品ほど前面(設計時と同じ重なり)
        foreach (var c in _def.Controls.AsEnumerable().Reverse())
        {
            var ctl = Create(c);
            if (ctl == null) continue;
            ctl.Bounds = new Rectangle(c.X, c.Y, c.W, c.H);
            var f = new Font(Ui.FontName, c.FontSize > 0 ? c.FontSize : 9f, c.Bold ? FontStyle.Bold : FontStyle.Regular);
            ctl.Font = f;
            if (Ui.ParseColor(c.ForeColor) is { } fc) ctl.ForeColor = fc;
            if (Ui.ParseColor(c.BackColor) is { } bc) ctl.BackColor = bc;
            canvas.Controls.Add(ctl);
        }
    }

    private Control? Create(ControlDef c)
    {
        var col = _table.Column(c.Field);
        switch (c.Kind)
        {
            case ControlKind.Label:
                return new Label { Text = c.Text, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent };
            case ControlKind.GroupBox:
                return new GroupBox { Text = c.Text };
            case ControlKind.Line:
            {
                var line = new Panel { BackColor = Color.Transparent };
                line.Paint += (_, e) => e.Graphics.DrawLine(new Pen(Ui.Border), 0, line.Height / 2, line.Width, line.Height / 2);
                return line;
            }
            case ControlKind.Button:
            {
                var b = new Button { Text = c.Text, UseVisualStyleBackColor = true };
                b.Click += (_, _) => DoAction(c);
                return b;
            }
            case ControlKind.SubGrid:
                return CreateSubGrid(c);
        }
        if (col == null)
            return new Label { Text = $"(項目 {c.Field} がありません)", ForeColor = Ui.Danger, AutoEllipsis = true };
        Control input;
        var ro = c.ReadOnly || col.Type == FieldType.Formula;
        switch (c.Kind)
        {
            case ControlKind.CheckBox:
                var cb = new CheckBox { Text = string.IsNullOrEmpty(c.Text) ? col.ToString() : c.Text, AutoCheck = !ro };
                cb.CheckedChanged += (_, _) => Touch();
                input = cb;
                break;
            case ControlKind.DatePicker:
                var dp = new DateTimePicker { ShowCheckBox = true, Checked = false, Format = DateTimePickerFormat.Custom, CustomFormat = col.Type == FieldType.DateTime ? "yyyy/MM/dd HH:mm" : "yyyy/MM/dd", Enabled = !ro };
                dp.ValueChanged += (_, _) => Touch();
                input = dp;
                break;
            case ControlKind.DropDown when col.Type == FieldType.Lookup:
            {
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = !ro, DisplayMember = "Value", ValueMember = "Key" };
                var rt = _app.Table(col.RefTableKey);
                var items = new List<KeyValuePair<int, string>> { new(0, "") };
                if (rt != null) items.AddRange(AppServices.Data.LookupItems(_app, rt));
                combo.DataSource = items;
                combo.SelectedIndexChanged += (_, _) => Touch();
                input = combo;
                break;
            }
            case ControlKind.DropDown:
            {
                var combo = new ComboBox { DropDownStyle = col.Type == FieldType.Choice ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown, Enabled = !ro };
                combo.Items.Add("");
                foreach (var ch in col.ChoiceList) combo.Items.Add(ch);
                combo.SelectedIndexChanged += (_, _) => Touch();
                combo.TextChanged += (_, _) => Touch();
                input = combo;
                break;
            }
            default:
                var tb = new TextBox
                {
                    Multiline = c.Kind == ControlKind.MultiLineText || col.Type == FieldType.LongText,
                    ReadOnly = ro,
                    TextAlign = col.IsNumeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    ScrollBars = c.Kind == ControlKind.MultiLineText ? ScrollBars.Vertical : ScrollBars.None,
                };
                if (col.Type is FieldType.Text or FieldType.Choice) tb.MaxLength = Math.Clamp(col.Length, 1, 4000);
                if (ro) tb.BackColor = Color.FromArgb(0xF3, 0xF4, 0xF6);
                tb.TextChanged += (_, _) => Touch();
                input = tb;
                break;
        }
        _inputs.TryAdd(col.Name, input);
        return input;
    }

    private Control CreateSubGrid(ControlDef c)
    {
        var panel = new Panel { BorderStyle = BorderStyle.FixedSingle };
        var child = _app.Table(c.ChildTableKey);
        var fk = child?.Columns.FirstOrDefault(x => x.Type == FieldType.Lookup && x.RefTableKey == _table.Key);
        if (child == null || fk == null)
        {
            panel.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "明細一覧: 子テーブルが設定されていません", ForeColor = Ui.Danger, TextAlign = ContentAlignment.MiddleCenter });
            return panel;
        }
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, MultiSelect = false,
        };
        var note = new Label { Dock = DockStyle.Bottom, Height = 18, ForeColor = Ui.TextSecondary, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 6, 0) };
        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, RenderMode = ToolStripRenderMode.System, BackColor = Color.FromArgb(0xF6, 0xF8, 0xFB) };
        var formDef = string.IsNullOrWhiteSpace(c.ChildForm) ? null : AppServices.Repo.LoadDesign<FormDef>(_app.Id, DesignRecord.Form, c.ChildForm);
        void Open(int? id)
        {
            if (_id == null) { Ui.Info(this, "先にこのレコードを保存してください。"); return; }
            if (formDef == null) { Ui.Info(this, "明細を編集する画面が設定されていません(画面の設計で「明細を編集する画面」を指定)。"); return; }
            var w = new RuntimeFormWindow(_app, formDef, id, new Dictionary<string, object?> { [fk.Name] = _id }, single: true);
            w.DataChanged += (_, _) => LoadSubGrids();
            w.ShowDialog(this);
            LoadSubGrids();
        }
        bar.Items.Add(Ui.Button("＋ 追加", (_, _) => Open(null)));
        bar.Items.Add(Ui.Button("開く", (_, _) => { if (grid.CurrentRow?.DataBoundItem is DataRowView rv) Open((int)rv["Id"]); }));
        bar.Items.Add(Ui.Button("削除", (_, _) =>
        {
            if (grid.CurrentRow?.DataBoundItem is not DataRowView rv || !Ui.Confirm(this, "選んだ明細を削除しますか?")) return;
            try { AppServices.Data.Delete(_app, child, (int)rv["Id"]); LoadSubGrids(); }
            catch (Exception ex) { Ui.Error(this, ex); }
        }));
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].DataBoundItem is DataRowView rv) Open((int)rv["Id"]); };
        panel.Controls.Add(grid);
        panel.Controls.Add(note);
        panel.Controls.Add(bar);
        _subGrids.Add((c, grid, child, fk, note));
        return panel;
    }

    // ─────────── 読み込み・保存 ───────────

    private void Touch()
    {
        if (_loading) return;
        _dirty = true;
        _status.Text = "変更あり(未保存)";
    }

    private void ReloadList()
    {
        if (_single) return;
        try
        {
            _loading = true;
            var dt = AppServices.Data.List(_app, _table, _search.Text);
            _list.DataSource = dt;
            var show = _def.ListColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (show.Count == 0) show = _table.Columns.Where(c => c.Type != FieldType.LongText).Take(4).Select(c => c.Name).ToList();
            ConfigureGrid(_list, _table, show);
            _pos.Text = $"{dt.Rows.Count} 件";
        }
        catch (Exception ex) { _status.Text = "一覧を読めません: " + ex.Message; }
        finally { _loading = false; }
        SelectListRow(_id);
    }

    /// <summary>一覧グリッドの列を項目の表示名・書式に合わせる。参照列は表示文字の列を見せる。</summary>
    public static void ConfigureGrid(DataGridView grid, TableDef table, IReadOnlyCollection<string>? show)
    {
        foreach (DataGridViewColumn gc in grid.Columns)
        {
            var name = gc.DataPropertyName;
            var isDisp = name.EndsWith("__表示");
            var colName = isDisp ? name[..^"__表示".Length] : name;
            var col = table.Column(colName);
            if (col == null) { gc.Visible = false; continue; }
            gc.HeaderText = col.ToString();
            gc.Visible = (show == null || show.Contains(col.Name, StringComparer.OrdinalIgnoreCase)) && (col.Type == FieldType.Lookup ? isDisp : true);
            if (col.IsNumeric) { gc.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; gc.DefaultCellStyle.Format = col.Type == FieldType.Decimal ? "#,0.########" : "#,0"; }
            if (col.Type == FieldType.Date) gc.DefaultCellStyle.Format = "yyyy/MM/dd";
            if (col.Type == FieldType.DateTime) gc.DefaultCellStyle.Format = "yyyy/MM/dd HH:mm";
        }
        if (show != null)
        {
            var i = 0;
            foreach (var s in show)
            {
                var c = table.Column(s);
                if (c == null) continue;
                var gc = grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(x => x.DataPropertyName == (c.Type == FieldType.Lookup ? DataService.DisplayAlias(c.Name) : c.Name));
                if (gc != null) gc.DisplayIndex = Math.Min(i++, grid.Columns.Count - 1);
            }
        }
    }

    private void SelectListRow(int? id)
    {
        if (_single || id == null) return;
        _loading = true;
        foreach (DataGridViewRow r in _list.Rows)
            if (r.DataBoundItem is DataRowView rv && (int)rv["Id"] == id)
            {
                var firstVisible = _list.Columns.Cast<DataGridViewColumn>().FirstOrDefault(c => c.Visible);
                if (firstVisible != null) _list.CurrentCell = r.Cells[firstVisible.Index];
                break;
            }
        _loading = false;
    }

    private void LoadRecord(int id)
    {
        var row = AppServices.Data.Get(_app, _table, id);
        if (row == null) { _status.Text = "データが見つかりません(削除された可能性があります)"; return; }
        _id = id;
        Fill(row);
        _status.Text = $"ID {id}  登録 {row.GetValueOrDefault("CreatedAt"):yyyy/MM/dd HH:mm}  更新 {row.GetValueOrDefault("UpdatedAt"):yyyy/MM/dd HH:mm}";
        LoadSubGrids();
    }

    private void New()
    {
        if (!ConfirmLeave()) return;
        _id = null;
        var values = new Dictionary<string, object?>(_preset, StringComparer.OrdinalIgnoreCase);
        Fill(values);
        _status.Text = "新しいレコード";
        if (!_single) { _loading = true; _list.ClearSelection(); _list.CurrentCell = null; _loading = false; }
        LoadSubGrids();
        _inputs.Values.FirstOrDefault(c => c.Enabled && c is not CheckBox)?.Focus();
    }

    private void Fill(IDictionary<string, object?> values)
    {
        _loading = true;
        try
        {
            foreach (var (name, ctl) in _inputs)
            {
                var col = _table.Column(name)!;
                values.TryGetValue(name, out var v);
                if (v is DBNull) v = null;
                switch (ctl)
                {
                    case CheckBox cb: cb.Checked = v is true; break;
                    case DateTimePicker dp:
                        if (v is DateTime d) { dp.Value = d; dp.Checked = true; }
                        else { dp.Value = DateTime.Today; dp.Checked = false; }
                        break;
                    case ComboBox { DataSource: List<KeyValuePair<int, string>> items } lc:
                        var key = v == null ? 0 : Convert.ToInt32(v, CultureInfo.InvariantCulture);
                        lc.SelectedIndex = Math.Max(0, items.FindIndex(i => i.Key == key));
                        break;
                    case ComboBox combo:
                        combo.Text = v?.ToString() ?? "";
                        if (combo.DropDownStyle == ComboBoxStyle.DropDownList) combo.SelectedItem = combo.Items.Contains(v?.ToString() ?? "") ? v?.ToString() ?? "" : "";
                        break;
                    case TextBox tb:
                        tb.Text = v switch
                        {
                            null => "",
                            decimal m when col.Type == FieldType.Money => m.ToString("#,0", CultureInfo.InvariantCulture),
                            decimal m => m.ToString(m == decimal.Truncate(m) ? "#,0" : "#,0.########", CultureInfo.InvariantCulture),
                            int i => col.Type == FieldType.Integer ? i.ToString("#,0", CultureInfo.InvariantCulture) : i.ToString(CultureInfo.InvariantCulture),
                            _ => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "",
                        };
                        break;
                }
            }
        }
        finally { _loading = false; }
        _dirty = false;
    }

    private Dictionary<string, object?> Gather()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in _preset) values[k] = v;
        foreach (var (name, ctl) in _inputs)
        {
            var col = _table.Column(name)!;
            if (col.Type == FieldType.Formula) continue;
            values[name] = ctl switch
            {
                CheckBox cb => cb.Checked,
                DateTimePicker dp => dp.Checked ? (col.Type == FieldType.Date ? dp.Value.Date : dp.Value) : null,
                ComboBox { SelectedItem: KeyValuePair<int, string> kv } => kv.Key == 0 ? null : kv.Key,
                ComboBox combo => combo.Text,
                TextBox tb => tb.Text,
                _ => null,
            };
        }
        return values;
    }

    private bool SaveRecord()
    {
        try
        {
            var id = AppServices.Data.Save(_app, _table, _id, Gather());
            _dirty = false;
            _id = id;
            ReloadList();
            LoadRecord(id);
            _status.Text = $"保存しました(ID {id})";
            DataChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
            return false;
        }
    }

    private void DeleteRecord()
    {
        if (_id == null) { New(); return; }
        if (!Ui.Confirm(this, "このレコードを削除しますか?")) return;
        try
        {
            AppServices.Data.Delete(_app, _table, _id.Value);
            _dirty = false;
            _id = null;
            DataChanged?.Invoke(this, EventArgs.Empty);
            if (_single) { Close(); return; }
            ReloadList();
            if (_list.Rows.Count > 0) LoadRecord((int)((DataRowView)_list.Rows[0].DataBoundItem!)["Id"]);
            else New();
            SelectListRow(_id);
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private new void Move(int d)
    {
        if (_single || _list.Rows.Count == 0) return;
        var idx = _list.CurrentRow?.Index ?? -1;
        var next = Math.Clamp(idx + d, 0, _list.Rows.Count - 1);
        if (next == idx) return;
        if (!ConfirmLeave()) return;
        var id = (int)((DataRowView)_list.Rows[next].DataBoundItem!)["Id"];
        LoadRecord(id);
        SelectListRow(id);
    }

    private bool ConfirmLeave()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, "変更が保存されていません。保存しますか?", "確認", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) return SaveRecord();
        _dirty = false;
        return true;
    }

    private void LoadSubGrids()
    {
        foreach (var (def, grid, child, fk, note) in _subGrids)
        {
            if (_id == null)
            {
                grid.DataSource = null;
                note.Text = "保存すると明細を追加できます";
                continue;
            }
            var dt = AppServices.Data.List(_app, child, null, 1000, fk.Name, _id);
            grid.DataSource = dt;
            ConfigureGrid(grid, child, child.Columns.Where(c => c.Key != fk.Key && c.Type != FieldType.LongText).Take(6).Select(c => c.Name).ToList());
            var sumCol = child.Columns.FirstOrDefault(c => c.Type == FieldType.Formula) ?? child.Columns.FirstOrDefault(c => c.Type == FieldType.Money && !c.DisplayName.Contains("単価"));
            var sum = sumCol == null ? "" : $"  {sumCol} 合計 {dt.AsEnumerable().Sum(r => r[sumCol.Name] is DBNull ? 0m : Convert.ToDecimal(r[sumCol.Name], CultureInfo.InvariantCulture)):#,0}";
            note.Text = $"{dt.Rows.Count} 件{sum}";
        }
    }

    private void DoAction(ControlDef c)
    {
        switch (c.Action)
        {
            case ButtonAction.Save: SaveRecord(); break;
            case ButtonAction.New: New(); break;
            case ButtonAction.Delete: DeleteRecord(); break;
            case ButtonAction.Previous: Move(-1); break;
            case ButtonAction.Next: Move(1); break;
            case ButtonAction.Close: Close(); break;
            case ButtonAction.OpenForm:
                if (AppServices.Repo.LoadDesign<FormDef>(_app.Id, DesignRecord.Form, c.Target) is { } f) new RuntimeFormWindow(_app, f).Show(this);
                else Ui.Info(this, $"画面「{c.Target}」がありません");
                break;
            case ButtonAction.OpenReport:
                if (AppServices.Repo.LoadDesign<ReportDef>(_app.Id, DesignRecord.Report, c.Target) is { } r) new ReportPreviewForm(_app, r).Show(this);
                else Ui.Info(this, $"レポート「{c.Target}」がありません");
                break;
            case ButtonAction.OpenDashboard:
                if (AppServices.Repo.LoadDesign<DashboardDef>(_app.Id, DesignRecord.Dashboard, c.Target) is { } d) new DashboardViewerForm(_app, d).Show(this);
                else Ui.Info(this, $"ダッシュボード「{c.Target}」がありません");
                break;
        }
    }

    // 自動撮影用
    public void FillForShot(Dictionary<string, object?> v) { Fill(v); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _searchTimer.Dispose();
        base.Dispose(disposing);
    }
}
