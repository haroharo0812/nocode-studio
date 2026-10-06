using System.Drawing.Imaging;
using NoCodeStudio.App.Controls;
using NoCodeStudio.App.Designers;
using NoCodeStudio.App.Runtime;
using NoCodeStudio.Core.Bi;

namespace NoCodeStudio.App;

/// <summary>
/// 動作確認用: スタジオの各デザイナーと実行画面を順に開いて PNG に保存する。
/// 利用者の作業を邪魔しないよう画面外に表示し、DrawToBitmap で描く。ドラッグ&ドロップはドロップ処理を直接呼んで再現する。
/// </summary>
internal static class ScreenShots
{
    private static readonly Point OffScreen = new(-8000, 0);

    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        Runtime.NotificationWatcher.Suppress = true;
        var log = new List<string>();
        var failures = 0;
        var n = 1;
        string P(string name) => Path.Combine(dir, $"{n++:00}_{name}.png");

        void Step(string name, Action a)
        {
            try { a(); log.Add("OK  " + name); }
            catch (Exception ex) { failures++; log.Add($"NG  {name}: {ex.GetType().Name}: {ex.Message}"); }
        }

        var main = new MainForm { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false, Size = new Size(1500, 900) };
        main.Shown += (_, _) =>
        {
            var app = main.CurrentApp!;
            Step("スタジオ", () => Capture(main, P("スタジオ_はじめに")));

            Step("DB設計", () =>
            {
                main.OpenNode(new MainForm.NodeTag(MainForm.KindDb, ""));
                var v = (DbDesignerView)main.CurrentView!;
                v.SelectForShot("OrderLine", "Amount");
                Capture(main, P("DB設計_ER図と計算式の項目"));
                // ツールボックスからテーブル → 日付項目 → 参照項目をドロップしたのと同じ操作
                v.DropForShot(DesignCanvas.ToolFormat, "table", new Point(360, 420));
                var added = v.Canvas.Primary as TableDef ?? throw new InvalidOperationException("テーブルが追加されない");
                v.DropForShot(DesignCanvas.ToolFormat, "field:Date", new Point(added.X + 20, added.Y + 60));
                v.DropForShot(DesignCanvas.ToolFormat, "field:Money", new Point(added.X + 20, added.Y + 80));
                if (added.Columns.Count != 3) throw new InvalidOperationException("項目のドロップが反映されない: " + added.Columns.Count);
                Capture(main, P("DB設計_テーブルと項目をドロップ"));
                using (var dlg = new DdlPreviewDialog(AppServices.Repo.PlanDdl(GetApp(v)), true) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false })
                {
                    dlg.Show(main);
                    Capture(dlg, P("DB設計_反映前のSQL確認"));
                    dlg.Close();
                }
                v.MarkClean();
            });

            Step("データ", () =>
            {
                main.OpenNode(new MainForm.NodeTag(MainForm.KindData, main.CurrentApp!.TableByName("SalesOrder")!.Key));
                Capture(main, P("データ_受注の一覧と直接編集"));
            });

            Step("画面設計", () =>
            {
                main.OpenNode(new MainForm.NodeTag(DesignRecord.Form, "受注入力"));
                var v = (FormDesignerView)main.CurrentView!;
                var dueDate = v.Def.Controls.First(c => c.Field == "DueDate");
                v.Canvas.Select([dueDate]);
                Capture(main, P("画面設計_受注入力"));
                v.DropForShot(DesignCanvas.ToolFormat, "Button", new Point(340, v.Def.Controls.Max(c => c.Y + c.H) - 30));
                var btn = v.Def.Controls[^1];
                btn.Text = "受注一覧を印刷"; btn.W = 140; btn.Action = ButtonAction.OpenReport; btn.Target = "顧客別 受注明細一覧";
                v.Canvas.Select([btn]);
                Capture(main, P("画面設計_ボタンを追加して動作を設定"));
                v.MarkClean();
            });

            Step("レポート設計", () =>
            {
                main.OpenNode(new MainForm.NodeTag(DesignRecord.Report, "顧客別 受注明細一覧"));
                Capture(main, P("レポート設計_バンドと項目"));
            });

            Step("ダッシュボード設計", () =>
            {
                main.OpenNode(new MainForm.NodeTag(DesignRecord.Dashboard, "売上ダッシュボード"));
                var v = (DashboardDesignerView)main.CurrentView!;
                v.Canvas.Select([v.Def.Widgets[4]]);
                Capture(main, P("ダッシュボード設計_月別売上を選択"));
                v.MarkClean();
            });

            Step("通知の設計", () =>
            {
                main.OpenNode(new MainForm.NodeTag(DesignRecord.Notify, "納期が近い受注"));
                Pump();
                Capture(main, P("通知設計_納期が近い受注"));
            });

            var fresh = AppServices.Repo.LoadApp(app.Id);
            Step("実行_ランチャー", () =>
            {
                using var f = new AppRunnerForm(fresh) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f.Show(main);
                Capture(f, P("実行_アプリのメニュー"));
                f.Close();
            });
            Step("実行_入力画面", () =>
            {
                var def = AppServices.Repo.LoadDesign<FormDef>(fresh.Id, DesignRecord.Form, "受注入力")!;
                using var f = new RuntimeFormWindow(fresh, def, 5) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f.Show(main);
                Capture(f, P("実行_受注入力と明細一覧"));
                f.Close();
            });
            Step("実行_必須エラー", () =>
            {
                var def = AppServices.Repo.LoadDesign<FormDef>(fresh.Id, DesignRecord.Form, "顧客入力")!;
                using var f = new RuntimeFormWindow(fresh, def) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f.Show(main);
                Capture(f, P("実行_顧客入力"));
                f.Close();
            });
            Step("実行_レポート", () =>
            {
                var def = AppServices.Repo.LoadDesign<ReportDef>(fresh.Id, DesignRecord.Report, "顧客別 受注明細一覧")!;
                using var f = new ReportPreviewForm(fresh, def) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f.Show(main);
                Capture(f, P("実行_レポートの印刷プレビュー"));
                var pages = Path.Combine(dir, "report_pages");
                Directory.CreateDirectory(pages);
                f.SavePngs(pages, 1f);
                log.Add($"    レポート {f.Document.Pages.Count} ページ / {f.Document.RowCount} 行");
                f.Close();
                var def2 = AppServices.Repo.LoadDesign<ReportDef>(fresh.Id, DesignRecord.Report, "顧客台帳")!;
                using var f2 = new ReportPreviewForm(fresh, def2) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f2.Show(main);
                Capture(f2, P("実行_顧客台帳_横向き"));
                f2.Close();
            });
            Step("実行_ダッシュボード", () =>
            {
                var def = AppServices.Repo.LoadDesign<DashboardDef>(fresh.Id, DesignRecord.Dashboard, "売上ダッシュボード")!;
                using var f = new DashboardViewerForm(fresh, def) { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false, ClientSize = new Size(1160, 870) };
                f.Show(main);
                Capture(f, P("実行_売上ダッシュボード"));
                f.SavePngTo(Path.Combine(dir, "dashboard_full.png"));
                var errs = f.Results.Where(r => r.Value.Error != null).Select(r => r.Key.Title + ": " + r.Value.Error).ToList();
                if (errs.Count > 0) throw new InvalidOperationException(string.Join(" / ", errs));
                f.Close();
            });

            Step("通知センター", () =>
            {
                // 定期チェックを今すぐ実行し、画面と同じ経路で受注を 1 件追加・キャンセルして通知を発生させる
                var before = AppServices.Notifier.MaxId();
                var made = AppServices.Notifier.RunSchedule(force: true, onlyApp: fresh.Id);
                var order = fresh.TableByName("SalesOrder")!;
                var cust = AppServices.Data.LookupItems(fresh, fresh.TableByName("Customer")!).First().Key;
                var id = AppServices.Data.Save(fresh, order, null, new Dictionary<string, object?>
                {
                    ["OrderNo"] = $"SO-{DateTime.Today:yyMM}-9{DateTime.Now:mmss}", ["OrderDate"] = DateTime.Today, ["Customer"] = cust, ["Status"] = "受注", ["DueDate"] = DateTime.Today.AddDays(2),
                });
                AppServices.Data.Save(fresh, order, id, new Dictionary<string, object?> { ["Status"] = "キャンセル" });
                if (AppServices.Data.LastObserverError is { } oe) throw oe;
                log.Add($"    定期チェックで {made} 件、追加・キャンセルで通知を発生");
                using var f = new NotificationCenterForm { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                f.Show(main);
                Capture(f, P("通知センター"));
                f.Close();
                using var s = new NotifySettingsForm { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false };
                s.Show(main);
                Capture(s, P("通知の設定"));
                s.Close();
                // 撮影用に作ったレコードと通知は消して、利用者のデータを元に戻す
                AppServices.Data.Observer = null;
                AppServices.Data.Delete(fresh, order, id);
                AppServices.Data.Observer = AppServices.Notifier;
                AppServices.Notifier.Delete(AppServices.Notifier.NewSince(before).Select(n => n.Id));
            });

            File.WriteAllLines(Path.Combine(dir, "result.txt"), log.Prepend($"failures={failures}"));
            main.Close();
        };
        Application.Run(main);
        return failures == 0 ? 0 : 3;
    }

    private static AppDef GetApp(DbDesignerView v) => (AppDef)typeof(DesignerBase).GetField("App", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v)!;

    private static void Pump()
    {
        for (var i = 0; i < 12; i++)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }
    }

    private static void Capture(Form f, string path)
    {
        Pump();
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
        bmp.Save(path, ImageFormat.Png);
    }
}
