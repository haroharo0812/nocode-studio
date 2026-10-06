using NoCodeStudio.Core.Query;

namespace NoCodeStudio.App.Controls;

/// <summary>キャンバスへドラッグして部品を置くための一覧。ダブルクリックでも追加できる。</summary>
internal sealed class Toolbox : Panel
{
    public sealed record Tool(string Key, string Text, string Glyph, string Hint = "");

    private readonly ListBox _list;
    private Point _down;
    public event EventHandler<string>? ToolActivated;

    public Toolbox(string title, IEnumerable<Tool> tools)
    {
        Padding = new Padding(0);
        var header = new Label { Text = title, Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), BackColor = Color.FromArgb(0xEE, 0xF1, 0xF5), ForeColor = Ui.TextSecondary, Font = new Font(Ui.FontName, 9f, FontStyle.Bold) };
        _list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 28, IntegralHeight = false };
        foreach (var t in tools) _list.Items.Add(t);
        _list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var t = (Tool)_list.Items[e.Index];
            var sel = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(sel ? Color.FromArgb(0xE3, 0xEE, 0xFB) : Color.White);
            e.Graphics.FillRectangle(bg, e.Bounds);
            var box = new Rectangle(e.Bounds.X + 8, e.Bounds.Y + 4, 22, 20);
            using (var bb = new SolidBrush(Color.FromArgb(0xF0, 0xF4, 0xFA))) e.Graphics.FillRectangle(bb, box);
            e.Graphics.DrawRectangle(new Pen(Ui.Border), box);
            TextRenderer.DrawText(e.Graphics, t.Glyph, _list.Font, box, Ui.AccentDark, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, t.Text, _list.Font, new Rectangle(e.Bounds.X + 38, e.Bounds.Y, e.Bounds.Width - 40, e.Bounds.Height), Ui.TextPrimary, TextFormatFlags.VerticalCenter);
        };
        var tip = new ToolTip();
        _list.MouseMove += (_, e) =>
        {
            var i = _list.IndexFromPoint(e.Location);
            var text = i >= 0 ? ((Tool)_list.Items[i]).Hint : "";
            if (tip.GetToolTip(_list) != text) tip.SetToolTip(_list, text);
            if (e.Button == MouseButtons.Left && i >= 0 && (Math.Abs(e.X - _down.X) > 4 || Math.Abs(e.Y - _down.Y) > 4))
            {
                var d = new DataObject();
                d.SetData(DesignCanvas.ToolFormat, ((Tool)_list.Items[i]).Key);
                _list.DoDragDrop(d, DragDropEffects.Copy);
            }
        };
        _list.MouseDown += (_, e) => _down = e.Location;
        _list.DoubleClick += (_, _) => { if (_list.SelectedItem is Tool t) ToolActivated?.Invoke(this, t.Key); };
        Controls.Add(_list);
        Controls.Add(header);
    }
}

/// <summary>テーブルの項目一覧。参照(リレーション)の先は子ノードとして辿れる。項目をキャンバスへドラッグできる。</summary>
internal sealed class FieldList : Panel
{
    private readonly TreeView _tree;
    private readonly Label _header;
    public event EventHandler<string>? FieldActivated;

    public FieldList(string title)
    {
        _header = new Label { Text = title, Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), BackColor = Color.FromArgb(0xEE, 0xF1, 0xF5), ForeColor = Ui.TextSecondary, Font = new Font(Ui.FontName, 9f, FontStyle.Bold) };
        _tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ShowLines = false, FullRowSelect = true, HideSelection = false, ItemHeight = 22 };
        _tree.ItemDrag += (_, e) =>
        {
            if (e.Item is TreeNode { Tag: string path })
            {
                var d = new DataObject();
                d.SetData(DesignCanvas.FieldFormat, path);
                _tree.DoDragDrop(d, DragDropEffects.Copy);
            }
        };
        _tree.NodeMouseDoubleClick += (_, e) => { if (e.Node?.Tag is string p) FieldActivated?.Invoke(this, p); };
        Controls.Add(_tree);
        Controls.Add(_header);
    }

    public string Title { get => _header.Text; set => _header.Text = value; }

    /// <summary>項目を木にする。パスの区切りで親子にする。</summary>
    public void SetFields(IEnumerable<FieldInfo> fields)
    {
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        var byPath = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            var idx = f.Path.LastIndexOf('.');
            var parent = idx < 0 ? null : byPath.GetValueOrDefault(f.Path[..idx]);
            var text = (idx < 0 ? f.Display : f.Display[(f.Display.LastIndexOf('.') + 1)..]) + "  " + Glyph(f);
            var n = new TreeNode(text) { Tag = f.Path, ToolTipText = f.Display };
            if (f.Column == null) n.ForeColor = Ui.TextMuted;
            (parent?.Nodes ?? _tree.Nodes).Add(n);
            byPath[f.Path] = n;
        }
        _tree.EndUpdate();
    }

    private static string Glyph(FieldInfo f) => f.Column?.Type switch
    {
        FieldType.Lookup => "→",
        FieldType.Formula => "ƒx",
        _ when f.IsNumeric => "#",
        _ when f.IsDate => "📅",
        FieldType.YesNo => "☑",
        FieldType.Choice => "▾",
        _ => "",
    };
}
