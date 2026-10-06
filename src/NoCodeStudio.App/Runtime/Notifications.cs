using System.Diagnostics;
using NoCodeStudio.Core.Notify;

namespace NoCodeStudio.App.Runtime;

/// <summary>
/// 画面を開いている間の通知の見張り役。1 分おきに定期チェックを実行し、
/// 新しい通知(デスクトップ表示あり)が来たらタスクトレイから右下に表示する。
/// </summary>
internal sealed class NotificationWatcher : IDisposable
{
    private readonly Form _owner;
    private readonly NotifyIcon? _tray;

    /// <summary>自動撮影中は利用者のデスクトップに通知を出さない。</summary>
    public static bool Suppress { get; set; }
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60_000 };
    private long _lastId;
    private bool _busy;

    /// <summary>未読数が変わったとき(ボタンの表示更新用)。</summary>
    public event EventHandler<int>? UnreadChanged;

    public NotificationWatcher(Form owner)
    {
        _owner = owner;
        try { _lastId = AppServices.Notifier.MaxId(); } catch { _lastId = 0; }
        if (Suppress) return;
        _tray = new NotifyIcon { Icon = Ui.AppIcon ?? SystemIcons.Information, Text = "ノーコード開発スタジオ(通知)", Visible = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("通知センターを開く", null, (_, _) => OpenCenter());
        menu.Items.Add("今すぐ定期チェック", null, (_, _) => Check());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenCenter();
        _tray.BalloonTipClicked += (_, _) => OpenCenter();
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        // 起動直後にも 1 回(時刻を過ぎた定期チェックを取りこぼさない)
        owner.Shown += (_, _) => owner.BeginInvoke(Check);
    }

    public void Check()
    {
        if (_busy || _tray == null) return;
        _busy = true;
        try
        {
            try { AppServices.Notifier.RunSchedule(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
            var fresh = AppServices.Notifier.NewSince(_lastId);
            if (fresh.Count > 0) _lastId = fresh.Max(f => f.Id);
            var show = fresh.Where(f => f.Desktop).ToList();
            if (show.Count == 1) _tray.ShowBalloonTip(10_000, show[0].Title, Trim(show[0].Body), ToolTipIcon.Info);
            else if (show.Count > 1) _tray.ShowBalloonTip(10_000, $"新しい通知が {show.Count} 件あります", string.Join("\n", show.TakeLast(4).Select(f => "・" + f.Title)), ToolTipIcon.Info);
            UnreadChanged?.Invoke(this, AppServices.Notifier.UnreadCount());
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { _busy = false; }
    }

    private static string Trim(string s) => s.Length > 200 ? s[..200] + "…" : s.Length == 0 ? " " : s;

    public void OpenCenter()
    {
        var open = Application.OpenForms.OfType<NotificationCenterForm>().FirstOrDefault();
        if (open != null) { open.Activate(); open.Reload(); return; }
        var f = new NotificationCenterForm();
        f.FormClosed += (_, _) => UnreadChanged?.Invoke(this, AppServices.Notifier.UnreadCount());
        f.Show(_owner);
    }

    public void Dispose()
    {
        _timer.Dispose();
        if (_tray == null) return;
        _tray.Visible = false;
        _tray.Dispose();
    }
}

/// <summary>通知センター。届いた通知の一覧・本文・送り先の結果を見て、既読にしたり元のレコードを開いたりする。</summary>
internal sealed class NotificationCenterForm : Form
{
    private readonly DataGridView _grid = new();
    private readonly TextBox _detail = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.White, Font = new Font(Ui.FontName, 10f) };
    private readonly ToolStripButton _unreadOnly = new("未読のみ") { CheckOnClick = true };
    private readonly ToolStripStatusLabel _status = new();
    private List<NotificationRecord> _items = [];

    public NotificationCenterForm()
    {
        Text = "通知センター";
        Icon = Ui.AppIcon;
        Size = new Size(1060, 640);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Ui.FontName, 9f);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AutoGenerateColumns = false;
        foreach (var (name, head, w) in new[] { ("CreatedAt", "日時", 130), ("AppName", "アプリ", 150), ("RuleName", "通知名", 140), ("Title", "タイトル", 300), ("Delivery", "送り先・結果", 280) })
            _grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = name, HeaderText = head, Width = w, DefaultCellStyle = name == "CreatedAt" ? new DataGridViewCellStyle { Format = "yyyy/MM/dd HH:mm" } : null! });
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _items.Count || e.CellStyle == null) return;
            var it = _items[e.RowIndex];
            if (!it.IsRead) e.CellStyle.Font = new Font(_grid.Font, FontStyle.Bold);
            if (e.ColumnIndex == 4 && it.Delivery.Contains("失敗")) e.CellStyle.ForeColor = Ui.Danger;
        };
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenRecord(); };
        Ui.DoubleBuffer(_grid);
        _unreadOnly.CheckedChanged += (_, _) => Reload();
        var ts = Ui.ToolStrip(
            _unreadOnly,
            Ui.Button("⟳ 更新", (_, _) => Reload()),
            new ToolStripSeparator(),
            Ui.Button("既読にする", (_, _) => Mark(true)),
            Ui.Button("未読に戻す", (_, _) => Mark(false)),
            Ui.Button("すべて既読", (_, _) => { AppServices.Notifier.MarkAllRead(); Reload(); }),
            Ui.Button("削除", (_, _) => DeleteSelected()),
            new ToolStripSeparator(),
            Ui.Button("元のレコードを開く", (_, _) => OpenRecord(), "この通知のレコードを入力画面で開きます(ダブルクリックでも可)"));
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(_detail);
        var ss = new StatusStrip();
        ss.Items.Add(_status);
        Controls.Add(split);
        Controls.Add(ts);
        Controls.Add(ss);
        Load += (_, _) => { split.SplitterDistance = Math.Max(100, split.Height - 200); };
        Reload();
    }

    public void Reload()
    {
        _items = AppServices.Notifier.List(_unreadOnly.Checked);
        _grid.DataSource = null;
        _grid.DataSource = _items;
        _status.Text = $"{_items.Count} 件表示  未読 {AppServices.Notifier.UnreadCount()} 件";
        ShowDetail();
    }

    private List<NotificationRecord> Selected()
        => _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem).OfType<NotificationRecord>().ToList();

    private void ShowDetail()
    {
        var it = Selected().FirstOrDefault();
        _detail.Text = it == null ? "" : $"{it.Title}\r\n{new string('─', 40)}\r\n{it.Body.Replace("\n", "\r\n")}\r\n\r\nアプリ: {it.AppName} / 通知: {it.RuleName} / レコード ID: {it.RecordId}\r\n送り先・結果: {it.Delivery}\r\n日時: {it.CreatedAt:yyyy/MM/dd HH:mm:ss}";
    }

    private void Mark(bool read)
    {
        AppServices.Notifier.MarkRead(Selected().Select(s => s.Id), read);
        Reload();
    }

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0 || !Ui.Confirm(this, $"{sel.Count} 件の通知を削除しますか?")) return;
        AppServices.Notifier.Delete(sel.Select(s => s.Id));
        Reload();
    }

    private void OpenRecord()
    {
        var it = Selected().FirstOrDefault();
        if (it == null) return;
        try
        {
            AppServices.Notifier.MarkRead([it.Id]);
            if (it.RecordId == null) { Reload(); return; }
            var app = AppServices.Repo.LoadApp(it.AppId);
            var form = AppServices.Repo.ListDesigns(app.Id, DesignRecord.Form)
                .Select(d => AppServices.Repo.LoadDesign<FormDef>(app.Id, DesignRecord.Form, d.Name))
                .FirstOrDefault(f => f?.TableKey == it.TableKey);
            if (form == null) { Ui.Info(this, "このテーブルの画面がありません(スタジオで画面を作ると開けます)。"); return; }
            if (AppServices.Data.Get(app, app.Table(it.TableKey)!, it.RecordId.Value) == null) { Ui.Info(this, "レコードは既に削除されています。"); Reload(); return; }
            new RuntimeFormWindow(app, form, it.RecordId).Show(this);
            Reload();
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }
}

/// <summary>通知の設定(メール送信の SMTP と、PC で画面を開いていないときの定期チェック)。</summary>
internal sealed class NotifySettingsForm : Form
{
    public const string TaskName = "NoCodeStudio 通知チェック";

    public NotifySettingsForm()
    {
        Text = "通知の設定";
        Icon = Ui.AppIcon;
        ClientSize = new Size(560, 470);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = new Font(Ui.FontName, 9f);
        var s = AppServices.Notifier.LoadSmtp();
        var y = 16;
        Label L(string t, int x, int yy, bool bold = false) { var l = new Label { Text = t, Location = new Point(x, yy + 3), AutoSize = true, Font = bold ? new Font(Font, FontStyle.Bold) : Font }; Controls.Add(l); return l; }
        TextBox T(string v, int x, int yy, int w, bool pw = false) { var t = new TextBox { Text = v, Location = new Point(x, yy), Width = w, UseSystemPasswordChar = pw }; Controls.Add(t); return t; }
        L("メール送信(SMTP)", 16, y, true); y += 28;
        L("SMTP サーバー", 24, y); var host = T(s.Host, 150, y, 250);
        L("ポート", 412, y); var port = new NumericUpDown { Location = new Point(460, y), Width = 76, Minimum = 1, Maximum = 65535, Value = s.Port }; Controls.Add(port); y += 30;
        var ssl = new CheckBox { Text = "STARTTLS で暗号化する(587 番など。465 番の SSL 直結は非対応)", Location = new Point(150, y), AutoSize = true, Checked = s.Ssl }; Controls.Add(ssl); y += 28;
        L("差出人アドレス", 24, y); var from = T(s.From, 150, y, 386); y += 30;
        L("ユーザー名", 24, y); var user = T(s.User, 150, y, 386); y += 30;
        L("パスワード", 24, y); var pass = T(s.Password, 150, y, 386, true); y += 30;
        L("パスワードはこの Windows ユーザーだけが読める形で暗号化して保存します。", 150, y).ForeColor = Ui.TextMuted; y += 28;
        L("テスト送信先", 24, y); var testTo = T("", 150, y, 280);
        var test = new Button { Text = "テスト送信", Location = new Point(440, y - 2), Width = 96, Height = 26 }; Controls.Add(test); y += 44;

        SmtpSettings Read() => new() { Host = host.Text.Trim(), Port = (int)port.Value, Ssl = ssl.Checked, From = from.Text.Trim(), User = user.Text.Trim(), Password = pass.Text };
        test.Click += async (_, _) =>
        {
            if (testTo.Text.Trim().Length == 0) { Ui.Info(this, "テスト送信先のアドレスを入れてください。"); return; }
            AppServices.Notifier.SaveSmtp(Read());
            test.Enabled = false;
            try
            {
                await AppServices.Notifier.SendMail(testTo.Text.Trim(), "[ノーコード開発スタジオ] テストメール", "メール通知の設定は正常です。");
                Ui.Info(this, "送信しました。受信を確認してください。");
            }
            catch (Exception ex) { Ui.Error(this, new InvalidOperationException("送信できませんでした: " + (ex.InnerException?.Message ?? ex.Message))); }
            finally { test.Enabled = true; }
        };

        L("画面を開いていないときの定期チェック", 16, y, true); y += 26;
        L("スタジオか実行画面を開いている間は 1 分おきに自動でチェックします。\n閉じている間も動かすには、Windows のタスクに登録します(15 分おき)。", 24, y).ForeColor = Ui.TextSecondary; y += 40;
        var reg = new Button { Text = "Windows のタスクに登録", Location = new Point(24, y), Width = 180, Height = 28 };
        var unreg = new Button { Text = "登録を解除", Location = new Point(212, y), Width = 110, Height = 28 };
        var state = new Label { Location = new Point(332, y + 6), AutoSize = true, ForeColor = Ui.TextSecondary };
        Controls.AddRange([reg, unreg, state]);
        void Refresh() => state.Text = TaskExists() ? "登録済み" : "未登録";
        reg.Click += (_, _) =>
        {
            var exe = Environment.ProcessPath!;
            var (code, msg) = Schtasks($"/Create /F /SC MINUTE /MO 15 /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --notify-check\"");
            if (code != 0) Ui.Error(this, new InvalidOperationException(msg)); else Ui.Info(this, "登録しました。15 分おきに定期チェックが動きます。");
            Refresh();
        };
        unreg.Click += (_, _) =>
        {
            var (code, msg) = Schtasks($"/Delete /F /TN \"{TaskName}\"");
            if (code != 0) Ui.Error(this, new InvalidOperationException(msg));
            Refresh();
        };
        Refresh();

        var ok = new Button { Text = "保存", Location = new Point(360, ClientSize.Height - 44), Width = 84, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "閉じる", Location = new Point(452, ClientSize.Height - 44), Width = 84, Height = 30, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => AppServices.Notifier.SaveSmtp(Read());
        Controls.AddRange([ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private static bool TaskExists() => Schtasks($"/Query /TN \"{TaskName}\"").Code == 0;

    private static (int Code, string Message) Schtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
