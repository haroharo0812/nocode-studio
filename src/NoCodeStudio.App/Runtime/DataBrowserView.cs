using System.Data;
using System.Text;

namespace NoCodeStudio.App.Runtime;

/// <summary>テーブルのデータを表で見て直接編集する。CSV の取り込み・書き出しもここで行う。</summary>
internal sealed class DataBrowserView : UserControl
{
    private readonly AppDef _app;
    private readonly TableDef _table;
    private readonly DataGridView _grid = new();
    private readonly ToolStripTextBox _search = new() { Width = 200 };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private DataTable _dt = new();

    public string Title => "データ: " + _table;

    public DataBrowserView(AppDef app, TableDef table)
    {
        _app = app;
        _table = table;
        Dock = DockStyle.Fill;
        _search.TextBox.PlaceholderText = "検索(部分一致)";
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = true;
        _grid.AllowUserToDeleteRows = false;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells;
        _grid.AutoGenerateColumns = false;
        _grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _grid.DataError += (_, e) => { e.ThrowException = false; _status.Text = "入力できない値です: " + e.Exception?.Message; };
        Ui.DoubleBuffer(_grid);
        var ts = Ui.ToolStrip(
            Ui.Button("💾 変更を保存", (_, _) => SaveChanges()),
            Ui.Button("⟳ 再読込", (_, _) => Reload()),
            Ui.Button("行を削除", (_, _) => DeleteRows()),
            new ToolStripSeparator(),
            _search,
            Ui.Button("検索", (_, _) => Reload()),
            new ToolStripSeparator(),
            Ui.Button("CSV取込", (_, _) => ImportCsv(), "1 行目が見出し(項目の表示名か物理名)の CSV を追加します"),
            Ui.Button("CSV出力", (_, _) => ExportCsv()));
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Reload(); e.SuppressKeyPress = true; } };
        var ss = new StatusStrip();
        ss.Items.Add(_status);
        Controls.Add(_grid);
        Controls.Add(ts);
        Controls.Add(ss);
        BuildColumns();
        Reload();
    }

    private void BuildColumns()
    {
        _grid.Columns.Clear();
        _grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Id", HeaderText = "ID", ReadOnly = true, Width = 50, DefaultCellStyle = { ForeColor = Ui.TextMuted } });
        foreach (var c in _table.Columns)
        {
            DataGridViewColumn gc;
            switch (c.Type)
            {
                case FieldType.YesNo:
                    gc = new DataGridViewCheckBoxColumn();
                    break;
                case FieldType.Choice:
                    var cc = new DataGridViewComboBoxColumn { FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing };
                    cc.Items.Add("");
                    foreach (var ch in c.ChoiceList) cc.Items.Add(ch);
                    gc = cc;
                    break;
                case FieldType.Lookup:
                    var lc = new DataGridViewComboBoxColumn { FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing, DisplayMember = "Value", ValueMember = "Key", ValueType = typeof(int) };
                    var rt = _app.Table(c.RefTableKey);
                    var items = new List<KeyValuePair<int, string>>();
                    if (rt != null) items.AddRange(AppServices.Data.LookupItems(_app, rt));
                    lc.DataSource = items;
                    gc = lc;
                    break;
                default:
                    gc = new DataGridViewTextBoxColumn();
                    break;
            }
            gc.DataPropertyName = c.Name;
            gc.HeaderText = c + (c.Required ? " *" : "");
            gc.Name = c.Name;
            gc.ReadOnly = c.Type == FieldType.Formula;
            if (c.Type == FieldType.Formula) gc.DefaultCellStyle.BackColor = Color.FromArgb(0xF3, 0xF4, 0xF6);
            if (c.IsNumeric) { gc.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; gc.DefaultCellStyle.Format = c.Type == FieldType.Decimal ? "#,0.########" : "#,0"; }
            if (c.Type == FieldType.Date) gc.DefaultCellStyle.Format = "yyyy/MM/dd";
            if (c.Type == FieldType.DateTime) gc.DefaultCellStyle.Format = "yyyy/MM/dd HH:mm";
            if (c.Type == FieldType.LongText) gc.Width = 200;
            _grid.Columns.Add(gc);
        }
        _grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "UpdatedAt", HeaderText = "更新日時", ReadOnly = true, DefaultCellStyle = { Format = "yyyy/MM/dd HH:mm", ForeColor = Ui.TextMuted } });
    }

    public void Reload()
    {
        try
        {
            _dt = AppServices.Data.List(_app, _table, _search.Text, 5000);
            foreach (DataColumn c in _dt.Columns) c.ReadOnly = false;
            _dt.AcceptChanges();
            _grid.DataSource = _dt;
            var total = AppServices.Data.Count(_app, _table);
            _status.Text = $"{_dt.Rows.Count} 件表示 / 全 {total} 件" + (_dt.Rows.Count >= 5000 ? "(先頭 5000 件)" : "") + "  ※セルを直接編集して「変更を保存」";
        }
        catch (Exception ex)
        {
            _status.Text = "読み込めません: " + ex.Message + "(DB設計で「DBに反映」が済んでいるか確認してください)";
        }
    }

    private void SaveChanges()
    {
        _grid.EndEdit();
        var changed = _dt.GetChanges(DataRowState.Added | DataRowState.Modified);
        if (changed == null) { _status.Text = "変更はありません"; return; }
        var ok = 0;
        var errors = new List<string>();
        foreach (DataRow r in _dt.Rows)
        {
            if (r.RowState is not (DataRowState.Added or DataRowState.Modified)) continue;
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in _table.Columns.Where(c => c.Type != FieldType.Formula))
                if (r.RowState == DataRowState.Added || !Equals(r[c.Name, DataRowVersion.Original], r[c.Name, DataRowVersion.Current]))
                    values[c.Name] = r[c.Name] is DBNull ? null : r[c.Name];
            try
            {
                var id = r.RowState == DataRowState.Added ? (int?)null : (int)r["Id"];
                AppServices.Data.Save(_app, _table, id, values);
                r.RowError = "";
                ok++;
            }
            catch (ValidationException ve)
            {
                r.RowError = string.Join(" / ", ve.Errors);
                errors.Add(r.RowError);
            }
            catch (Exception ex)
            {
                r.RowError = ex.Message;
                errors.Add(ex.Message);
            }
        }
        if (errors.Count == 0) Reload();
        _status.Text = $"{ok} 件保存しました" + (errors.Count > 0 ? $"、{errors.Count} 件はエラー(行の先頭の ! にカーソルを当てると理由が出ます)" : "");
    }

    private void DeleteRows()
    {
        var ids = _grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.OwningRow?.DataBoundItem).OfType<DataRowView>()
            .Where(v => v.Row.RowState != DataRowState.Added).Select(v => (int)v["Id"]).Distinct().ToList();
        if (ids.Count == 0 || !Ui.Confirm(FindForm(), $"{ids.Count} 行を削除しますか?")) return;
        var errors = new List<string>();
        foreach (var id in ids)
        {
            try { AppServices.Data.Delete(_app, _table, id); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        Reload();
        if (errors.Count > 0) Ui.Info(FindForm(), string.Join("\n", errors.Distinct()));
    }

    private void ImportCsv()
    {
        using var dlg = new OpenFileDialog { Filter = "CSV (*.csv)|*.csv|すべて (*.*)|*.*" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        var bytes = File.ReadAllBytes(dlg.FileName);
        // BOM が無く UTF-8 として不正なら Shift_JIS とみなす
        var enc = new UTF8Encoding(false, true);
        string text;
        try { text = enc.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(932).GetString(bytes);
        }
        var (n, errors) = AppServices.Data.ImportCsv(_app, _table, new StringReader(text));
        if (errors.Count > 0) Ui.Info(FindForm(), "取り込みませんでした(1 件でも誤りがあると全件取り消します)。\n\n" + string.Join("\n", errors.Take(30)) + (errors.Count > 30 ? $"\n…ほか {errors.Count - 30} 件" : ""));
        else { Reload(); _status.Text = $"{n} 件を取り込みました"; }
    }

    private void ExportCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = _table + ".csv" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        var dt = AppServices.Data.List(_app, _table, null, int.MaxValue);
        var headers = _table.Columns.ToDictionary(c => c.Type == FieldType.Lookup ? DataService.DisplayAlias(c.Name) : c.Name, c => c.ToString());
        var cols = _table.Columns.Select(c => c.Type == FieldType.Lookup ? DataService.DisplayAlias(c.Name) : c.Name).ToList();
        File.WriteAllText(dlg.FileName, Core.Data.Csv.Write(dt, headers, cols), new UTF8Encoding(true));
        _status.Text = $"{dt.Rows.Count} 件を書き出しました: {dlg.FileName}";
    }
}
