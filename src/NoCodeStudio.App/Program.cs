namespace NoCodeStudio.App;

internal static class Program
{
    /// <summary>
    /// 引数なし: スタジオ(設計画面)を開く。
    /// --run &lt;アプリID&gt;: 作ったアプリだけを利用者向けに開く(デスクトップのショートカット用)。
    /// --shots &lt;フォルダ&gt;: 全画面を自動で開いて PNG に保存して終了する(動作確認用)。
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Ui.Error(null, e.Exception);
        var settings = AppSettings.Load();
        AppServices.Init(settings);

        try
        {
            DbInitializer.EnsureDatabase(settings.ConnectionString);
        }
        catch (Exception ex)
        {
            MessageBox.Show("データベースを準備できませんでした。SQL Server(.\\SQLEXPRESS)が起動しているか、appsettings.json の接続文字列を確認してください。\n\n" + ex.Message,
                "起動エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        var shot = Array.IndexOf(args, "--shots");
        if (shot >= 0)
            return ScreenShots.Run(shot + 1 < args.Length ? args[shot + 1] : Path.Combine(AppContext.BaseDirectory, "shots"));

        // Windows のタスクから定期的に呼ばれる: 時刻が来た定期チェックを実行して終了する
        if (args.Contains("--notify-check")) return NotifyCheck();

        var run = Array.IndexOf(args, "--run");
        if (run >= 0 && run + 1 < args.Length && int.TryParse(args[run + 1], out var appId))
        {
            AppDef app;
            try { app = AppServices.Repo.LoadApp(appId); }
            catch (Exception ex) { Ui.Error(null, ex); return 1; }
            Application.Run(new Runtime.AppRunnerForm(app));
            return 0;
        }

        Application.Run(new MainForm());
        return 0;
    }

    private static int NotifyCheck()
    {
        var before = AppServices.Notifier.MaxId();
        var made = AppServices.Notifier.RunSchedule();
        AppServices.Notifier.WaitPending(TimeSpan.FromSeconds(60));
        var show = AppServices.Notifier.NewSince(before).Where(n => n.Desktop).ToList();
        if (show.Count == 0) return 0;
        // デスクトップ通知を出して数秒後に終了する
        using var tray = new NotifyIcon { Icon = Ui.AppIcon ?? SystemIcons.Information, Visible = true, Text = "ノーコード開発スタジオ(通知)" };
        tray.ShowBalloonTip(10_000, show.Count == 1 ? show[0].Title : $"新しい通知が {show.Count} 件あります",
            show.Count == 1 ? (show[0].Body.Length == 0 ? " " : show[0].Body) : string.Join(Environment.NewLine, show.TakeLast(4).Select(n => "・" + n.Title)), ToolTipIcon.Info);
        var until = DateTime.Now.AddSeconds(12);
        while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(100); }
        tray.Visible = false;
        return made >= 0 ? 0 : 1;
    }
}
