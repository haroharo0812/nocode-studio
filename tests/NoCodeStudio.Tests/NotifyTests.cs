using System.Net;
using System.Net.Sockets;
using System.Text;
using NoCodeStudio.Core.Notify;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.Tests;

/// <summary>メールと Webhook の受け口(テスト用の最小 SMTP / HTTP サーバー)。受け取った中身を記録する。</summary>
internal sealed class FakeServer : IDisposable
{
    private readonly TcpListener _l = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    public List<string> Received { get; } = [];
    public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;

    public static FakeServer Smtp() { var s = new FakeServer(); s._l.Start(); _ = s.LoopSmtp(); return s; }
    public static FakeServer Http() { var s = new FakeServer(); s._l.Start(); _ = s.LoopHttp(); return s; }

    private async Task LoopSmtp()
    {
        while (!_cts.IsCancellationRequested)
        {
            using var c = await _l.AcceptTcpClientAsync(_cts.Token);
            using var st = c.GetStream();
            var rd = new StreamReader(st, Encoding.ASCII);
            var wr = new StreamWriter(st, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            await wr.WriteLineAsync("220 fake");
            string? line;
            while ((line = await rd.ReadLineAsync()) != null)
            {
                var cmd = line.ToUpperInvariant();
                if (cmd.StartsWith("EHLO") || cmd.StartsWith("HELO")) await wr.WriteLineAsync("250 ok");
                else if (cmd.StartsWith("DATA"))
                {
                    await wr.WriteLineAsync("354 go");
                    var sb = new StringBuilder();
                    while ((line = await rd.ReadLineAsync()) != null && line != ".") sb.AppendLine(line);
                    lock (Received) Received.Add(sb.ToString());
                    await wr.WriteLineAsync("250 queued");
                }
                else if (cmd.StartsWith("QUIT")) { await wr.WriteLineAsync("221 bye"); break; }
                else await wr.WriteLineAsync("250 ok");
            }
        }
    }

    private async Task LoopHttp()
    {
        while (!_cts.IsCancellationRequested)
        {
            using var c = await _l.AcceptTcpClientAsync(_cts.Token);
            using var st = c.GetStream();
            var buf = new List<byte>();
            var tmp = new byte[8192];
            int headerEnd = -1, len = 0;
            while (true)
            {
                var n = await st.ReadAsync(tmp, _cts.Token);
                if (n == 0) break;
                buf.AddRange(tmp.Take(n));
                var text = Encoding.UTF8.GetString(buf.ToArray());
                if (headerEnd < 0 && (headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(text[..headerEnd], @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    len = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                }
                if (headerEnd >= 0 && buf.Count >= Encoding.UTF8.GetByteCount(text[..(headerEnd + 4)]) + len) break;
            }
            var all = Encoding.UTF8.GetString(buf.ToArray());
            lock (Received) Received.Add(all[(all.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
            var res = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await st.WriteAsync(res, _cts.Token);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _l.Stop();
    }
}

[Collection("db")]
public class NotifyTests(DbFixture fx)
{
    private DateTime _now = new(2026, 10, 5, 9, 0, 0);

    private (AppDef App, DataService Data, NotificationService N) Setup(string name)
    {
        var app = fx.Repo.CreateApp(name);
        app.Tables = M.Sales().Tables;
        app.Tables[0].Columns.Add(M.C("Phone", FieldType.Text, "電話"));
        app.Tables[1].Columns.Add(M.C("DueDate", FieldType.Date, "納期"));
        app.Tables[1].Columns.Add(M.C("Status", FieldType.Text, "状況"));
        fx.Repo.SaveTables(app);
        fx.Repo.ApplyDdl(app, fx.Repo.PlanDdl(app));
        app = fx.Repo.LoadApp(app.Id);
        var n = new NotificationService(fx.Db, fx.Repo) { Clock = () => _now, SendInBackground = false };
        var data = new DataService(fx.Db) { Observer = n };
        return (app, data, n);
    }

    private List<NotificationRecord> Notes(int appId) => fx.Db.List("SELECT n.*, N'' AS AppName FROM meta.Notifications n WHERE AppId = @a ORDER BY Id",
        r => new NotificationRecord { Title = r.Str("Title"), Body = r.Str("Body"), RecordId = r["RecordId"] is DBNull ? null : r.Int("RecordId"), Delivery = r.Str("Delivery"), RuleName = r.Str("RuleName") }, ("a", appId));

    [Fact]
    public void 追加時_条件に合うものだけ_参照先の項目も差し込む()
    {
        var (app, data, _) = Setup("通知_追加");
        var cust = app.TableByName("Customer")!;
        var order = app.TableByName("SalesOrder")!;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "大口", new NotifyDef
        {
            Name = "大口", TableKey = order.Key, Trigger = NotifyTrigger.Created,
            Filters = [new FilterCond { Field = "Customer.Region", Op = FilterOp.Eq, Value = "東" }],
            Title = "新規 {番号} / {顧客}", Body = "電話 {顧客.電話} 受注日 {受注日} 不明 {存在しない} ID {ID}",
        });
        var east = data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "東の会社", ["Region"] = "東", ["Phone"] = "03-1111" });
        var west = data.Save(app, cust, null, new Dictionary<string, object?> { ["Name"] = "西の会社", ["Region"] = "西" });
        var o1 = data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "A-1", ["OrderDate"] = "2026/10/1", ["Customer"] = east });
        data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "A-2", ["Customer"] = west });
        Assert.Null(data.LastObserverError);
        var notes = Notes(app.Id);
        Assert.Single(notes);
        Assert.Equal("新規 A-1 / 東の会社", notes[0].Title);
        Assert.Equal($"電話 03-1111 受注日 2026/10/01 不明 {{存在しない}} ID {o1}", notes[0].Body);
        Assert.Equal("通知センター・デスクトップ", notes[0].Delivery);
    }

    [Fact]
    public void 更新時_見張る項目が変わったときだけ()
    {
        var (app, data, _) = Setup("通知_更新");
        var order = app.TableByName("SalesOrder")!;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "取消", new NotifyDef
        {
            Name = "取消", TableKey = order.Key, Trigger = NotifyTrigger.Updated, WatchField = "Status",
            Filters = [new FilterCond { Field = "Status", Op = FilterOp.Eq, Value = "キャンセル" }], Title = "{番号} キャンセル",
        });
        var id = data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "B-1", ["Status"] = "キャンセル" }); // 追加はきっかけ外
        data.Save(app, order, id, new Dictionary<string, object?> { ["No"] = "B-1x" });                                     // 状況は変わらない
        Assert.Empty(Notes(app.Id));
        data.Save(app, order, id, new Dictionary<string, object?> { ["Status"] = "受注" });                                  // 変わったが条件外
        Assert.Empty(Notes(app.Id));
        data.Save(app, order, id, new Dictionary<string, object?> { ["Status"] = "キャンセル" });
        Assert.Equal("B-1x キャンセル", Assert.Single(Notes(app.Id)).Title);
    }

    [Fact]
    public void 削除時_消す前の値で通知()
    {
        var (app, data, _) = Setup("通知_削除");
        var order = app.TableByName("SalesOrder")!;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "削除", new NotifyDef { Name = "削除", TableKey = order.Key, Trigger = NotifyTrigger.Deleted, Title = "{番号} を削除" });
        var id = data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "C-1" });
        Assert.Empty(Notes(app.Id));
        data.Delete(app, order, id);
        Assert.Equal("C-1 を削除", Assert.Single(Notes(app.Id)).Title);
    }

    [Fact]
    public void 定期チェック_時刻前は動かず_1日1回_1件1回_毎日くり返し()
    {
        var (app, data, n) = Setup("通知_定期");
        var order = app.TableByName("SalesOrder")!;
        var rule = new NotifyDef
        {
            Name = "納期", TableKey = order.Key, Trigger = NotifyTrigger.Schedule, ScheduleTime = "08:30",
            Filters = [new FilterCond { Field = "DueDate", Op = FilterOp.Ge, Value = "今日" }, new FilterCond { Field = "DueDate", Op = FilterOp.Le, Value = "3日後" }],
            Title = "納期 {納期} {番号}",
        };
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, rule.Name, rule);
        foreach (var (no, due) in new[] { ("D-1", "2026/10/05"), ("D-2", "2026/10/08"), ("D-3", "2026/10/09"), ("D-4", "2026/10/04") })
            data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = no, ["DueDate"] = due });

        _now = new DateTime(2026, 10, 5, 8, 0, 0);
        Assert.Equal(0, n.RunSchedule(onlyApp: app.Id));          // 08:30 前
        _now = new DateTime(2026, 10, 5, 8, 31, 0);
        Assert.Equal(2, n.RunSchedule(onlyApp: app.Id));          // D-1, D-2
        Assert.Equal(0, n.RunSchedule(onlyApp: app.Id));          // 今日は実行済み
        Assert.Equal(0, n.RunSchedule(force: true, onlyApp: app.Id)); // 同じレコードは 1 回だけ
        Assert.Equal(["納期 2026/10/05 D-1", "納期 2026/10/08 D-2"], Notes(app.Id).Select(x => x.Title).ToArray());

        _now = new DateTime(2026, 10, 6, 9, 0, 0);
        Assert.Equal(1, n.RunSchedule(onlyApp: app.Id));          // 翌日は D-3 が新たに入る
        rule.RepeatDaily = true;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, rule.Name, rule);
        _now = new DateTime(2026, 10, 7, 9, 0, 0);
        Assert.Equal(2, n.RunSchedule(onlyApp: app.Id));          // 毎日くり返し: D-2, D-3
    }

    [Fact]
    public void メールとWebhookを送り結果を記録する_パスワードは暗号化()
    {
        var (app, data, n) = Setup("通知_送信");
        using var smtp = FakeServer.Smtp();
        using var http = FakeServer.Http();
        using var slack = FakeServer.Http();
        n.SaveSmtp(new SmtpSettings { Host = "127.0.0.1", Port = smtp.Port, Ssl = false, From = "studio@example.jp", User = "u", Password = "秘密のパスワード" });
        Assert.DoesNotContain("秘密", n.GetSetting("smtp"));
        Assert.Equal("秘密のパスワード", n.LoadSmtp().Password);

        var order = app.TableByName("SalesOrder")!;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "送信", new NotifyDef
        {
            Name = "送信", TableKey = order.Key, Trigger = NotifyTrigger.Created, Title = "受注 {番号}", Body = "本文です",
            Email = true, EmailTo = "a@example.jp, b@example.jp", Webhook = true, WebhookUrl = $"http://127.0.0.1:{http.Port}/hook",
        });
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "Slack", new NotifyDef
        {
            Name = "Slack", TableKey = order.Key, Trigger = NotifyTrigger.Created, Title = "S {番号}", Desktop = false,
            Webhook = true, WebhookUrl = $"http://127.0.0.1:{slack.Port}/", WebhookFormat = WebhookFormat.Slack,
        });
        data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "E-1" });
        n.WaitPending();
        var notes = Notes(app.Id);
        Assert.Contains(notes, x => x.RuleName == "送信" && x.Delivery == "通知センター・デスクトップ・メール: 送信済・Webhook: 送信済");
        Assert.Contains(notes, x => x.RuleName == "Slack" && x.Delivery == "通知センター・Webhook: 送信済");
        Assert.Single(smtp.Received);
        Assert.Contains("a@example.jp", smtp.Received[0]);
        Assert.Contains("\"type\":\"AdaptiveCard\"", http.Received.Single());
        Assert.Contains("受注 E-1", http.Received.Single());
        Assert.Equal("{\"text\":\"*S E-1*\\n\"}", slack.Received.Single());
    }

    [Fact]
    public void 送信に失敗しても保存は成功し_失敗を記録()
    {
        var (app, data, n) = Setup("通知_失敗");
        var order = app.TableByName("SalesOrder")!;
        int closedPort;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); closedPort = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "失敗", new NotifyDef
        {
            Name = "失敗", TableKey = order.Key, Trigger = NotifyTrigger.Created, Title = "x",
            Webhook = true, WebhookUrl = $"http://127.0.0.1:{closedPort}/",
        });
        var id = data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "F-1" });
        n.WaitPending();
        Assert.True(id > 0);
        Assert.StartsWith("通知センター・デスクトップ・Webhook: 失敗(", Notes(app.Id).Single().Delivery);
    }

    [Fact]
    public void 通知センターの既読と件数()
    {
        var (app, data, n) = Setup("通知_既読");
        var order = app.TableByName("SalesOrder")!;
        fx.Repo.SaveDesign(app.Id, DesignRecord.Notify, "r", new NotifyDef { Name = "r", TableKey = order.Key, Trigger = NotifyTrigger.Created, Title = "{番号}" });
        var before = n.MaxId();
        data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "G-1" });
        data.Save(app, order, null, new Dictionary<string, object?> { ["No"] = "G-2" });
        var fresh = n.NewSince(before);
        Assert.Equal(["G-1", "G-2"], fresh.Select(x => x.Title).ToArray());
        Assert.All(fresh, x => Assert.Equal("通知_既読", x.AppName));
        n.MarkRead([fresh[0].Id]);
        Assert.Contains(n.List(true), x => x.Id == fresh[1].Id);
        Assert.DoesNotContain(n.List(true), x => x.Id == fresh[0].Id);
        n.Delete([fresh[1].Id]);
        Assert.DoesNotContain(n.List(false), x => x.Id == fresh[1].Id);
    }

    [Fact]
    public void Teamsの形式()
    {
        var json = NotificationService.WebhookPayload(WebhookFormat.Teams, "題", "本文");
        var doc = System.Text.Json.JsonDocument.Parse(json).RootElement;
        Assert.Equal("message", doc.GetProperty("type").GetString());
        var att = doc.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", att.GetProperty("contentType").GetString());
        Assert.Equal("題", att.GetProperty("content").GetProperty("body")[0].GetProperty("text").GetString());
    }
}

public class RelativeDateTests
{
    [Theory]
    [InlineData("今日+3", "2026/10/08")]
    [InlineData("今日 - 2", "2026/10/03")]
    [InlineData("3日後", "2026/10/08")]
    [InlineData("7日前", "2026/09/28")]
    [InlineData("今日", "2026/10/05")]
    public void 相対日付(string token, string expected)
    {
        var src = new SqlSource(M.Sales(), M.Sales().Tables[0]) { Today = new DateTime(2026, 10, 5) };
        Assert.Equal(DateTime.Parse(expected), src.RelativeRange(token)!.Value.From);
    }
}
