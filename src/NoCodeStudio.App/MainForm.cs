using System.Text;
using NoCodeStudio.App.Designers;
using NoCodeStudio.App.Runtime;

namespace NoCodeStudio.App;

/// <summary>
/// スタジオ(設計画面)。左のツリーで「DB設計 / データ / 画面 / レポート / ダッシュボード」を選び、中央で作る。
/// </summary>
internal sealed class MainForm : Form
{
    private readonly ToolStripComboBox _apps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly TreeView _tree = new() { Dock = DockStyle.Left, Width = 250, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, FullRowSelect = true, ItemHeight = 24, Indent = 16 };
    private readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Ui.Surface };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _caption = new() { Dock = DockStyle.Top, Height = 34, Font = new Font(Ui.FontName, 11f, FontStyle.Bold), ForeColor = Ui.TextPrimary, Padding = new Padding(12, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White };
    private readonly NotificationWatcher _watcher;
    private readonly ToolStripButton _bell;
    private AppDef? _app;
    private Control? _current;
    private TreeNode? _currentNode;
    private bool _switching;

    public const string KindDb = "db", KindData = "data";

    // TreeView は NodeFont を太字にすると文字が切れるため、ツリー自体を太字にして子ノードを標準に戻す
    private static readonly Font BoldFont = new(Ui.FontName, 9.5f, FontStyle.Bold);
    private static readonly Font NormalFont = new(Ui.FontName, 9.5f);

    public MainForm()
    {
        Text = "ノーコード開発スタジオ";
        Icon = Ui.AppIcon;
        Size = new Size(1500, 920);
        MinimumSize = new Size(1000, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font(Ui.FontName, 9f);
        BackColor = Ui.Surface;
        KeyPreview = true;

        _watcher = new NotificationWatcher(this);
        _bell = Ui.Button("🔔 通知センター", (_, _) => _watcher.OpenCenter(), "届いた通知の一覧");
        _watcher.UnreadChanged += (_, n) => _bell.Text = n > 0 ? $"🔔 通知センター({n})" : "🔔 通知センター";
        _apps.SelectedIndexChanged += (_, _) => { if (!_switching && _apps.SelectedItem is AppDef a) OpenApp(a.Id); };
        var ts = Ui.ToolStrip(
            new ToolStripLabel("アプリ:"), _apps,
            Ui.Button("＋ 新しいアプリ", (_, _) => NewApp()),
            Ui.Button("名前・説明", (_, _) => RenameApp()),
            Ui.Button("削除", (_, _) => DeleteApp()),
            new ToolStripSeparator(),
            Ui.Button("書き出し", (_, _) => ExportApp(), "アプリの定義(とデータ)を JSON ファイルに保存します"),
            Ui.Button("読み込み", (_, _) => ImportApp(), "書き出した JSON から新しいアプリを作ります"),
            new ToolStripSeparator(),
            Ui.Button("▶ アプリを実行", (_, _) => RunApp(), "作ったアプリを利用者の画面で開きます", Keys.F5),
            Ui.Button("デスクトップにショートカット", (_, _) => CreateShortcut(), "このアプリだけを開くショートカットを作ります"),
            new ToolStripSeparator(),
            _bell,
            Ui.Button("通知の設定", (_, _) => { using var f = new NotifySettingsForm(); f.ShowDialog(this); }, "メール送信(SMTP)と定期チェックの設定"));
        ts.Font = new Font(Ui.FontName, 9.5f);

        _tree.NodeMouseClick += (_, e) => { if (e.Button == MouseButtons.Right) _tree.SelectedNode = e.Node; };
        _tree.BeforeSelect += (_, e) => { if (!_switching && e.Node?.Tag is NodeTag && !ConfirmLeave()) e.Cancel = true; };
        _tree.AfterSelect += (_, e) => { if (!_switching && e.Node?.Tag is NodeTag t) Open(t, e.Node); };
        _tree.ContextMenuStrip = BuildTreeMenu();
        _tree.Font = BoldFont;

        var ss = new StatusStrip();
        ss.Items.Add(_status);
        ss.Items.Add(new ToolStripStatusLabel(ConnectionLabel()) { ForeColor = Ui.TextMuted });

        _host.Controls.Add(Welcome());
        var center = new Panel { Dock = DockStyle.Fill };
        center.Controls.Add(_host);
        center.Controls.Add(_caption);
        Controls.Add(center);
        Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 4, BackColor = Ui.Border });
        Controls.Add(_tree);
        Controls.Add(ts);
        Controls.Add(ss);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F5) { RunApp(); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.S && _current is DesignerBase d) { d.Save(); e.Handled = true; }
        };
        FormClosing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };
        FormClosed += (_, _) => { AppServices.Notifier.WaitPending(TimeSpan.FromSeconds(10)); _watcher.Dispose(); };
        ReloadApps(null);
    }

    private static string ConnectionLabel()
    {
        try
        {
            var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(AppServices.Settings.ConnectionString);
            return $"{b.DataSource} / {b.InitialCatalog}";
        }
        catch { return ""; }
    }

    public sealed record NodeTag(string Kind, string Name);

    public AppDef? CurrentApp => _app;
    public Control? CurrentView => _current;

    // ─────────── アプリ ───────────

    private void ReloadApps(int? select)
    {
        _switching = true;
        _apps.Items.Clear();
        var list = AppServices.Repo.ListApps();
        foreach (var a in list) _apps.Items.Add(a);
        _switching = false;
        var target = list.FirstOrDefault(a => a.Id == select) ?? list.FirstOrDefault();
        if (target != null) _apps.SelectedItem = list.First(a => a.Id == target.Id);
        else { _app = null; _tree.Nodes.Clear(); ShowView(Welcome(), "ようこそ"); }
    }

    private void OpenApp(int id)
    {
        if (!ConfirmLeave()) return;
        _app = AppServices.Repo.LoadApp(id);
        AppServices.BindDesignNames(_app);
        Text = $"{_app.Name} - ノーコード開発スタジオ";
        RebuildTree(null);
        ShowView(Welcome(), _app.Name);
        _status.Text = $"アプリ「{_app.Name}」 テーブル {_app.Tables.Count}";
    }

    private void RebuildTree(NodeTag? select)
    {
        if (_app == null) return;
        _switching = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        var db = new TreeNode("🗄  DB設計(テーブル・項目)") { Tag = new NodeTag(KindDb, ""), NodeFont = BoldFont };
        _tree.Nodes.Add(db);
        var data = new TreeNode("📋  データ") { NodeFont = BoldFont };
        foreach (var t in _app.Tables) data.Nodes.Add(new TreeNode(t.ToString() + (t.AppliedName == null ? "(未反映)" : "")) { Tag = new NodeTag(KindData, t.Key), NodeFont = NormalFont });
        _tree.Nodes.Add(data);
        foreach (var (kind, label) in new[] { (DesignRecord.Form, "🖥  画面"), (DesignRecord.Report, "📄  レポート"), (DesignRecord.Dashboard, "📊  ダッシュボード(BI)"), (DesignRecord.Notify, "🔔  通知") })
        {
            var g = new TreeNode(label) { Tag = kind, NodeFont = BoldFont };
            foreach (var d in AppServices.Repo.ListDesigns(_app.Id, kind)) g.Nodes.Add(new TreeNode(d.Name) { Tag = new NodeTag(kind, d.Name), NodeFont = NormalFont });
            g.Nodes.Add(new TreeNode("＋ 新規作成…") { Tag = "new:" + kind, ForeColor = Ui.Accent, NodeFont = NormalFont });
            _tree.Nodes.Add(g);
        }
        _tree.ExpandAll();
        TreeNode? sel = null;
        if (select != null)
            foreach (var n in All(_tree.Nodes))
                if (n.Tag is NodeTag nt && nt == select) sel = n;
        _tree.SelectedNode = sel;
        _currentNode = sel;
        _tree.EndUpdate();
        _switching = false;
    }

    private static IEnumerable<TreeNode> All(TreeNodeCollection nodes)
    {
        foreach (TreeNode n in nodes)
        {
            yield return n;
            foreach (var c in All(n.Nodes)) yield return c;
        }
    }

    private void NewApp()
    {
        var name = Ui.Prompt(this, "新しいアプリ", "アプリ名");
        if (string.IsNullOrWhiteSpace(name) || !ConfirmLeave()) return;
        try
        {
            var app = AppServices.Repo.CreateApp(name);
            ReloadApps(app.Id);
            OpenNode(new NodeTag(KindDb, ""));
            Ui.Info(this, "アプリを作りました。まず DB設計 で、左のツールボックスから「テーブル」をキャンバスへドラッグしてください。");
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void RenameApp()
    {
        if (_app == null) return;
        var name = Ui.Prompt(this, "アプリ名", "アプリ名", _app.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        var desc = Ui.Prompt(this, "説明", "説明(実行画面の上に出ます)", _app.Description) ?? _app.Description;
        AppServices.Repo.RenameApp(_app.Id, name, desc);
        ReloadApps(_app.Id);
    }

    private void DeleteApp()
    {
        if (_app == null) return;
        var typed = Ui.Prompt(this, "アプリの削除", $"アプリ「{_app.Name}」と、そのテーブル・データをすべて削除します。元に戻せません。\n削除するにはアプリ名を入力してください。");
        if (typed != _app.Name) { if (typed != null) Ui.Info(this, "アプリ名が一致しないため削除しませんでした。"); return; }
        try
        {
            ShowView(Welcome(), "");
            AppServices.Repo.DeleteApp(_app.Id);
            ReloadApps(null);
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void ExportApp()
    {
        if (_app == null || !ConfirmLeave()) return;
        var withData = MessageBox.Show(this, "データも一緒に書き出しますか?\n(いいえ = 定義だけ)", "書き出し", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (withData == DialogResult.Cancel) return;
        using var dlg = new SaveFileDialog { Filter = "ノーコードアプリ (*.ncapp.json)|*.ncapp.json|JSON (*.json)|*.json", FileName = _app.Name + ".ncapp.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dlg.FileName, AppServices.Repo.Export(_app.Id, withData == DialogResult.Yes, AppServices.Data), new UTF8Encoding(false));
        _status.Text = "書き出しました: " + dlg.FileName;
    }

    private void ImportApp()
    {
        using var dlg = new OpenFileDialog { Filter = "ノーコードアプリ (*.ncapp.json;*.json)|*.ncapp.json;*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK || !ConfirmLeave()) return;
        try
        {
            Cursor = Cursors.WaitCursor;
            var app = AppServices.Repo.Import(File.ReadAllText(dlg.FileName), AppServices.Data);
            ReloadApps(app.Id);
            _status.Text = $"「{app.Name}」を読み込みました";
        }
        catch (Exception ex) { Ui.Error(this, ex); }
        finally { Cursor = Cursors.Default; }
    }

    private void RunApp()
    {
        if (_app == null) return;
        if (_current is DesignerBase { Dirty: true } d &&
            MessageBox.Show(this, "編集中の内容を保存してから実行しますか?", "確認", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes && !d.Save()) return;
        new AppRunnerForm(AppServices.Repo.LoadApp(_app.Id)).Show(this);
    }

    private void CreateShortcut()
    {
        if (_app == null) return;
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var name = string.Concat(_app.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            var path = Path.Combine(desktop, name + ".lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell が使えません");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = Environment.ProcessPath;
            lnk.Arguments = $"--run {_app.Id}";
            lnk.WorkingDirectory = AppContext.BaseDirectory;
            lnk.Description = _app.Name;
            lnk.IconLocation = Environment.ProcessPath + ",0";
            lnk.Save();
            Ui.Info(this, $"デスクトップに「{name}」を作りました。ダブルクリックするとこのアプリだけが開きます。");
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    // ─────────── ツリーとビュー ───────────

    private bool ConfirmLeave()
    {
        if (_current is not DesignerBase { Dirty: true } d) return true;
        var r = MessageBox.Show(this, $"「{d.Title}」の変更を保存しますか?", "確認", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) return d.Save();
        // 破棄: DB 設計はモデルを直接触っているので読み直す
        if (_app != null) _app = AppServices.Repo.LoadApp(_app.Id);
        d.MarkClean();
        return true;
    }

    public void OpenNode(NodeTag tag)
    {
        var node = All(_tree.Nodes).FirstOrDefault(n => n.Tag is NodeTag t && t == tag);
        if (node != null) _tree.SelectedNode = node;
        else Open(tag, null);
    }

    private void Open(object tag, TreeNode? node)
    {
        if (_app == null) return;
        if (tag is NodeTag && node != null && node == _currentNode && _current != null) return;
        try
        {
            switch (tag)
            {
                case NodeTag { Kind: KindDb }:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    ShowDesigner(new DbDesignerView(_app));
                    break;
                case NodeTag { Kind: KindData } t:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    var table = _app.Table(t.Name);
                    if (table == null) return;
                    ShowView(new DataBrowserView(_app, table), "データ: " + table);
                    break;
                case NodeTag { Kind: DesignRecord.Form } t:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    ShowDesigner(new FormDesignerView(_app, AppServices.Repo.LoadDesign<FormDef>(_app.Id, t.Kind, t.Name) ?? new FormDef { Name = t.Name }));
                    break;
                case NodeTag { Kind: DesignRecord.Report } t:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    ShowDesigner(new ReportDesignerView(_app, AppServices.Repo.LoadDesign<ReportDef>(_app.Id, t.Kind, t.Name) ?? new ReportDef { Name = t.Name }));
                    break;
                case NodeTag { Kind: DesignRecord.Dashboard } t:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    ShowDesigner(new DashboardDesignerView(_app, AppServices.Repo.LoadDesign<DashboardDef>(_app.Id, t.Kind, t.Name) ?? new DashboardDef { Name = t.Name }));
                    break;
                case NodeTag { Kind: DesignRecord.Notify } t:
                    _app = AppServices.Repo.LoadApp(_app.Id);
                    ShowDesigner(new NotifyDesignerView(_app, AppServices.Repo.LoadDesign<NotifyDef>(_app.Id, t.Kind, t.Name) ?? new NotifyDef { Name = t.Name }));
                    break;
                case string s when s.StartsWith("new:"):
                    BeginInvoke(() => CreateDesign(s[4..]));
                    return;
                default:
                    return;
            }
            _currentNode = node;
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void ShowDesigner(DesignerBase d)
    {
        d.DirtyChanged += (_, _) => _caption.Text = d.Title + (d.Dirty ? "  ●未保存" : "");
        d.Saved += (_, _) =>
        {
            _caption.Text = d.Title;
            _status.Text = $"{DateTime.Now:HH:mm:ss} 保存しました";
            if (_app != null) _app = AppServices.Repo.LoadApp(_app.Id);
            var tag = d switch
            {
                FormDesignerView f => new NodeTag(DesignRecord.Form, f.Def.Name),
                ReportDesignerView r => new NodeTag(DesignRecord.Report, r.Def.Name),
                DashboardDesignerView b => new NodeTag(DesignRecord.Dashboard, b.Def.Name),
                NotifyDesignerView n => new NodeTag(DesignRecord.Notify, n.Def.Name),
                _ => new NodeTag(KindDb, ""),
            };
            RebuildTree(tag);
        };
        ShowView(d, d.Title);
    }

    private void ShowView(Control v, string caption)
    {
        _host.SuspendLayout();
        var old = _current;
        _host.Controls.Clear();
        v.Dock = DockStyle.Fill;
        _host.Controls.Add(v);
        _host.ResumeLayout();
        _current = v;
        _caption.Text = caption;
        if (old != null && old != v) old.Dispose();
    }

    private Control Welcome()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Surface, Padding = new Padding(40) };
        var t = new Label
        {
            AutoSize = false, Dock = DockStyle.Fill, ForeColor = Ui.TextSecondary, Font = new Font(Ui.FontName, 10.5f),
            Text = """
                ノーコード開発スタジオ

                ① DB設計 ―― ツールボックスから「テーブル」や項目の型をドラッグして表を作り、「保存してDBに反映」で SQL Server に作成します。
                ② データ ―― 作ったテーブルを表形式で見て直接入力できます。CSV の取り込み・書き出しもここから。
                ③ 画面 ―― 項目一覧からドラッグすると、ラベルと入力欄が一緒に置かれます。ボタンや明細一覧(子テーブル)も置けます。
                ④ レポート ―― 明細バンドへ項目をドラッグすると見出しも自動で付きます。グループ化・小計・ページ番号つきで印刷/PDF に出せます。
                ⑤ ダッシュボード ―― グラフ部品を置き、項目をグラフへドラッグすると集計されます(数値=合計、その他=分類、Shift=系列)。

                ⑥ 通知 ―― レコードの追加・更新・削除や、毎日のチェック(例: 納期が 3 日以内)をきっかけに、通知センター・デスクトップ・メール・Teams/Slack へ知らせます。本文には項目をドラッグして差し込めます。

                ▶ アプリを実行(F5)で、作ったものを利用者の画面で動かせます。
                左のツリーから始めてください。サンプル「顧客・受注管理」で一通り試せます。
                """,
        };
        p.Controls.Add(t);
        return p;
    }

    private ContextMenuStrip BuildTreeMenu()
    {
        var m = new ContextMenuStrip();
        m.Opening += (_, e) =>
        {
            m.Items.Clear();
            var n = _tree.SelectedNode;
            if (_app == null || n == null) { e.Cancel = true; return; }
            if (n.Tag is string kind && !kind.StartsWith("new:")) m.Items.Add("新規作成…", null, (_, _) => CreateDesign(kind));
            else if (n.Tag is NodeTag { Kind: DesignRecord.Form or DesignRecord.Report or DesignRecord.Dashboard or DesignRecord.Notify } t)
            {
                m.Items.Add("実行して確認", null, (_, _) => RunDesign(t));
                m.Items.Add("名前の変更…", null, (_, _) => RenameDesign(t));
                m.Items.Add("複製", null, (_, _) => DuplicateDesign(t));
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("削除", null, (_, _) => DeleteDesign(t));
            }
            else if (n.Tag is NodeTag { Kind: KindData } dt) m.Items.Add("データを開く", null, (_, _) => Open(dt, n));
            else e.Cancel = true;
        };
        return m;
    }

    private void RunDesign(NodeTag t)
    {
        if (_app == null) return;
        var app = AppServices.Repo.LoadApp(_app.Id);
        try
        {
            switch (t.Kind)
            {
                case DesignRecord.Form: new RuntimeFormWindow(app, AppServices.Repo.LoadDesign<FormDef>(app.Id, t.Kind, t.Name)!).Show(this); break;
                case DesignRecord.Report: new ReportPreviewForm(app, AppServices.Repo.LoadDesign<ReportDef>(app.Id, t.Kind, t.Name)!).Show(this); break;
                case DesignRecord.Dashboard: new DashboardViewerForm(app, AppServices.Repo.LoadDesign<DashboardDef>(app.Id, t.Kind, t.Name)!).Show(this); break;
                default:
                    var rule = AppServices.Repo.LoadDesign<NotifyDef>(app.Id, t.Kind, t.Name)!;
                    if (rule.Trigger == NotifyTrigger.Schedule)
                    {
                        var n = AppServices.Notifier.RunSchedule(force: true, onlyApp: app.Id, onlyRule: rule.Name);
                        _watcher.Check();
                        Ui.Info(this, $"定期チェックを実行しました。新しい通知 {n} 件。");
                    }
                    _watcher.OpenCenter();
                    break;
            }
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private object? LoadAny(NodeTag t) => t.Kind switch
    {
        DesignRecord.Form => AppServices.Repo.LoadDesign<FormDef>(_app!.Id, t.Kind, t.Name),
        DesignRecord.Report => AppServices.Repo.LoadDesign<ReportDef>(_app!.Id, t.Kind, t.Name),
        DesignRecord.Notify => AppServices.Repo.LoadDesign<NotifyDef>(_app!.Id, t.Kind, t.Name),
        _ => AppServices.Repo.LoadDesign<DashboardDef>(_app!.Id, t.Kind, t.Name),
    };

    private static void SetName(object def, string name)
    {
        switch (def)
        {
            case FormDef f: f.Name = name; break;
            case ReportDef r: r.Name = name; break;
            case DashboardDef d: d.Name = name; break;
            case NotifyDef n: n.Name = name; break;
        }
    }

    private void RenameDesign(NodeTag t)
    {
        if (!ConfirmLeave()) return;
        var name = Ui.Prompt(this, "名前の変更", "新しい名前", t.Name);
        if (string.IsNullOrWhiteSpace(name) || name == t.Name || LoadAny(t) is not { } def) return;
        try
        {
            SetName(def, name);
            AppServices.Repo.SaveDesign(_app!.Id, t.Kind, name, def, t.Name);
            RebuildTree(new NodeTag(t.Kind, name));
            Open(new NodeTag(t.Kind, name), _tree.SelectedNode);
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void DuplicateDesign(NodeTag t)
    {
        if (LoadAny(t) is not { } def) return;
        var names = AppServices.Repo.ListDesigns(_app!.Id, t.Kind).Select(d => d.Name).ToHashSet();
        var name = t.Name + " のコピー";
        for (var i = 2; names.Contains(name); i++) name = $"{t.Name} のコピー{i}";
        SetName(def, name);
        AppServices.Repo.SaveDesign(_app.Id, t.Kind, name, def);
        RebuildTree(_currentNode?.Tag as NodeTag);
    }

    private void DeleteDesign(NodeTag t)
    {
        if (!Ui.Confirm(this, $"「{t.Name}」を削除しますか?(データは消えません)")) return;
        AppServices.Repo.DeleteDesign(_app!.Id, t.Kind, t.Name);
        if (_currentNode?.Tag is NodeTag cur && cur == t) { ShowView(Welcome(), _app.Name); _currentNode = null; }
        RebuildTree(_currentNode?.Tag as NodeTag);
    }

    /// <summary>新規作成ダイアログ(名前とテーブル)。</summary>
    private void CreateDesign(string kind)
    {
        if (_app == null || !ConfirmLeave()) return;
        _app = AppServices.Repo.LoadApp(_app.Id);
        var label = kind switch { DesignRecord.Form => "画面", DesignRecord.Report => "レポート", DesignRecord.Notify => "通知", _ => "ダッシュボード" };
        if (kind != DesignRecord.Dashboard && _app.Tables.Count == 0) { Ui.Info(this, "先に DB設計 でテーブルを作ってください。"); return; }
        using var f = new Form { Text = $"新しい{label}", ClientSize = new Size(420, 200), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false };
        var names = AppServices.Repo.ListDesigns(_app.Id, kind).Select(d => d.Name).ToHashSet();
        var defName = $"新しい{label}";
        for (var i = 2; names.Contains(defName); i++) defName = $"新しい{label}{i}";
        var nameBox = new TextBox { Text = defName, Location = new Point(110, 18), Width = 290 };
        var tableBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(110, 54), Width = 290 };
        foreach (var t in _app.Tables) tableBox.Items.Add(t);
        if (tableBox.Items.Count > 0) tableBox.SelectedIndex = 0;
        var auto = new CheckBox { Text = kind switch { DesignRecord.Form => "全項目を自動で配置する", DesignRecord.Notify => "タイトル・本文のひな形を入れる", _ => "一覧表の形で自動作成する" }, Checked = true, Location = new Point(110, 90), AutoSize = true };
        var ok = new Button { Text = "作成", DialogResult = DialogResult.OK, Location = new Point(230, 150), Width = 80 };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Location = new Point(320, 150), Width = 80 };
        f.Controls.AddRange([new Label { Text = "名前", Location = new Point(16, 21), AutoSize = true }, nameBox, ok, cancel]);
        if (kind != DesignRecord.Dashboard) f.Controls.AddRange([new Label { Text = "テーブル", Location = new Point(16, 57), AutoSize = true }, tableBox, auto]);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        if (f.ShowDialog(this) != DialogResult.OK) return;
        var name = nameBox.Text.Trim();
        if (name.Length == 0) return;
        if (names.Contains(name)) { Ui.Info(this, $"「{name}」は既にあります。"); return; }
        var table = tableBox.SelectedItem as TableDef;
        try
        {
            object def;
            switch (kind)
            {
                case DesignRecord.Form:
                    var fd = new FormDef { Name = name, TableKey = table!.Key };
                    if (auto.Checked)
                    {
                        var forms = AppServices.Repo.ListDesigns(_app.Id, DesignRecord.Form).Select(d => (d.Name, Def: AppServices.Repo.LoadDesign<FormDef>(_app.Id, DesignRecord.Form, d.Name))).ToList();
                        FormFactory.AutoLayout(_app, table, fd, child => forms.FirstOrDefault(x => x.Def?.TableKey == child.Key).Name);
                    }
                    def = fd;
                    break;
                case DesignRecord.Report:
                    var rd = new ReportDef { Name = name, TableKey = table!.Key };
                    if (auto.Checked)
                        ReportFactory.Tabular(_app, table, rd, table.Columns.Where(c => c.Type != FieldType.LongText).Take(7).Select(c => c.Name).ToList(), name);
                    else rd.Normalize();
                    def = rd;
                    break;
                case DesignRecord.Notify:
                    var nd = new NotifyDef { Name = name, TableKey = table!.Key };
                    if (auto.Checked)
                    {
                        var cols = table.Columns.Where(c => c.Type is not (FieldType.LongText or FieldType.YesNo)).Take(5).ToList();
                        nd.Title = "{通知名}: " + (cols.Count > 0 ? "{" + cols[0].DisplayName + "}" : "{ID}");
                        nd.Body = string.Join("\n", cols.Select(c => c.DisplayName + ": {" + c.DisplayName + "}"));
                    }
                    def = nd;
                    break;
                default:
                    def = new DashboardDef { Name = name };
                    break;
            }
            AppServices.Repo.SaveDesign(_app.Id, kind, name, def);
            RebuildTree(null);
            OpenNode(new NodeTag(kind, name));
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }
}
