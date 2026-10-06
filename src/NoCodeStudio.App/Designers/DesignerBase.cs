using System.Text.Json;
using NoCodeStudio.App.Controls;

namespace NoCodeStudio.App.Designers;

/// <summary>スタジオの中央に出す設計画面の共通部(保存・変更あり・元に戻す・3 ペインの配置)。</summary>
internal abstract class DesignerBase : UserControl
{
    protected readonly AppDef App;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private string _current = "";
    private bool _dirty;
    private bool _restoring;

    public event EventHandler? DirtyChanged;
    public event EventHandler? Saved;

    protected DesignerBase(AppDef app)
    {
        App = app;
        Dock = DockStyle.Fill;
        BackColor = Ui.Surface;
    }

    public abstract string Title { get; }

    public bool Dirty
    {
        get => _dirty;
        protected set { if (_dirty != value) { _dirty = value; DirtyChanged?.Invoke(this, EventArgs.Empty); } }
    }

    /// <summary>変更を破棄したことにする(画面を閉じる前)。</summary>
    public void MarkClean() => Dirty = false;

    /// <summary>保存する。成功なら true。</summary>
    public bool Save()
    {
        try
        {
            if (!DoSave()) return false;
            Dirty = false;
            Saved?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            Ui.Error(FindForm(), ex);
            return false;
        }
    }

    protected abstract bool DoSave();

    /// <summary>元に戻す用に保存する現在の状態(JSON)。</summary>
    protected abstract object UndoState { get; }
    protected abstract void RestoreUndo(string json);

    protected static string Snapshot(object o) => JsonSerializer.Serialize(o, o.GetType(), AppRepository.Json);

    protected void ResetUndo()
    {
        _undo.Clear();
        _redo.Clear();
        _current = Snapshot(UndoState);
    }

    /// <summary>変更があったときに呼ぶ。状態が変わっていれば元に戻す履歴に積み、変更ありにする。</summary>
    protected void Commit()
    {
        if (_restoring) return;
        var s = Snapshot(UndoState);
        if (s == _current) return;
        _undo.Push(_current);
        _redo.Clear();
        _current = s;
        Dirty = true;
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_current);
        _current = _undo.Pop();
        Restore(_current);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_current);
        _current = _redo.Pop();
        Restore(_current);
    }

    private void Restore(string json)
    {
        _restoring = true;
        try { RestoreUndo(json); }
        finally { _restoring = false; }
        Dirty = true;
    }

    /// <summary>左(ツール)・中央(キャンバス)・右(プロパティ)の 3 ペインに並べる。</summary>
    protected void Layout3(Control left, Control center, Control right, ToolStrip top, int leftWidth = 210, int rightWidth = 300)
    {
        left.Dock = DockStyle.Left;
        left.Width = leftWidth;
        right.Dock = DockStyle.Right;
        right.Width = rightWidth;
        center.Dock = DockStyle.Fill;
        top.Dock = DockStyle.Top;
        Controls.Add(center);
        Controls.Add(new Splitter { Dock = DockStyle.Right, Width = 4, BackColor = Ui.Border });
        Controls.Add(right);
        Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 4, BackColor = Ui.Border });
        Controls.Add(left);
        Controls.Add(top);
    }

    /// <summary>上下 2 段のパネル(ツールボックスと項目一覧)。</summary>
    protected static Panel Stack2(Control top, Control bottom, int topHeight)
    {
        var p = new Panel();
        top.Dock = DockStyle.Top;
        top.Height = topHeight;
        bottom.Dock = DockStyle.Fill;
        p.Controls.Add(bottom);
        p.Controls.Add(new Splitter { Dock = DockStyle.Top, Height = 4, BackColor = Ui.Border });
        p.Controls.Add(top);
        return p;
    }

    protected static PropertyGrid NewPropertyGrid()
    {
        var pg = new PropertyGrid { ToolbarVisible = false, HelpVisible = true, PropertySort = PropertySort.Categorized, LineColor = Color.FromArgb(0xEE, 0xF1, 0xF5) };
        return pg;
    }

    /// <summary>Ctrl+Z/Y/S などの共通ショートカット。</summary>
    protected void HookCommonKeys(DesignCanvas canvas)
    {
        canvas.KeyCommand += (_, k) =>
        {
            switch (k)
            {
                case Keys.Z: Undo(); break;
                case Keys.Y: Redo(); break;
                case Keys.S: Save(); break;
                case Keys.C: Copy(); break;
                case Keys.V: Paste(); break;
                case Keys.D: Copy(); Paste(); break;
                case Keys.A: canvas.Select(canvas.ItemsSource()); break;
            }
        };
    }

    protected virtual void Copy() { }
    protected virtual void Paste() { }

    /// <summary>選んだ部品の端や大きさをそろえる共通ボタン。</summary>
    protected ToolStripDropDownButton AlignMenu(DesignCanvas canvas)
    {
        var dd = new ToolStripDropDownButton("整列") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        void Do(Func<List<Rectangle>, Rectangle, int, Rectangle> f)
        {
            if (canvas.Selected.Count < 2) { Ui.Info(FindForm(), "2 つ以上の部品を選んでください(Ctrl+クリックか範囲選択)。"); return; }
            var rects = canvas.Selected.Select(canvas.GetItemBounds).ToList();
            var anchor = canvas.GetItemBounds(canvas.Selected[0]);
            for (var i = 0; i < canvas.Selected.Count; i++) canvas.SetItemBounds(canvas.Selected[i], f(rects, anchor, i));
            canvas.Invalidate();
            Commit();
            OnLayoutChanged();
        }
        dd.DropDownItems.Add("左端をそろえる", null, (_, _) => Do((rs, a, i) => rs[i] with { X = a.X }));
        dd.DropDownItems.Add("右端をそろえる", null, (_, _) => Do((rs, a, i) => rs[i] with { X = a.Right - rs[i].Width }));
        dd.DropDownItems.Add("上端をそろえる", null, (_, _) => Do((rs, a, i) => rs[i] with { Y = a.Y }));
        dd.DropDownItems.Add("幅をそろえる", null, (_, _) => Do((rs, a, i) => rs[i] with { Width = a.Width }));
        dd.DropDownItems.Add("高さをそろえる", null, (_, _) => Do((rs, a, i) => rs[i] with { Height = a.Height }));
        dd.DropDownItems.Add("縦に等間隔", null, (_, _) => Do((rs, a, i) =>
        {
            var order = rs.Select((r, k) => (r, k)).OrderBy(x => x.r.Y).Select(x => x.k).ToList();
            var top = rs.Min(r => r.Y);
            var bottom = rs.Max(r => r.Bottom);
            var gap = (bottom - top - rs.Sum(r => r.Height)) / Math.Max(1, rs.Count - 1);
            var y = top;
            foreach (var k in order)
            {
                if (k == i) return rs[i] with { Y = y };
                y += rs[k].Height + gap;
            }
            return rs[i];
        }));
        return dd;
    }

    protected virtual void OnLayoutChanged() { }

    /// <summary>自動撮影用: 指定したツールをキャンバスの位置に置く。</summary>
    public virtual void DropForShot(string format, string value, Point p) { }
}
