using System.Drawing.Imaging;
using System.Text;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Bi;

namespace NoCodeStudio.App.Runtime;

/// <summary>ダッシュボードの閲覧。グラフをダブルクリックすると集計値の表(数値の確認・CSV 出力)を開く。</summary>
internal sealed class DashboardViewerForm : Form
{
    private readonly AppDef _app;
    private readonly DashboardDef _def;
    private readonly Panel _surface = new() { BackColor = Color.FromArgb(0xE9, 0xEC, 0xF1) };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(0xE9, 0xEC, 0xF1) };
    private readonly Dictionary<WidgetDef, BiResult> _results = [];
    private readonly ToolStripStatusLabel _status = new();
    private readonly System.Windows.Forms.Timer _auto = new() { Interval = 60_000 };

    public DashboardViewerForm(AppDef app, DashboardDef def)
    {
        _app = app;
        _def = def;
        Text = $"{def.Name} - {app.Name}";
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Ui.FontName, 9f);
        var auto = new ToolStripButton("自動更新(1分)") { CheckOnClick = true };
        auto.CheckedChanged += (_, _) => _auto.Enabled = auto.Checked;
        _auto.Tick += (_, _) => Reload();
        var ts = Ui.ToolStrip(Ui.Button("⟳ 更新", (_, _) => Reload()), auto, new ToolStripSeparator(), Ui.Button("PNGに保存", (_, _) => SavePng()),
            new ToolStripLabel("  グラフをダブルクリックすると数値の表を表示") { ForeColor = Ui.TextMuted });
        _surface.Paint += (_, e) =>
        {
            foreach (var w in _def.Widgets)
                ChartRenderer.Draw(e.Graphics, new Rectangle(w.X, w.Y, w.W, w.H), w, _results.GetValueOrDefault(w));
        };
        _surface.MouseDoubleClick += (_, e) =>
        {
            var w = _def.Widgets.LastOrDefault(x => new Rectangle(x.X, x.Y, x.W, x.H).Contains(e.Location));
            if (w != null && _results.TryGetValue(w, out var r)) ShowTable(w, r);
        };
        Ui.DoubleBuffer(_surface);
        _scroll.Controls.Add(_surface);
        var ss = new StatusStrip();
        ss.Items.Add(_status);
        Controls.Add(_scroll);
        Controls.Add(ts);
        Controls.Add(ss);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
        ClientSize = new Size(Math.Min(wa.Width - 60, def.Width + 40), Math.Min(wa.Height - 60, def.Height + 90));
        Reload();
    }

    private void Reload()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _results.Clear();
        foreach (var w in _def.Widgets) _results[w] = BiEngine.Run(AppServices.Db, _app, w);
        var w0 = _def.Widgets.Count == 0 ? 0 : _def.Widgets.Max(x => x.X + x.W);
        var h0 = _def.Widgets.Count == 0 ? 0 : _def.Widgets.Max(x => x.Y + x.H);
        _surface.Size = new Size(Math.Max(_def.Width, w0 + 16), Math.Max(_def.Height, h0 + 16));
        _surface.Invalidate();
        var errs = _results.Count(r => r.Value.Error != null);
        _status.Text = $"{DateTime.Now:HH:mm:ss} 更新  部品 {_def.Widgets.Count}  {sw.ElapsedMilliseconds} ms" + (errs > 0 ? $"  ⚠ 集計できない部品 {errs}" : "");
    }

    private void ShowTable(WidgetDef w, BiResult r)
    {
        var dt = new System.Data.DataTable();
        dt.Columns.Add("分類");
        foreach (var s in r.Series) dt.Columns.Add(s, typeof(double));
        for (var c = 0; c < r.Categories.Count; c++)
        {
            var row = dt.NewRow();
            row[0] = r.Categories[c];
            for (var s = 0; s < r.Series.Count; s++) row[s + 1] = (object?)r.Values[c, s] ?? DBNull.Value;
            dt.Rows.Add(row);
        }
        using var f = new Form { Text = w.Title + " の数値", Size = new Size(560, 480), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, DataSource = dt, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        grid.DataBindingComplete += (_, _) => { foreach (DataGridViewColumn c in grid.Columns) if (c.Index > 0) { c.DefaultCellStyle.Format = "#,0.##"; c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; } };
        var csv = new Button { Text = "CSVに出力", Dock = DockStyle.Bottom, Height = 32 };
        csv.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = w.Title + ".csv" };
            if (dlg.ShowDialog(f) == DialogResult.OK) File.WriteAllText(dlg.FileName, Core.Data.Csv.Write(dt), new UTF8Encoding(true));
        };
        f.Controls.Add(grid);
        f.Controls.Add(new Label { Dock = DockStyle.Top, Height = 22, Text = $"  {r.MeasureLabel}  合計 {Ui.Format(r.Total, w.Format)}", ForeColor = Ui.TextSecondary, TextAlign = ContentAlignment.MiddleLeft });
        f.Controls.Add(csv);
        f.ShowDialog(this);
    }

    private void SavePng()
    {
        using var dlg = new SaveFileDialog { Filter = "PNG (*.png)|*.png", FileName = _def.Name + ".png" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SavePngTo(dlg.FileName);
        _status.Text = "保存しました: " + dlg.FileName;
    }

    public void SavePngTo(string path)
    {
        using var bmp = new Bitmap(_surface.Width, _surface.Height);
        _surface.DrawToBitmap(bmp, new Rectangle(Point.Empty, _surface.Size));
        bmp.Save(path, ImageFormat.Png);
    }

    public IReadOnlyDictionary<WidgetDef, BiResult> Results => _results;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _auto.Dispose();
        base.Dispose(disposing);
    }
}
