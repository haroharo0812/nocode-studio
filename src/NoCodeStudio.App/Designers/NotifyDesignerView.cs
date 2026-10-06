using System.Text.Json;
using NoCodeStudio.App.Controls;
using NoCodeStudio.Core.Notify;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.App.Designers;

/// <summary>
/// 通知ルールの設計。右でテーブル・きっかけ・条件・送り先を選び、
/// 左の項目をタイトル・本文へドラッグすると {項目} が差し込まれる(送るときに実際の値になる)。
/// 下のプレビューは条件に合う最初のレコードで作った実際の文面。
/// </summary>
internal sealed class NotifyDesignerView : DesignerBase
{
    private readonly PropertyGrid _props = NewPropertyGrid();
    private readonly FieldList _fields = new("項目(タイトル・本文へドラッグ)");
    private readonly TextBox _title = new() { Font = new Font(Ui.FontName, 10.5f), AllowDrop = true };
    private readonly TextBox _body = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font(Ui.FontName, 10f), AllowDrop = true, AcceptsReturn = true };
    private readonly TextBox _preview = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, Font = new Font(Ui.FontName, 10f) };
    private readonly Label _previewHead = new() { AutoSize = false, Height = 22, ForeColor = Ui.TextSecondary, Dock = DockStyle.Top };
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 500 };
    private TextBox _lastFocus;
    private string _savedName;
    private bool _loading;

    public NotifyDef Def { get; private set; }
    public override string Title => "通知: " + Def.Name;

    public NotifyDesignerView(AppDef app, NotifyDef def) : base(app)
    {
        Def = def;
        _savedName = def.Name;
        _lastFocus = _body;
        _fields.FieldActivated += (_, p) => Insert(_lastFocus, p, _lastFocus.SelectionStart);
        foreach (var tb in new[] { _title, _body })
        {
            var box = tb;
            box.Enter += (_, _) => _lastFocus = box;
            box.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DesignCanvas.FieldFormat) == true ? DragDropEffects.Copy : DragDropEffects.None;
            box.DragOver += (_, e) =>
            {
                if (e.Data?.GetDataPresent(DesignCanvas.FieldFormat) != true) return;
                box.Focus();
                var i = box.GetCharIndexFromPosition(box.PointToClient(new Point(e.X, e.Y)));
                box.SelectionStart = Math.Min(box.TextLength, i + (i == box.TextLength - 1 ? 1 : 0));
                box.SelectionLength = 0;
            };
            box.DragDrop += (_, e) => { if (e.Data?.GetData(DesignCanvas.FieldFormat) is string p) Insert(box, p, box.SelectionStart); };
            box.TextChanged += (_, _) =>
            {
                if (_loading) return;
                Def.Title = _title.Text;
                Def.Body = _body.Text.Replace("\r\n", "\n");
                Commit();
                Schedule();
            };
        }
        _props.PropertyValueChanged += (_, e) =>
        {
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(NotifyDef.TableName)) RefreshFields();
            Commit();
            Schedule();
        };
        _refresh.Tick += (_, _) => { _refresh.Stop(); UpdatePreview(); };

        var center = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(16, 12, 16, 12), BackColor = Ui.Surface };
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        Label Head(string s) => new() { Text = s, Dock = DockStyle.Fill, Font = new Font(Ui.FontName, 9.5f, FontStyle.Bold), ForeColor = Ui.TextPrimary, TextAlign = ContentAlignment.BottomLeft };
        _title.Dock = DockStyle.Fill;
        _body.Dock = DockStyle.Fill;
        center.Controls.Add(Head("タイトル(メールの件名・通知の見出し)"), 0, 0);
        center.Controls.Add(_title, 0, 1);
        center.Controls.Add(Head("本文"), 0, 2);
        center.Controls.Add(_body, 0, 3);
        center.Controls.Add(new Label
        {
            Dock = DockStyle.Fill, ForeColor = Ui.TextSecondary, TextAlign = ContentAlignment.MiddleLeft,
            Text = "左の項目をドラッグすると {項目} が入ります(ダブルクリックでも可)。ほかに {ID} {今日} {現在} {通知名} {テーブル} が使えます。\n条件の日付には「今日」「今日+3」「3日後」「7日前」「今月」などが使えます。",
        }, 0, 4);
        var previewBox = new Panel { Dock = DockStyle.Fill };
        _preview.Dock = DockStyle.Fill;
        previewBox.Controls.Add(_preview);
        previewBox.Controls.Add(_previewHead);
        center.Controls.Add(previewBox, 0, 5);

        var top = Ui.ToolStrip(
            Ui.Button("💾 保存", (_, _) => Save(), null, Keys.Control | Keys.S),
            Ui.Button("条件に合うレコード", (_, _) => ShowMatches(), "いま条件に合うレコードの一覧を表示します"),
            Ui.Button("✉ テスト送信", (_, _) => TestSend(), "プレビューの内容を、設定した送り先へ実際に送ります(通知センターにも記録)"),
            Ui.Button("▶ 今すぐ定期チェック", (_, _) => RunNow(), "毎日のチェックを今すぐ実行します(まだ通知していないレコードだけ)"),
            new ToolStripSeparator(),
            Ui.Button("↶ 元に戻す", (_, _) => Undo(), null, Keys.Control | Keys.Z),
            Ui.Button("↷ やり直し", (_, _) => Redo(), null, Keys.Control | Keys.Y));
        _props.Dock = DockStyle.Fill;
        Layout3(_fields, center, _props, top, 230, 340);
        LoadTexts();
        RefreshFields();
        ResetUndo();
        _props.SelectedObject = Def;
        UpdatePreview();
    }

    private void LoadTexts()
    {
        _loading = true;
        _title.Text = Def.Title;
        _body.Text = Def.Body.Replace("\r\n", "\n").Replace("\n", "\r\n");
        _loading = false;
    }

    private void RefreshFields()
    {
        DesignContext.Set(App, Def.TableKey, 2);
        var t = App.Table(Def.TableKey);
        _fields.SetFields(t == null ? [] : FieldCatalog.Fields(App, t, 2));
        _fields.Title = t == null ? "項目(先にテーブルを選択)" : $"「{t}」の項目(ドラッグで差し込み)";
    }

    private void Insert(TextBox box, string path, int at)
    {
        var t = App.Table(Def.TableKey);
        var f = t == null ? null : FieldCatalog.Resolve(App, t, path);
        if (f == null) return;
        var token = "{" + f.Display + "}";
        at = Math.Clamp(at, 0, box.TextLength);
        box.Text = box.Text.Insert(at, token);
        box.SelectionStart = at + token.Length;
        box.Focus();
    }

    private void Schedule()
    {
        _refresh.Stop();
        _refresh.Start();
    }

    private (int? Id, int Count) FirstMatch()
    {
        var t = App.Table(Def.TableKey);
        if (t == null) return (null, 0);
        var ids = AppServices.Notifier.MatchingIds(App, t, Def.Filters, 1000);
        return (ids.Count > 0 ? ids[0] : null, ids.Count);
    }

    private void UpdatePreview()
    {
        try
        {
            var t = App.Table(Def.TableKey);
            if (t == null) { _previewHead.Text = "プレビュー: 右の「テーブル」を選んでください"; _preview.Text = ""; return; }
            var (id, count) = FirstMatch();
            var (title, body) = AppServices.Notifier.Render(App, t, id, Def);
            _previewHead.Text = id == null ? "プレビュー: いま条件に合うレコードはありません(項目は空で表示)"
                : $"プレビュー: 条件に合うレコード {count}{(count >= 1000 ? " 件以上" : " 件")} のうち ID {id}";
            _preview.Text = $"件名: {title}\r\n\r\n{body.Replace("\n", "\r\n")}";
        }
        catch (Exception ex)
        {
            _previewHead.Text = "プレビューを作れません";
            _preview.Text = ex.Message;
        }
    }

    private void ShowMatches()
    {
        var t = App.Table(Def.TableKey);
        if (t == null) return;
        try
        {
            var ids = AppServices.Notifier.MatchingIds(App, t, Def.Filters, 1000);
            var dt = AppServices.Data.List(App, t, null, 1000);
            var set = ids.ToHashSet();
            foreach (var r in dt.Select().Where(r => !set.Contains((int)r["Id"]))) r.Delete();
            dt.AcceptChanges();
            using var f = new Form { Text = $"条件に合う {t} ({ids.Count} 件)", Size = new Size(900, 520), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
            var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, DataSource = dt, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, BackgroundColor = Color.White };
            grid.DataBindingComplete += (_, _) => Runtime.RuntimeFormWindow.ConfigureGrid(grid, t, null);
            f.Controls.Add(grid);
            f.ShowDialog(FindForm());
        }
        catch (Exception ex) { Ui.Error(FindForm(), ex); }
    }

    private void TestSend()
    {
        var t = App.Table(Def.TableKey);
        if (t == null) { Ui.Info(FindForm(), "先にテーブルを選んでください。"); return; }
        try
        {
            Cursor = Cursors.WaitCursor;
            var (id, _) = FirstMatch();
            var (title, body) = AppServices.Notifier.Render(App, t, id, Def);
            var rule = JsonSerializer.Deserialize<NotifyDef>(JsonSerializer.Serialize(Def, AppRepository.Json), AppRepository.Json)!;
            rule.Name = Def.Name + "(テスト)";
            var nid = AppServices.Notifier.Raise(App, t, id, rule, "[テスト] " + title, body);
            AppServices.Notifier.WaitPending(TimeSpan.FromSeconds(30));
            var rec = AppServices.Notifier.List(false, 50).FirstOrDefault(x => x.Id == nid);
            Ui.Info(FindForm(), "テスト通知を作りました。\n\n送り先と結果: " + (rec?.Delivery ?? ""));
        }
        catch (Exception ex) { Ui.Error(FindForm(), ex); }
        finally { Cursor = Cursors.Default; }
    }

    private void RunNow()
    {
        if (Def.Trigger != NotifyTrigger.Schedule) { Ui.Info(FindForm(), "「きっかけ」が「毎日決まった時刻にチェック」の通知で使えます。追加・更新・削除の通知は、そのときに自動で送られます。"); return; }
        if (Dirty && !Save()) return;
        try
        {
            var n = AppServices.Notifier.RunSchedule(force: true, onlyApp: App.Id, onlyRule: Def.Name);
            Ui.Info(FindForm(), n == 0 ? "新しく通知するレコードはありませんでした(通知済みのレコードは対象外)。" : $"{n} 件を通知しました。通知センターで確認できます。");
        }
        catch (Exception ex) { Ui.Error(FindForm(), ex); }
    }

    protected override bool DoSave()
    {
        if (string.IsNullOrWhiteSpace(Def.Name)) throw new ValidationException(["通知名を入れてください"]);
        var t = App.Table(Def.TableKey) ?? throw new ValidationException(["テーブルを選んでください(右のプロパティ)"]);
        var errors = new List<string>();
        if (Def.Trigger == NotifyTrigger.Schedule && !TimeSpan.TryParse(Def.ScheduleTime, out _)) errors.Add("チェック時刻は 08:30 のように入れてください");
        if (Def.Email && Def.EmailTo.Trim().Length == 0) errors.Add("メールの宛先を入れてください");
        if (Def.Webhook && !Uri.TryCreate(Def.WebhookUrl.Trim(), UriKind.Absolute, out _)) errors.Add("Webhook の URL を入れてください");
        if (!string.IsNullOrEmpty(Def.WatchField) && t.Column(Def.WatchField) == null) errors.Add("変化を見る項目は、このテーブル自身の項目を選んでください");
        try { new SqlSource(App, t).Where(Def.Filters); }
        catch (Exception ex) { errors.Add("条件: " + ex.Message); }
        if (errors.Count > 0) throw new ValidationException(errors);
        AppServices.Repo.SaveDesign(App.Id, DesignRecord.Notify, Def.Name, Def, _savedName);
        _savedName = Def.Name;
        return true;
    }

    protected override object UndoState => Def;

    protected override void RestoreUndo(string json)
    {
        Def = JsonSerializer.Deserialize<NotifyDef>(json, AppRepository.Json)!;
        LoadTexts();
        RefreshFields();
        _props.SelectedObject = Def;
        UpdatePreview();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
