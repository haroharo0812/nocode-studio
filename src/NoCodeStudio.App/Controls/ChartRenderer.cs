using System.Drawing.Drawing2D;
using NoCodeStudio.Core.Bi;

namespace NoCodeStudio.App.Controls;

/// <summary>
/// BI 部品を GDI+ で描く(外部ライブラリなし)。
/// 色は系列ごとに固定順、文字は文字色(系列色にしない)、補助線は控えめ、系列が 2 つ以上なら凡例を出す。
/// </summary>
internal static class ChartRenderer
{
    private static readonly Color Grid = Color.FromArgb(0xE6, 0xE8, 0xEC);
    private static readonly Color Axis = Color.FromArgb(0xC3, 0xC8, 0xD0);

    public static void Draw(Graphics g, Rectangle r, WidgetDef w, BiResult? res)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var bg = new SolidBrush(Color.White)) g.FillRectangle(bg, r);
        using (var border = new Pen(Ui.Border)) g.DrawRectangle(border, r.X, r.Y, r.Width - 1, r.Height - 1);

        using var titleFont = new Font(Ui.FontName, 10f, FontStyle.Bold);
        using var font = new Font(Ui.FontName, 8.5f);
        var title = string.IsNullOrWhiteSpace(w.Title) ? JpEnumConverter.Text(w.Kind) : w.Title;
        Ui.Text(g, title, titleFont, new Rectangle(r.X + 12, r.Y + 8, r.Width - 24, 20), Ui.TextPrimary, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        var body = new Rectangle(r.X + 12, r.Y + 34, r.Width - 24, r.Height - 44);
        if (body.Width < 40 || body.Height < 30) return;

        if (res == null) { Center(g, body, "集計中…", font, Ui.TextMuted); return; }
        if (res.Error != null) { Center(g, body, "⚠ " + res.Error, font, Ui.Danger); return; }
        if (w.Kind != WidgetKind.Kpi && res.Categories.Count == 0) { Center(g, body, "データがありません", font, Ui.TextMuted); return; }

        switch (w.Kind)
        {
            case WidgetKind.Kpi: Kpi(g, body, w, res); break;
            case WidgetKind.Pie: Pie(g, body, w, res, font); break;
            case WidgetKind.Table: Table(g, body, w, res, font); break;
            case WidgetKind.Bar: HBar(g, body, w, res, font); break;
            default: Cartesian(g, body, w, res, font); break;
        }
    }

    private static void Center(Graphics g, Rectangle r, string s, Font f, Color c)
        => Ui.Text(g, s, f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);

    private static void Kpi(Graphics g, Rectangle r, WidgetDef w, BiResult res)
    {
        var text = Ui.Format(res.Total, w.Format);
        var size = Math.Clamp(r.Height / 2.6f, 12f, 34f);
        Font big;
        do
        {
            big = new Font(Ui.FontName, size, FontStyle.Bold);
            if (TextRenderer.MeasureText(text, big).Width <= r.Width || size <= 12) break;
            big.Dispose();
            size -= 2;
        } while (true);
        using (big)
            Ui.Text(g, text, big, new Rectangle(r.X, r.Y, r.Width, r.Height - 20), Ui.TextPrimary, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        using var small = new Font(Ui.FontName, 8.5f);
        Ui.Text(g, res.MeasureLabel, small, new Rectangle(r.X, r.Bottom - 20, r.Width, 18), Ui.TextSecondary, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        using var bar = new SolidBrush(Ui.Series[0]);
        g.FillRectangle(bar, r.X - 12, r.Y - 34, 4, r.Height + 44);
    }

    /// <summary>凡例(系列が 2 つ以上のとき)。描いた高さを返す。</summary>
    private static int Legend(Graphics g, Rectangle r, IReadOnlyList<string> names, Font font)
    {
        if (names.Count < 2) return 0;
        var x = r.X;
        var y = r.Y;
        for (var i = 0; i < names.Count; i++)
        {
            var tw = TextRenderer.MeasureText(names[i], font).Width;
            if (x + 16 + tw > r.Right && x > r.X) { x = r.X; y += 16; }
            using (var b = new SolidBrush(Ui.Series[i % Ui.Series.Length])) g.FillRectangle(b, x, y + 4, 10, 10);
            Ui.Text(g, names[i], font, new Point(x + 13, y + 1), Ui.TextSecondary);
            x += 16 + tw + 10;
        }
        return y - r.Y + 20;
    }

    private static (double Min, double Max, double Step) NiceScale(double min, double max, int ticks = 5)
    {
        if (max <= min) { max = min + 1; }
        var range = max - min;
        var rough = range / ticks;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var norm = rough / mag;
        var step = (norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10) * mag;
        return (Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);
    }

    /// <summary>縦棒・折れ線(分類が横軸)。</summary>
    private static void Cartesian(Graphics g, Rectangle r, WidgetDef w, BiResult res, Font font)
    {
        var lh = Legend(g, r, res.Series, font);
        r = new Rectangle(r.X, r.Y + lh, r.Width, r.Height - lh);
        var nC = res.Categories.Count;
        var nS = res.Series.Count;
        double max = 0, min = 0;
        for (var c = 0; c < nC; c++)
            for (var s = 0; s < nS; s++)
                if (res.Values[c, s] is { } v) { max = Math.Max(max, v); min = Math.Min(min, v); }
        var (lo, hi, step) = NiceScale(min, max);
        var axisW = Math.Max(TextRenderer.MeasureText(Ui.Compact(hi), font).Width, TextRenderer.MeasureText(Ui.Compact(lo), font).Width) + 6;
        var plot = new Rectangle(r.X + axisW, r.Y + 6, r.Width - axisW - 4, r.Height - 6 - 20);
        if (plot.Width < 20 || plot.Height < 20) return;
        float Y(double v) => (float)(plot.Bottom - (v - lo) / (hi - lo) * plot.Height);

        using (var gp = new Pen(Grid))
            for (var v = lo; v <= hi + step / 2; v += step)
            {
                var y = Y(v);
                g.DrawLine(gp, plot.Left, y, plot.Right, y);
                Ui.Text(g, Ui.Compact(v), font, new Rectangle(r.X, (int)y - 8, axisW - 4, 16), Ui.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        using (var ap = new Pen(Axis)) g.DrawLine(ap, plot.Left, Y(0), plot.Right, Y(0));

        var slot = plot.Width / (float)nC;
        // 分類ラベル(重なるなら間引く)
        var maxLabel = res.Categories.Max(c => TextRenderer.MeasureText(c, font).Width) + 6;
        var every = Math.Max(1, (int)Math.Ceiling(maxLabel / Math.Max(1f, slot)));
        for (var c = 0; c < nC; c += every)
            Ui.Text(g, res.Categories[c], font, new Rectangle((int)(plot.Left + c * slot + slot / 2 - maxLabel / 2f), plot.Bottom + 3, maxLabel, 16), Ui.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);

        if (w.Kind == WidgetKind.Line)
        {
            for (var s = 0; s < nS; s++)
            {
                var color = Ui.Series[s % Ui.Series.Length];
                var pts = new List<PointF>();
                for (var c = 0; c < nC; c++)
                    if (res.Values[c, s] is { } v) pts.Add(new PointF(plot.Left + c * slot + slot / 2, Y(v)));
                using var pen = new Pen(color, 2f) { LineJoin = LineJoin.Round };
                if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
                foreach (var p in pts)
                {
                    g.FillEllipse(Brushes.White, p.X - 5, p.Y - 5, 10, 10);
                    using var b = new SolidBrush(color);
                    g.FillEllipse(b, p.X - 4, p.Y - 4, 8, 8);
                }
                if (w.ShowValues && nS == 1 && nC <= 12)
                    for (var c = 0; c < nC; c++)
                        if (res.Values[c, s] is { } v)
                            Ui.Text(g, Ui.Format(v, w.Format), font, new Rectangle((int)(plot.Left + c * slot), (int)Y(v) - 22, (int)slot, 16), Ui.TextSecondary, TextFormatFlags.HorizontalCenter);
            }
            return;
        }

        // 縦棒: 系列は横に並べる。棒と棒の間は 2px 空ける
        var groupW = slot * 0.72f;
        var barW = Math.Max(2f, (groupW - (nS - 1) * 2f) / nS);
        for (var c = 0; c < nC; c++)
        {
            var gx = plot.Left + c * slot + (slot - groupW) / 2;
            for (var s = 0; s < nS; s++)
            {
                if (res.Values[c, s] is not { } v) continue;
                var x = gx + s * (barW + 2f);
                var y0 = Y(0);
                var y1 = Y(v);
                using var b = new SolidBrush(Ui.Series[s % Ui.Series.Length]);
                FillBar(g, b, new RectangleF(x, Math.Min(y0, y1), barW, Math.Abs(y0 - y1)), v >= 0 ? Edge.Top : Edge.Bottom);
                if (w.ShowValues && nS == 1 && nC <= 12)
                    Ui.Text(g, Ui.Format(v, w.Format), font, new Rectangle((int)(x - 20), (int)y1 - 17, (int)barW + 40, 16), Ui.TextSecondary, TextFormatFlags.HorizontalCenter);
            }
        }
    }

    private enum Edge { Top, Right, Bottom }

    /// <summary>データ側の端だけ角を丸めた棒(基線側は四角)。</summary>
    private static void FillBar(Graphics g, Brush b, RectangleF r, Edge edge)
    {
        if (r.Width < 1 || r.Height < 1) return;
        var rad = Math.Min(4f, Math.Min(r.Width, r.Height) / 2);
        if (rad < 1.5f) { g.FillRectangle(b, r); return; }
        using var p = new GraphicsPath();
        var d = rad * 2;
        switch (edge)
        {
            case Edge.Top:
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
                break;
            case Edge.Bottom:
                p.AddLine(r.X, r.Y, r.Right, r.Y);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                break;
            default:
                p.AddLine(r.X, r.Y, r.Right - rad, r.Y);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddLine(r.Right - rad, r.Bottom, r.X, r.Bottom);
                break;
        }
        p.CloseFigure();
        g.FillPath(b, p);
    }

    /// <summary>横棒(分類が縦に並ぶ。長い名前に向く)。</summary>
    private static void HBar(Graphics g, Rectangle r, WidgetDef w, BiResult res, Font font)
    {
        var lh = Legend(g, r, res.Series, font);
        r = new Rectangle(r.X, r.Y + lh, r.Width, r.Height - lh);
        var nC = res.Categories.Count;
        var nS = res.Series.Count;
        var labelW = Math.Min(r.Width / 3, res.Categories.Max(c => TextRenderer.MeasureText(c, font).Width) + 8);
        var valueW = w.ShowValues ? 64 : 4;
        var plot = new Rectangle(r.X + labelW, r.Y, r.Width - labelW - valueW, r.Height);
        double max = 0;
        for (var c = 0; c < nC; c++) max = Math.Max(max, res.CategoryTotal(c));
        if (max <= 0) max = 1;
        var slot = plot.Height / (float)nC;
        var barH = Math.Min(22f, slot * 0.7f);
        using (var ap = new Pen(Axis)) g.DrawLine(ap, plot.Left, plot.Top, plot.Left, plot.Bottom);
        for (var c = 0; c < nC; c++)
        {
            var y = plot.Top + c * slot + (slot - barH) / 2;
            Ui.Text(g, res.Categories[c], font, new Rectangle(r.X, (int)(plot.Top + c * slot), labelW - 6, (int)slot), Ui.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            float x = plot.Left;
            for (var s = 0; s < nS; s++)
            {
                if (res.Values[c, s] is not { } v || v <= 0) continue;
                var bw = (float)(v / max * plot.Width);
                using var b = new SolidBrush(Ui.Series[s % Ui.Series.Length]);
                // 積み上げ: 先頭以外は 2px 空ける。データ端(右)だけ丸める
                FillBar(g, b, new RectangleF(x + (s > 0 ? 2 : 0), y, Math.Max(1, bw - (s > 0 ? 2 : 0)), barH), s == nS - 1 ? Edge.Right : Edge.Right);
                x += bw;
            }
            if (w.ShowValues)
                Ui.Text(g, Ui.Format(res.CategoryTotal(c), w.Format), font, new Rectangle((int)x + 4, (int)y, valueW + 40, (int)barH), Ui.TextSecondary, TextFormatFlags.VerticalCenter);
        }
    }

    private static void Pie(Graphics g, Rectangle r, WidgetDef w, BiResult res, Font font)
    {
        var vals = Enumerable.Range(0, res.Categories.Count).Select(c => Math.Max(0, res.CategoryTotal(c))).ToList();
        var total = vals.Sum();
        if (total <= 0) { Center(g, r, "データがありません", font, Ui.TextMuted); return; }
        var legendW = Math.Min(r.Width / 2, 190);
        var d = Math.Min(r.Width - legendW - 10, r.Height) - 4;
        if (d < 20) return;
        var pie = new Rectangle(r.X + 2, r.Y + (r.Height - d) / 2, d, d);
        float start = -90;
        for (var i = 0; i < vals.Count; i++)
        {
            var sweep = (float)(vals[i] / total * 360);
            using var b = new SolidBrush(Ui.Series[i % Ui.Series.Length]);
            if (sweep > 0) g.FillPie(b, pie, start, sweep);
            start += sweep;
        }
        // 区切り 2px と中抜き(ドーナツ)
        start = -90;
        using (var sep = new Pen(Color.White, 2f))
            for (var i = 0; i < vals.Count && vals.Count > 1; i++)
            {
                var a = start * Math.PI / 180;
                g.DrawLine(sep, pie.X + d / 2f, pie.Y + d / 2f, (float)(pie.X + d / 2f + Math.Cos(a) * d / 2), (float)(pie.Y + d / 2f + Math.Sin(a) * d / 2));
                start += (float)(vals[i] / total * 360);
            }
        var hole = Rectangle.Inflate(pie, -d / 4, -d / 4);
        g.FillEllipse(Brushes.White, hole);
        using (var bold = new Font(Ui.FontName, 9f, FontStyle.Bold))
            Ui.Text(g, Ui.Compact(total), bold, hole, Ui.TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var lx = pie.Right + 14;
        var ly = r.Y + Math.Max(0, (r.Height - vals.Count * 18) / 2);
        for (var i = 0; i < vals.Count && ly + 16 <= r.Bottom; i++, ly += 18)
        {
            using (var b = new SolidBrush(Ui.Series[i % Ui.Series.Length])) g.FillRectangle(b, lx, ly + 4, 10, 10);
            var pct = vals[i] / total * 100;
            Ui.Text(g, $"{res.Categories[i]}  {pct:0.#}%", font, new Rectangle(lx + 14, ly, r.Right - lx - 14, 18), Ui.TextSecondary, TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>集計表(分類 × 系列、行合計つき)。</summary>
    private static void Table(Graphics g, Rectangle r, WidgetDef w, BiResult res, Font font)
    {
        var nC = res.Categories.Count;
        var cols = res.Series.Count > 1 ? res.Series.Append("合計").ToList() : [res.MeasureLabel];
        var firstW = Math.Min(r.Width / 3, Math.Max(60, res.Categories.Max(c => TextRenderer.MeasureText(c, font).Width) + 10));
        var cw = (r.Width - firstW) / Math.Max(1, cols.Count);
        const int rh = 20;
        using var bold = new Font(font, FontStyle.Bold);
        using var head = new SolidBrush(Color.FromArgb(0xF0, 0xF3, 0xF7));
        g.FillRectangle(head, r.X, r.Y, r.Width, rh);
        for (var i = 0; i < cols.Count; i++)
            Ui.Text(g, cols[i], bold, new Rectangle(r.X + firstW + i * cw, r.Y, cw - 4, rh), Ui.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        var y = r.Y + rh;
        using var line = new Pen(Grid);
        for (var c = 0; c < nC && y + rh <= r.Bottom; c++, y += rh)
        {
            g.DrawLine(line, r.X, y, r.Right, y);
            Ui.Text(g, res.Categories[c], font, new Rectangle(r.X + 2, y, firstW - 4, rh), Ui.TextPrimary, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            for (var i = 0; i < cols.Count; i++)
            {
                double? v = res.Series.Count > 1 && i == cols.Count - 1 ? res.CategoryTotal(c) : res.Values[c, i];
                Ui.Text(g, v == null ? "" : Ui.Format(v, w.Format), i == cols.Count - 1 && res.Series.Count > 1 ? bold : font,
                    new Rectangle(r.X + firstW + i * cw, y, cw - 4, rh), Ui.TextPrimary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        }
    }
}
