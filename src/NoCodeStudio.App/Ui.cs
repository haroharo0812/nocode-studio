using System.Globalization;

namespace NoCodeStudio.App;

/// <summary>画面共通の色・メッセージ・小さな部品。</summary>
internal static class Ui
{
    public static readonly Color Accent = Color.FromArgb(0x2a, 0x78, 0xd6);
    public static readonly Color AccentDark = Color.FromArgb(0x1c, 0x5c, 0xab);
    public static readonly Color Surface = Color.FromArgb(0xF7, 0xF8, 0xFA);
    public static readonly Color Panel = Color.White;
    public static readonly Color Border = Color.FromArgb(0xD5, 0xD9, 0xE0);
    public static readonly Color TextPrimary = Color.FromArgb(0x1F, 0x23, 0x28);
    public static readonly Color TextSecondary = Color.FromArgb(0x5B, 0x63, 0x6E);
    public static readonly Color TextMuted = Color.FromArgb(0x8A, 0x91, 0x9C);
    public static readonly Color Danger = Color.FromArgb(0xC6, 0x28, 0x28);

    /// <summary>系列の色(固定順。順位ではなく系列に付ける)。</summary>
    public static readonly Color[] Series =
    [
        Color.FromArgb(0x2a, 0x78, 0xd6), Color.FromArgb(0xeb, 0x68, 0x34), Color.FromArgb(0x1b, 0xaf, 0x7a), Color.FromArgb(0xed, 0xa1, 0x00),
        Color.FromArgb(0xe8, 0x7b, 0xa4), Color.FromArgb(0x00, 0x83, 0x00), Color.FromArgb(0x4a, 0x3a, 0xa7), Color.FromArgb(0xe3, 0x49, 0x48),
    ];

    public const string FontName = "Meiryo UI";

    private static Icon? _icon;
    /// <summary>EXE に埋め込んだアイコン(全ウィンドウ共通)。</summary>
    public static Icon? AppIcon => _icon ??= Environment.ProcessPath is { } p ? Icon.ExtractAssociatedIcon(p) : null;

    public static Color? ParseColor(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('#');
        if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        try { var c = Color.FromName(s); return c.IsKnownColor ? c : null; } catch { return null; }
    }

    public static void Error(IWin32Window? owner, Exception ex)
    {
        var msg = ex is ValidationException ve ? string.Join(Environment.NewLine, ve.Errors) : ex.Message;
        MessageBox.Show(owner, msg, ex is ValidationException ? "入力内容を確認してください" : "エラー", MessageBoxButtons.OK,
            ex is ValidationException ? MessageBoxIcon.Warning : MessageBoxIcon.Error);
    }

    public static void Info(IWin32Window? owner, string msg) => MessageBox.Show(owner, msg, "ノーコード開発スタジオ", MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static bool Confirm(IWin32Window? owner, string msg) =>
        MessageBox.Show(owner, msg, "確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    public static ToolStripButton Button(string text, EventHandler onClick, string? tip = null, Keys keys = Keys.None)
    {
        var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = tip ?? text, Padding = new Padding(4, 0, 4, 0) };
        b.Click += onClick;
        if (keys != Keys.None) b.ToolTipText += $" ({new KeysConverter().ConvertToString(keys)})";
        return b;
    }

    public static ToolStrip ToolStrip(params ToolStripItem[] items)
    {
        var ts = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), BackColor = Panel, RenderMode = ToolStripRenderMode.System };
        ts.Items.AddRange(items);
        return ts;
    }

    /// <summary>1 行入力のダイアログ。キャンセルなら null。</summary>
    public static string? Prompt(IWin32Window? owner, string title, string label, string value = "")
    {
        using var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(420, 120), ShowInTaskbar = false };
        var l = new Label { Text = label, Location = new Point(14, 14), AutoSize = true };
        var t = new TextBox { Text = value, Location = new Point(14, 38), Width = 390 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(236, 78), Width = 80 };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Location = new Point(324, 78), Width = 80 };
        f.Controls.AddRange([l, t, ok, cancel]);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? t.Text.Trim() : null;
    }

    /// <summary>大きな数を 1.2万 / 3.4億 のように縮める(グラフの軸用)。</summary>
    public static string Compact(double v)
    {
        var a = Math.Abs(v);
        if (a >= 1e8) return (v / 1e8).ToString(a >= 1e9 ? "0" : "0.#", CultureInfo.InvariantCulture) + "億";
        if (a >= 1e4) return (v / 1e4).ToString(a >= 1e5 ? "0" : "0.#", CultureInfo.InvariantCulture) + "万";
        return v.ToString(a < 10 && v != Math.Floor(v) ? "0.##" : "#,0", CultureInfo.InvariantCulture);
    }

    public static string Format(double? v, string format)
    {
        if (v == null) return "-";
        try { return v.Value.ToString(string.IsNullOrWhiteSpace(format) ? "#,0.##" : format, CultureInfo.GetCultureInfo("ja-JP")); }
        catch (FormatException) { return v.Value.ToString("#,0.##", CultureInfo.InvariantCulture); }
    }

    /// <summary>
    /// TextRenderer は既定で Graphics の平行移動を無視するため、キャンバス(スクロール・余白で平行移動している)でも
    /// 正しい位置に出るよう平行移動とクリップを引き継いで描く。
    /// </summary>
    public static void Text(IDeviceContext g, string text, Font font, Rectangle r, Color color, TextFormatFlags flags = TextFormatFlags.Default)
        => TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);

    public static void Text(IDeviceContext g, string text, Font font, Point p, Color color)
        => TextRenderer.DrawText(g, text, font, p, color, TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);

    /// <summary>ダブルバッファを有効にする(描画のちらつき防止)。</summary>
    public static void DoubleBuffer(Control c)
        => typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(c, true);
}
