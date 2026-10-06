namespace NoCodeStudio.App.Runtime;

/// <summary>作ったアプリを利用者として使う入口。画面・レポート・ダッシュボードをタイルで並べる。</summary>
internal sealed class AppRunnerForm : Form
{
    private readonly AppDef _app;
    private readonly NotificationWatcher _watcher;
    private readonly FlowLayoutPanel _flow = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 8, 24, 24), BackColor = Ui.Surface };

    public AppRunnerForm(AppDef app)
    {
        _app = app;
        Text = app.Name;
        Icon = Ui.AppIcon;
        Size = new Size(900, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font(Ui.FontName, 9f);
        BackColor = Ui.Surface;
        var head = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = Ui.Accent };
        head.Controls.Add(new Label { Text = app.Name, ForeColor = Color.White, Font = new Font(Ui.FontName, 16f, FontStyle.Bold), Location = new Point(24, 14), AutoSize = true });
        head.Controls.Add(new Label { Text = app.Description, ForeColor = Color.FromArgb(0xDD, 0xE8, 0xF8), Location = new Point(26, 52), AutoSize = true, MaximumSize = new Size(840, 0) });
        var refresh = new LinkLabel { Text = "最新の定義を読み直す", LinkColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right, AutoSize = true };
        refresh.Location = new Point(head.Width - 160, 16);
        refresh.LinkClicked += (_, _) => Build();
        head.Resize += (_, _) => refresh.Left = head.Width - refresh.Width - 20;
        head.Controls.Add(refresh);
        var bell = new LinkLabel { Text = "🔔 通知センター", LinkColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right, AutoSize = true };
        bell.Location = new Point(head.Width - 160, 46);
        head.Resize += (_, _) => bell.Left = head.Width - bell.Width - 20;
        head.Controls.Add(bell);
        _watcher = new NotificationWatcher(this);
        _watcher.UnreadChanged += (_, n) => bell.Text = n > 0 ? $"🔔 通知センター({n})" : "🔔 通知センター";
        bell.LinkClicked += (_, _) => _watcher.OpenCenter();
        FormClosed += (_, _) => { AppServices.Notifier.WaitPending(TimeSpan.FromSeconds(10)); _watcher.Dispose(); };
        Controls.Add(_flow);
        Controls.Add(head);
        Build();
    }

    private void Build()
    {
        _flow.SuspendLayout();
        _flow.Controls.Clear();
        Section("画面", DesignRecord.Form, "▤", Color.FromArgb(0x2a, 0x78, 0xd6), name =>
        {
            var f = AppServices.Repo.LoadDesign<FormDef>(_app.Id, DesignRecord.Form, name)!;
            new RuntimeFormWindow(Fresh(), f).Show(this);
        });
        Section("レポート", DesignRecord.Report, "▧", Color.FromArgb(0x1b, 0x8f, 0x63), name =>
        {
            var r = AppServices.Repo.LoadDesign<ReportDef>(_app.Id, DesignRecord.Report, name)!;
            new ReportPreviewForm(Fresh(), r).Show(this);
        });
        Section("ダッシュボード", DesignRecord.Dashboard, "◔", Color.FromArgb(0xc0, 0x55, 0x22), name =>
        {
            var d = AppServices.Repo.LoadDesign<DashboardDef>(_app.Id, DesignRecord.Dashboard, name)!;
            new DashboardViewerForm(Fresh(), d).Show(this);
        });
        _flow.ResumeLayout();
    }

    private AppDef Fresh() => AppServices.Repo.LoadApp(_app.Id);

    private void Section(string title, string kind, string glyph, Color color, Action<string> open)
    {
        var items = AppServices.Repo.ListDesigns(_app.Id, kind);
        var label = new Label { Text = $"{title}({items.Count})", Font = new Font(Ui.FontName, 11f, FontStyle.Bold), ForeColor = Ui.TextPrimary, AutoSize = false, Width = 820, Height = 36, TextAlign = ContentAlignment.BottomLeft };
        _flow.SetFlowBreak(label, true);
        _flow.Controls.Add(label);
        if (items.Count == 0)
        {
            var none = new Label { Text = "まだありません(スタジオで作成してください)", ForeColor = Ui.TextMuted, AutoSize = true, Margin = new Padding(4, 4, 0, 8) };
            _flow.Controls.Add(none);
            _flow.SetFlowBreak(none, true);
            return;
        }
        Control? last = null;
        foreach (var d in items)
        {
            var name = d.Name;
            var tile = new Button
            {
                Text = $"{glyph}\n{name}", Width = 180, Height = 92, FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = Ui.TextPrimary,
                Font = new Font(Ui.FontName, 10f), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(4, 4, 12, 12), Cursor = Cursors.Hand,
            };
            tile.FlatAppearance.BorderColor = Ui.Border;
            tile.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF0, 0xF5, 0xFC);
            tile.Paint += (_, e) => { using var b = new SolidBrush(color); e.Graphics.FillRectangle(b, 0, 0, tile.Width, 4); };
            tile.Click += (_, _) =>
            {
                try { open(name); }
                catch (Exception ex) { Ui.Error(this, ex); }
            };
            _flow.Controls.Add(tile);
            last = tile;
        }
        if (last != null) _flow.SetFlowBreak(last, true);
    }
}
