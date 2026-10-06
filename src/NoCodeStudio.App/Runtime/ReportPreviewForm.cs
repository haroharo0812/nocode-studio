using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Text;
using NoCodeStudio.Core.Reporting;

namespace NoCodeStudio.App.Runtime;

/// <summary>ページ割付け済みの描画命令を GDI+ で描く。印刷・プレビュー・PNG 出力で共通。</summary>
internal static class ReportPainter
{
    public static void DrawPage(Graphics g, IEnumerable<DrawOp> ops)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var pen = new Pen(Color.Black, 1f);
        foreach (var op in ops)
        {
            var r = new RectangleF(op.X, op.Y, op.W, op.H);
            if (Ui.ParseColor(op.Fill) is { } fill)
                using (var b = new SolidBrush(fill)) g.FillRectangle(b, r);
            switch (op.Kind)
            {
                case DrawKind.Line:
                    g.DrawLine(pen, op.X, op.Y, op.X + op.W, op.Y + op.H);
                    break;
                case DrawKind.Box:
                    if (op.Border) g.DrawRectangle(pen, op.X, op.Y, op.W, op.H);
                    break;
                case DrawKind.Text:
                {
                    using var font = new Font(Ui.FontName, op.FontSize > 0 ? op.FontSize : 9f, op.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
                    using var sf = new StringFormat(StringFormatFlags.NoWrap)
                    {
                        Trimming = StringTrimming.EllipsisCharacter,
                        LineAlignment = StringAlignment.Center,
                        Alignment = op.Align switch { TextAlign.Center => StringAlignment.Center, TextAlign.Right => StringAlignment.Far, _ => StringAlignment.Near },
                    };
                    var tr = new RectangleF(r.X + 2, r.Y, Math.Max(1, r.Width - 4), r.Height);
                    g.DrawString(op.Text, font, Brushes.Black, tr, sf);
                    if (op.Border) g.DrawRectangle(pen, op.X, op.Y, op.W, op.H);
                    break;
                }
            }
        }
    }

    /// <summary>1 ページをビットマップにする(100dpi 基準 × 倍率)。</summary>
    public static Bitmap Render(ReportDocument doc, int page, float zoom)
    {
        var bmp = new Bitmap(Math.Max(1, (int)(doc.PageWidth * zoom)), Math.Max(1, (int)(doc.PageHeight * zoom)));
        bmp.SetResolution(100, 100);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.PageUnit = GraphicsUnit.Pixel;
        g.ScaleTransform(zoom, zoom);
        if (page >= 0 && page < doc.Pages.Count) DrawPage(g, doc.Pages[page]);
        return bmp;
    }
}

/// <summary>レポートの印刷プレビュー。印刷・PDF 保存(Microsoft Print to PDF)・PNG・CSV に出せる。</summary>
internal sealed class ReportPreviewForm : Form
{
    private readonly AppDef _app;
    private readonly ReportDef _def;
    private ReportDocument _doc = new();
    private System.Data.DataTable _data = new();
    private int _page;
    private float _zoom = 1f;
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(0x8A, 0x91, 0x9C) };
    private readonly PictureBox _pic = new() { SizeMode = PictureBoxSizeMode.AutoSize, BackColor = Color.White };
    private readonly ToolStripLabel _pageLabel = new();
    private readonly ToolStripComboBox _zoomBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly ToolStripStatusLabel _status = new();

    public ReportPreviewForm(AppDef app, ReportDef def)
    {
        _app = app;
        _def = def;
        Text = $"{def.Name} - 印刷プレビュー";
        Icon = Ui.AppIcon;
        Size = new Size(1000, 860);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Ui.FontName, 9f);
        foreach (var z in new[] { "50%", "75%", "100%", "125%", "150%" }) _zoomBox.Items.Add(z);
        // 横向きの用紙は画面に収まるよう 75% で開く
        _zoomBox.SelectedIndex = def.Orientation == PageOrientation.Landscape ? 1 : 2;
        _zoom = def.Orientation == PageOrientation.Landscape ? 0.75f : 1f;
        _zoomBox.SelectedIndexChanged += (_, _) => { _zoom = int.Parse(_zoomBox.Text.TrimEnd('%')) / 100f; ShowPage(); };
        var ts = Ui.ToolStrip(
            Ui.Button("🖨 印刷", (_, _) => Print(null)),
            Ui.Button("PDFに保存", (_, _) => SavePdf()),
            Ui.Button("PNGに保存", (_, _) => SavePng()),
            Ui.Button("CSVに出力", (_, _) => SaveCsv()),
            new ToolStripSeparator(),
            Ui.Button("⏮", (_, _) => Go(0)),
            Ui.Button("◀", (_, _) => Go(_page - 1)),
            _pageLabel,
            Ui.Button("▶", (_, _) => Go(_page + 1)),
            Ui.Button("⏭", (_, _) => Go(_doc.Pages.Count - 1)),
            new ToolStripSeparator(),
            new ToolStripLabel("倍率"), _zoomBox,
            new ToolStripSeparator(),
            Ui.Button("⟳ 再読込", (_, _) => Build()));
        _scroll.Controls.Add(_pic);
        _scroll.Resize += (_, _) => CenterPage();
        var ss = new StatusStrip();
        ss.Items.Add(_status);
        Controls.Add(_scroll);
        Controls.Add(ts);
        Controls.Add(ss);
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.PageDown or Keys.Right) Go(_page + 1);
            if (e.KeyCode is Keys.PageUp or Keys.Left) Go(_page - 1);
        };
        Build();
    }

    public ReportDocument Document => _doc;

    private void Build()
    {
        try
        {
            _data = ReportEngine.LoadData(AppServices.Db, _app, _def);
            _doc = ReportEngine.Build(_def, _data, ReportEngine.FieldTypes(_app, _def), DateTime.Now);
            _status.Text = $"{_data.Rows.Count} 件 / {_doc.Pages.Count} ページ(A4 {JpEnumConverter.Text(_def.Orientation)})";
        }
        catch (Exception ex)
        {
            _doc = new ReportDocument { PageWidth = _def.PageWidth, PageHeight = _def.PageHeight };
            _doc.Pages.Add([new DrawOp(DrawKind.Text, 60, 60, _def.PageWidth - 120, 40, "レポートを作れませんでした: " + ex.Message, 10)]);
            _status.Text = ex.Message;
        }
        Go(Math.Min(_page, _doc.Pages.Count - 1));
    }

    private void Go(int p)
    {
        _page = Math.Clamp(p, 0, Math.Max(0, _doc.Pages.Count - 1));
        ShowPage();
    }

    private void ShowPage()
    {
        var old = _pic.Image;
        _pic.Image = ReportPainter.Render(_doc, _page, _zoom);
        old?.Dispose();
        _pageLabel.Text = $"{_page + 1} / {_doc.Pages.Count}";
        CenterPage();
    }

    private void CenterPage()
    {
        var x = Math.Max(12, (_scroll.ClientSize.Width - _pic.Width) / 2);
        _pic.Location = new Point(x + _scroll.AutoScrollPosition.X, 12 + _scroll.AutoScrollPosition.Y);
        _scroll.AutoScrollMinSize = new Size(_pic.Width + 24, _pic.Height + 24);
    }

    private PrintDocument MakePrintDocument()
    {
        var pd = new PrintDocument { DocumentName = _def.Name, OriginAtMargins = false };
        pd.DefaultPageSettings.Landscape = _doc.Landscape;
        pd.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        try
        {
            var a4 = pd.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4);
            if (a4 != null) pd.DefaultPageSettings.PaperSize = a4;
        }
        catch (InvalidPrinterException) { /* プリンターが無い環境 */ }
        var i = 0;
        pd.BeginPrint += (_, _) => i = 0;
        pd.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            if (!pd.PrintController.IsPreview) g.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
            ReportPainter.DrawPage(g, _doc.Pages[i]);
            i++;
            e.HasMorePages = i < _doc.Pages.Count;
        };
        return pd;
    }

    private void Print(string? pdfPath)
    {
        try
        {
            using var pd = MakePrintDocument();
            if (pdfPath != null)
            {
                pd.PrinterSettings.PrinterName = "Microsoft Print to PDF";
                if (!pd.PrinterSettings.IsValid) { Ui.Info(this, "「Microsoft Print to PDF」が見つかりません。Windows の設定でプリンターを追加してください。"); return; }
                pd.PrinterSettings.PrintToFile = true;
                pd.PrinterSettings.PrintFileName = pdfPath;
                var a4 = pd.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4);
                if (a4 != null) pd.DefaultPageSettings.PaperSize = a4;
                pd.DefaultPageSettings.Landscape = _doc.Landscape;
                pd.PrintController = new StandardPrintController();
                pd.Print();
                _status.Text = "PDF を保存しました: " + pdfPath;
                return;
            }
            using var dlg = new PrintDialog { Document = pd, UseEXDialog = true, AllowSomePages = false };
            if (dlg.ShowDialog(this) == DialogResult.OK) pd.Print();
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void SavePdf()
    {
        using var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = Safe(_def.Name) + ".pdf" };
        if (dlg.ShowDialog(this) == DialogResult.OK) Print(dlg.FileName);
    }

    private void SavePng()
    {
        using var dlg = new FolderBrowserDialog { Description = "ページごとの PNG を保存するフォルダ" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SavePngs(dlg.SelectedPath, 1.5f);
        _status.Text = $"{_doc.Pages.Count} ページを保存しました: {dlg.SelectedPath}";
    }

    public void SavePngs(string dir, float zoom)
    {
        for (var p = 0; p < _doc.Pages.Count; p++)
        {
            using var bmp = ReportPainter.Render(_doc, p, zoom);
            bmp.Save(Path.Combine(dir, $"{Safe(_def.Name)}_{p + 1:000}.png"), ImageFormat.Png);
        }
    }

    private void SaveCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = Safe(_def.Name) + ".csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var headers = new Dictionary<string, string>();
        foreach (System.Data.DataColumn c in _data.Columns) headers[c.ColumnName] = DesignContextDisplay(c.ColumnName);
        File.WriteAllText(dlg.FileName, Core.Data.Csv.Write(_data, headers), new UTF8Encoding(true));
        _status.Text = "CSV を保存しました: " + dlg.FileName;
    }

    private string DesignContextDisplay(string path)
    {
        var t = _app.Table(_def.TableKey);
        return t == null ? path : Core.Query.FieldCatalog.Resolve(_app, t, path)?.Display ?? path;
    }

    private static string Safe(string s) => string.Concat(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

    protected override void Dispose(bool disposing)
    {
        if (disposing) _pic.Image?.Dispose();
        base.Dispose(disposing);
    }
}
