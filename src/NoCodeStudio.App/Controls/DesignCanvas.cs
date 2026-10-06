using System.Drawing.Drawing2D;

namespace NoCodeStudio.App.Controls;

/// <summary>
/// 画面・レポート・ダッシュボード・DB 設計で共通に使う、部品を置いて動かすキャンバス。
/// 部品そのものは持たず、一覧・位置の取得/設定・描画を委譲で受け取る。
/// 操作: クリック選択 / Ctrl+クリックで追加選択 / 範囲選択 / ドラッグ移動 / 8 方向ハンドルで大きさ変更 /
/// 矢印キーで微調整(Shift で 1px) / Delete / ツールボックスや項目一覧からのドロップ。
/// </summary>
internal sealed class DesignCanvas : Panel
{
    public const string ToolFormat = "NoCodeStudio.Tool";
    public const string FieldFormat = "NoCodeStudio.Field";
    private const int HandleSize = 7;

    public Func<IEnumerable<object>> ItemsSource { get; set; } = () => [];
    public Func<object, Rectangle> GetItemBounds { get; set; } = _ => Rectangle.Empty;
    public Action<object, Rectangle> SetItemBounds { get; set; } = (_, _) => { };
    public Action<Graphics, object, Rectangle> DrawItem { get; set; } = (_, _, _) => { };
    /// <summary>部品より奥に描くもの。第 2 引数は設計面 → 描画先のずれ。</summary>
    public Action<Graphics, Point>? DrawBackground { get; set; }
    public Action<Graphics, Point>? DrawOverlay { get; set; }
    public Func<object, bool> CanResize { get; set; } = _ => true;

    private Size _surface = new(800, 600);
    public Size SurfaceSize
    {
        get => _surface;
        set { _surface = value; AutoScrollMinSize = new Size(value.Width + 40, value.Height + 40); Invalidate(); }
    }

    public int GridSize { get; set; } = 8;
    public bool ShowGrid { get; set; } = true;
    public Point Origin { get; set; } = new(16, 16);

    public List<object> Selected { get; } = [];
    public object? Primary => Selected.Count > 0 ? Selected[^1] : null;

    public event EventHandler? SelectionChanged;
    /// <summary>移動・大きさ変更・キー操作を始める直前(元に戻す用の記録に使う)。</summary>
    public event EventHandler? Changing;
    public event EventHandler? Changed;
    public event EventHandler<object>? ItemDoubleClick;
    public event EventHandler<(object Item, Point Surface)>? ItemMouseDown;
    public event EventHandler? DeleteRequested;
    public event EventHandler<Keys>? KeyCommand;
    public event EventHandler<(Point Surface, IDataObject Data)>? DropReceived;
    public event EventHandler<HandledMouseEventArgs>? BackgroundMouseDown;
    public event EventHandler<MouseEventArgs>? SurfaceMouseMove;
    public event EventHandler<MouseEventArgs>? SurfaceMouseUp;

    private enum Mode { None, Move, Resize, Rubber }
    private Mode _mode;
    private Point _start;
    private bool _moved;
    private int _handle;
    private Rectangle _startRect;
    private readonly Dictionary<object, Rectangle> _startBounds = [];
    private Rectangle _rubber;
    private Point? _dropHint;
    private TextureBrush? _gridBrush;

    public DesignCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        AllowDrop = true;
        BackColor = Color.FromArgb(0xE9, 0xEC, 0xF1);
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = true;
    }

    public Point ToSurface(Point client) => new(client.X - AutoScrollPosition.X - Origin.X, client.Y - AutoScrollPosition.Y - Origin.Y);

    public int Snap(int v) => GridSize <= 1 ? v : (int)Math.Round(v / (double)GridSize) * GridSize;

    public void Select(IEnumerable<object> items)
    {
        Selected.Clear();
        Selected.AddRange(items);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public void ClearSelection() => Select([]);

    // ─────────── 描画 ───────────

    /// <summary>設計面の座標 → 描画先(クライアント)の座標のずれ。</summary>
    public Point Offset => new(AutoScrollPosition.X + Origin.X, AutoScrollPosition.Y + Origin.Y);

    private Rectangle ToClient(Rectangle r) { var o = Offset; return new Rectangle(r.X + o.X, r.Y + o.Y, r.Width, r.Height); }

    /// <summary>
    /// Graphics の座標変換は使わず、ずらした矩形を渡して描く
    /// (TextRenderer や ButtonRenderer は変換の扱いが画面描画と DrawToBitmap で異なるため)。
    /// </summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var off = Offset;
        var surface = ToClient(new Rectangle(Point.Empty, _surface));
        using (var shadow = new SolidBrush(Color.FromArgb(30, 0, 0, 0))) g.FillRectangle(shadow, new Rectangle(surface.X + 3, surface.Y + 3, surface.Width, surface.Height));
        g.FillRectangle(Brushes.White, surface);
        if (ShowGrid && GridSize >= 4)
        {
            _gridBrush ??= MakeGridBrush(GridSize);
            _gridBrush.ResetTransform();
            _gridBrush.TranslateTransform(off.X, off.Y);
            g.FillRectangle(_gridBrush, surface);
        }
        DrawBackground?.Invoke(g, off);
        g.SmoothingMode = SmoothingMode.None;
        foreach (var it in ItemsSource())
        {
            var state = g.Save();
            DrawItem(g, it, ToClient(GetItemBounds(it)));
            g.Restore(state);
        }
        DrawOverlay?.Invoke(g, off);
        using (var pen = new Pen(Ui.Accent, 1) { DashStyle = DashStyle.Dash })
            foreach (var s in Selected)
            {
                var b = ToClient(GetItemBounds(s));
                g.DrawRectangle(pen, b.X - 2, b.Y - 2, b.Width + 3, b.Height + 3);
            }
        if (Selected.Count == 1 && CanResize(Selected[0]))
            foreach (var h0 in Handles(GetItemBounds(Selected[0])))
            {
                var h = ToClient(h0);
                g.FillRectangle(Brushes.White, h);
                g.DrawRectangle(new Pen(Ui.Accent), h);
            }
        if (_mode == Mode.Rubber && !_rubber.IsEmpty)
        {
            using var fill = new SolidBrush(Color.FromArgb(40, Ui.Accent));
            var rr = ToClient(_rubber);
            g.FillRectangle(fill, rr);
            g.DrawRectangle(new Pen(Ui.Accent), rr);
        }
        if (_dropHint is { } p0)
        {
            var p = new Point(p0.X + off.X, p0.Y + off.Y);
            using var pen = new Pen(Ui.Accent, 2);
            g.DrawLine(pen, p.X - 8, p.Y, p.X + 8, p.Y);
            g.DrawLine(pen, p.X, p.Y - 8, p.X, p.Y + 8);
        }
    }

    private static TextureBrush MakeGridBrush(int size)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);
        bmp.SetPixel(0, 0, Color.FromArgb(0xC8, 0xCD, 0xD5));
        return new TextureBrush((Bitmap)bmp.Clone());
    }

    private static Rectangle[] Handles(Rectangle r)
    {
        var s = HandleSize;
        int l = r.Left - s / 2 - 2, t = r.Top - s / 2 - 2, rr = r.Right - s / 2 + 1, b = r.Bottom - s / 2 + 1;
        int cx = r.Left + r.Width / 2 - s / 2, cy = r.Top + r.Height / 2 - s / 2;
        // 0 左上, 1 上, 2 右上, 3 右, 4 右下, 5 下, 6 左下, 7 左
        return [new(l, t, s, s), new(cx, t, s, s), new(rr, t, s, s), new(rr, cy, s, s), new(rr, b, s, s), new(cx, b, s, s), new(l, b, s, s), new(l, cy, s, s)];
    }

    // ─────────── マウス ───────────

    public object? HitTest(Point surface) => ItemsSource().Reverse().FirstOrDefault(i => GetItemBounds(i).Contains(surface));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var p = ToSurface(e.Location);
        _start = p;
        _moved = false;
        if (e.Button != MouseButtons.Left) return;

        if (Selected.Count == 1 && CanResize(Selected[0]))
        {
            var hs = Handles(GetItemBounds(Selected[0]));
            for (var i = 0; i < hs.Length; i++)
                if (Rectangle.Inflate(hs[i], 2, 2).Contains(p))
                {
                    _mode = Mode.Resize;
                    _handle = i;
                    _startRect = GetItemBounds(Selected[0]);
                    return;
                }
        }

        var hit = HitTest(p);
        if (hit != null)
        {
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0)
            {
                if (!Selected.Remove(hit)) Selected.Add(hit);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!Selected.Contains(hit)) Select([hit]);
            else if (Selected[^1] != hit) { Selected.Remove(hit); Selected.Add(hit); SelectionChanged?.Invoke(this, EventArgs.Empty); }
            ItemMouseDown?.Invoke(this, (hit, p));
            _mode = Mode.Move;
            _startBounds.Clear();
            foreach (var s in Selected) _startBounds[s] = GetItemBounds(s);
            Invalidate();
            return;
        }

        var args = new HandledMouseEventArgs(e.Button, e.Clicks, p.X, p.Y, e.Delta);
        BackgroundMouseDown?.Invoke(this, args);
        if (args.Handled) return;
        if ((ModifierKeys & Keys.Control) == 0) ClearSelection();
        _mode = Mode.Rubber;
        _rubber = Rectangle.Empty;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = ToSurface(e.Location);
        SurfaceMouseMove?.Invoke(this, new MouseEventArgs(e.Button, e.Clicks, p.X, p.Y, e.Delta));
        switch (_mode)
        {
            case Mode.Move:
            {
                var dx = p.X - _start.X;
                var dy = p.Y - _start.Y;
                if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
                if (!_moved) { _moved = true; Changing?.Invoke(this, EventArgs.Empty); }
                foreach (var (it, b) in _startBounds)
                    SetItemBounds(it, new Rectangle(Math.Max(0, Snap(b.X + dx)), Math.Max(0, Snap(b.Y + dy)), b.Width, b.Height));
                Invalidate();
                break;
            }
            case Mode.Resize:
            {
                if (!_moved) { _moved = true; Changing?.Invoke(this, EventArgs.Empty); }
                var r = _startRect;
                int l = r.Left, t = r.Top, ri = r.Right, b = r.Bottom;
                if (_handle is 0 or 6 or 7) l = Math.Min(Snap(p.X), ri - GridSize);
                if (_handle is 2 or 3 or 4) ri = Math.Max(Snap(p.X), l + GridSize);
                if (_handle is 0 or 1 or 2) t = Math.Min(Snap(p.Y), b - GridSize);
                if (_handle is 4 or 5 or 6) b = Math.Max(Snap(p.Y), t + GridSize);
                SetItemBounds(Selected[0], Rectangle.FromLTRB(Math.Max(0, l), Math.Max(0, t), ri, b));
                Invalidate();
                break;
            }
            case Mode.Rubber:
                _rubber = Rectangle.FromLTRB(Math.Min(_start.X, p.X), Math.Min(_start.Y, p.Y), Math.Max(_start.X, p.X), Math.Max(_start.Y, p.Y));
                Invalidate();
                break;
            default:
                Cursor = CursorFor(p);
                break;
        }
    }

    private Cursor CursorFor(Point p)
    {
        if (Selected.Count == 1 && CanResize(Selected[0]))
        {
            var hs = Handles(GetItemBounds(Selected[0]));
            for (var i = 0; i < hs.Length; i++)
                if (Rectangle.Inflate(hs[i], 2, 2).Contains(p))
                    return i switch { 0 or 4 => Cursors.SizeNWSE, 2 or 6 => Cursors.SizeNESW, 1 or 5 => Cursors.SizeNS, _ => Cursors.SizeWE };
        }
        return HitTest(p) != null ? Cursors.SizeAll : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = ToSurface(e.Location);
        SurfaceMouseUp?.Invoke(this, new MouseEventArgs(e.Button, e.Clicks, p.X, p.Y, e.Delta));
        if (_mode == Mode.Rubber && !_rubber.IsEmpty)
        {
            var hits = ItemsSource().Where(i => _rubber.IntersectsWith(GetItemBounds(i))).ToList();
            if ((ModifierKeys & Keys.Control) != 0) hits = Selected.Union(hits).ToList();
            Select(hits);
        }
        if (_moved && _mode is Mode.Move or Mode.Resize) Changed?.Invoke(this, EventArgs.Empty);
        _mode = Mode.None;
        _rubber = Rectangle.Empty;
        _moved = false;
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (HitTest(ToSurface(e.Location)) is { } it) ItemDoubleClick?.Invoke(this, it);
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Invalidate();
    }

    // ─────────── キー ───────────

    protected override bool IsInputKey(Keys keyData)
    {
        var k = keyData & Keys.KeyCode;
        return k is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Delete && Selected.Count > 0) { DeleteRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; return; }
        if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down && Selected.Count > 0)
        {
            Changing?.Invoke(this, EventArgs.Empty);
            var step = e.Shift ? 1 : GridSize;
            var (dx, dy) = e.KeyCode switch { Keys.Left => (-step, 0), Keys.Right => (step, 0), Keys.Up => (0, -step), _ => (0, step) };
            foreach (var s in Selected)
            {
                var b = GetItemBounds(s);
                if (e.Control && CanResize(s)) SetItemBounds(s, new Rectangle(b.X, b.Y, Math.Max(GridSize, b.Width + dx), Math.Max(GridSize, b.Height + dy)));
                else SetItemBounds(s, new Rectangle(Math.Max(0, b.X + dx), Math.Max(0, b.Y + dy), b.Width, b.Height));
            }
            Changed?.Invoke(this, EventArgs.Empty);
            Invalidate();
            e.Handled = true;
            return;
        }
        if (e.Control) KeyCommand?.Invoke(this, e.KeyCode);
    }

    // ─────────── ドロップ ───────────

    private static bool Accepts(IDataObject? d) => d != null && (d.GetDataPresent(ToolFormat) || d.GetDataPresent(FieldFormat));

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effect = Accepts(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effect = Accepts(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        var p = ToSurface(PointToClient(new Point(e.X, e.Y)));
        _dropHint = new Point(Snap(p.X), Snap(p.Y));
        Invalidate();
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        _dropHint = null;
        Invalidate();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        _dropHint = null;
        if (!Accepts(e.Data)) return;
        var p = ToSurface(PointToClient(new Point(e.X, e.Y)));
        DropReceived?.Invoke(this, (new Point(Math.Max(0, Snap(p.X)), Math.Max(0, Snap(p.Y))), e.Data!));
        Invalidate();
        Focus();
    }

    /// <summary>ドロップと同じ処理をコードから呼ぶ(ダブルクリックでの追加・自動撮影用)。</summary>
    public void SimulateDrop(Point surface, string format, string value)
    {
        var d = new DataObject();
        d.SetData(format, value);
        DropReceived?.Invoke(this, (surface, d));
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _gridBrush?.Dispose();
        base.Dispose(disposing);
    }
}
