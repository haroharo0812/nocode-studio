using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NoCodeStudio.Core.Data;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Query;
using NoCodeStudio.Core.Reporting;

namespace NoCodeStudio.Core.Notify;

/// <summary>メール送信(SMTP)の設定。パスワードは Windows のユーザー単位の暗号化(DPAPI)で保存する。</summary>
public sealed class SmtpSettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool Ssl { get; set; } = true;
    public string From { get; set; } = "";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}

/// <summary>
/// 通知ルールの判定と送信。
/// ・追加/更新/削除: DataService から呼ばれ、条件に合えば通知を作る。
/// ・定期チェック: RunSchedule を 1 分おき程度に呼ぶ。同じ日・同じルールは DB 上で 1 回だけ実行される(複数の画面が開いていても重複しない)。
/// 通知は必ず通知センター(meta.Notifications)に残し、メール・Webhook は裏で送って結果を記録する。
/// </summary>
public sealed partial class NotificationService : IRecordObserver
{
    private readonly Db _db;
    private readonly AppRepository _repo;
    private readonly List<Task> _pending = [];
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public NotificationService(Db db, AppRepository repo)
    {
        _db = db;
        _repo = repo;
    }

    /// <summary>テストで時刻を固定するため。</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>メール・Webhook の送信を待たずに返す(画面操作を止めない)。false なら送り終えるまで待つ。</summary>
    public bool SendInBackground { get; set; } = true;

    // ───────── 設定 ─────────

    public string? GetSetting(string key) => _db.Scalar("SELECT Value FROM meta.Settings WHERE SettingKey = @k", ("k", key)) as string;

    public void SetSetting(string key, string value) => _db.Execute("""
        MERGE meta.Settings WITH (HOLDLOCK) AS d USING (SELECT @k AS K) AS s ON d.SettingKey = s.K
        WHEN MATCHED THEN UPDATE SET Value = @v
        WHEN NOT MATCHED THEN INSERT (SettingKey, Value) VALUES (@k, @v);
        """, ("k", key), ("v", value));

    public SmtpSettings LoadSmtp()
    {
        var json = GetSetting("smtp");
        if (json == null) return new SmtpSettings();
        var s = JsonSerializer.Deserialize<SmtpSettings>(json) ?? new SmtpSettings();
        if (s.Password.Length > 0)
        {
            try { s.Password = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.Password), null, DataProtectionScope.CurrentUser)); }
            catch (Exception ex) when (ex is CryptographicException or FormatException) { s.Password = ""; }
        }
        return s;
    }

    public void SaveSmtp(SmtpSettings s)
    {
        var copy = JsonSerializer.Deserialize<SmtpSettings>(JsonSerializer.Serialize(s))!;
        if (copy.Password.Length > 0)
            copy.Password = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(copy.Password), null, DataProtectionScope.CurrentUser));
        SetSetting("smtp", JsonSerializer.Serialize(copy));
    }

    // ───────── ルール ─────────

    public List<NotifyDef> Rules(int appId)
        => _repo.ListDesigns(appId, DesignRecord.Notify)
            .Select(d => { try { return JsonSerializer.Deserialize<NotifyDef>(d.Json, AppRepository.Json); } catch (JsonException) { return null; } })
            .Where(r => r != null).Cast<NotifyDef>().ToList();

    /// <summary>そのレコードが条件をすべて満たすか。</summary>
    public bool Matches(AppDef app, TableDef t, int id, IEnumerable<FilterCond> filters)
    {
        var src = new SqlSource(app, t) { Today = Clock().Date };
        var where = src.Where(filters);
        src.Parameters["@rid"] = id;
        return Convert.ToInt32(_db.Table($"SELECT COUNT(*) AS N FROM {src.From} WHERE t0.[Id] = @rid AND {where}", src.Parameters).Rows[0]["N"], CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>条件に合うレコードの ID(定期チェック・確認用)。</summary>
    public List<int> MatchingIds(AppDef app, TableDef t, IEnumerable<FilterCond> filters, int top = 0)
        => SqlSource.Select(_db, app, t, [FieldCatalog.IdField], filters, null, top, Clock().Date)
            .Rows.Cast<System.Data.DataRow>().Select(r => Convert.ToInt32(r[0], CultureInfo.InvariantCulture)).ToList();

    [GeneratedRegex(@"\{([^{}\r\n]+)\}")]
    private static partial Regex Placeholder();

    /// <summary>
    /// ひな形の {項目} を値に置き換える。項目は表示名(受注.顧客.顧客名 のように参照も可)か物理名。
    /// ほかに {ID} {今日} {現在} {通知名} {テーブル} が使える。分からない {…} はそのまま残す。
    /// </summary>
    public (string Title, string Body) Render(AppDef app, TableDef t, int? id, NotifyDef def)
    {
        var all = FieldCatalog.Fields(app, t, 2);
        FieldInfo? Find(string token)
            => FieldCatalog.Resolve(app, t, token) ?? all.FirstOrDefault(f => f.Display == token);
        var tokens = Placeholder().Matches(def.Title + "\n" + def.Body).Select(m => m.Groups[1].Value.Trim()).Distinct().ToList();
        var fields = tokens.Select(Find).Where(f => f != null).Cast<FieldInfo>().DistinctBy(f => f.Path).ToList();
        var values = new Dictionary<string, string>();
        if (id != null && fields.Count > 0)
        {
            var dt = SqlSource.Select(_db, app, t, fields.Select(f => f.Path), [new FilterCond { Field = FieldCatalog.IdField, Op = FilterOp.Eq, Value = id.Value.ToString(CultureInfo.InvariantCulture) }], null, 1, Clock().Date);
            if (dt.Rows.Count > 0)
                foreach (var f in fields) values[f.Path] = ReportEngine.FormatValue(dt.Rows[0][f.Path], "", f.Type);
        }
        var now = Clock();
        string Apply(string template) => Placeholder().Replace(template, m =>
        {
            var token = m.Groups[1].Value.Trim();
            switch (token)
            {
                case "ID": return id?.ToString(CultureInfo.InvariantCulture) ?? "";
                case "今日": return now.ToString("yyyy/MM/dd");
                case "現在": return now.ToString("yyyy/MM/dd HH:mm");
                case "通知名": return def.Name;
                case "テーブル": return t.ToString();
            }
            var f = Find(token);
            return f != null && values.TryGetValue(f.Path, out var v) ? v : f != null ? "" : m.Value;
        });
        var title = Apply(string.IsNullOrWhiteSpace(def.Title) ? "{通知名}" : def.Title).Trim();
        return (title.Length > 400 ? title[..400] : title, Apply(def.Body).Trim());
    }

    // ───────── 追加・更新・削除のきっかけ ─────────

    public void Saved(AppDef app, TableDef table, int id, bool isNew, IReadOnlyDictionary<string, object?>? before)
    {
        foreach (var r in Rules(app.Id).Where(r => r.Enabled && r.TableKey == table.Key))
        {
            var hit = r.Trigger switch
            {
                NotifyTrigger.Created => isNew,
                NotifyTrigger.Updated => !isNew,
                NotifyTrigger.CreatedOrUpdated => true,
                _ => false,
            };
            if (!hit) continue;
            if (!isNew && !string.IsNullOrWhiteSpace(r.WatchField) && table.Column(r.WatchField) is { } wc)
            {
                var after = _db.Scalar($"SELECT {Schema.SqlNames.Q(wc.Name)} FROM {Schema.SqlNames.Table(app, table.Name)} WHERE [Id] = @id", ("id", id));
                var old = before != null && before.TryGetValue(wc.Name, out var o) ? o : null;
                if (Equals(Norm(old), Norm(after))) continue;
            }
            if (!Matches(app, table, id, r.Filters)) continue;
            var (title, body) = Render(app, table, id, r);
            Raise(app, table, id, r, title, body);
        }
    }

    private static object? Norm(object? v) => v switch { null or DBNull => null, string s when s.Length == 0 => null, decimal d => d, int i => (decimal)i, _ => v };

    private sealed record DeleteState(AppDef App, TableDef Table, int Id, List<(NotifyDef Rule, string Title, string Body)> Messages);

    public object? BeforeDelete(AppDef app, TableDef table, int id)
    {
        var list = new List<(NotifyDef, string, string)>();
        foreach (var r in Rules(app.Id).Where(r => r.Enabled && r.TableKey == table.Key && r.Trigger == NotifyTrigger.Deleted))
        {
            if (!Matches(app, table, id, r.Filters)) continue;
            var (title, body) = Render(app, table, id, r);
            list.Add((r, title, body));
        }
        return list.Count == 0 ? null : new DeleteState(app, table, id, list);
    }

    public void Deleted(object? state)
    {
        if (state is not DeleteState s) return;
        foreach (var (rule, title, body) in s.Messages) Raise(s.App, s.Table, s.Id, rule, title, body);
    }

    // ───────── 定期チェック ─────────

    /// <summary>
    /// 時刻が来た定期チェックを実行する。force なら時刻・実行済みに関係なく今すぐ。戻り値は作った通知の数。
    /// 1 レコードにつき 1 回(毎日くり返すなら 1 日 1 回)まで。
    /// </summary>
    public int RunSchedule(bool force = false, int? onlyApp = null, string? onlyRule = null)
    {
        var now = Clock();
        var made = 0;
        foreach (var a in _repo.ListApps().Where(a => onlyApp == null || a.Id == onlyApp))
        {
            var rules = Rules(a.Id).Where(r => r.Enabled && r.Trigger == NotifyTrigger.Schedule && (onlyRule == null || r.Name == onlyRule)).ToList();
            if (rules.Count == 0) continue;
            var app = _repo.LoadApp(a.Id);
            foreach (var r in rules)
            {
                var t = app.Table(r.TableKey);
                if (t == null) continue;
                if (!force)
                {
                    if (!TimeSpan.TryParse(r.ScheduleTime, CultureInfo.InvariantCulture, out var at)) at = new TimeSpan(8, 30, 0);
                    if (now.TimeOfDay < at) continue;
                    if (!Claim($"notify.run.{app.Id}.{r.Name}", now.ToString("yyyy-MM-dd"))) continue;
                }
                foreach (var id in MatchingIds(app, t, r.Filters))
                {
                    var already = _db.ScalarAs<int>("""
                        SELECT COUNT(*) FROM meta.Notifications
                        WHERE AppId = @a AND RuleName = @r AND RecordId = @id AND (@daily = 0 OR CreatedAt >= @today)
                        """, ("a", app.Id), ("r", r.Name), ("id", id), ("daily", r.RepeatDaily), ("today", now.Date)) > 0;
                    if (already) continue;
                    var (title, body) = Render(app, t, id, r);
                    Raise(app, t, id, r, title, body);
                    made++;
                }
            }
        }
        return made;
    }

    /// <summary>キーの値を value にできたら true(既に value なら false)。複数のプロセスで同時に呼んでも 1 つだけが true。</summary>
    public bool Claim(string key, string value)
        => _db.ScalarAs<int>("""
            MERGE meta.Settings WITH (HOLDLOCK) AS d USING (SELECT @k AS K) AS s ON d.SettingKey = s.K
            WHEN MATCHED AND d.Value <> @v THEN UPDATE SET Value = @v
            WHEN NOT MATCHED THEN INSERT (SettingKey, Value) VALUES (@k, @v);
            SELECT @@ROWCOUNT;
            """, ("k", key), ("v", value)) > 0;

    // ───────── 通知を作って送る ─────────

    public long Raise(AppDef app, TableDef t, int? id, NotifyDef r, string title, string body)
    {
        var channels = new List<string> { "通知センター" };
        if (r.Desktop) channels.Add("デスクトップ");
        var nid = _db.ScalarAs<long>("""
            INSERT INTO meta.Notifications(AppId, RuleName, TableKey, RecordId, Title, Body, Desktop, Delivery, CreatedAt)
            OUTPUT INSERTED.Id VALUES (@a, @r, @t, @id, @ti, @b, @d, @dl, @at)
            """, ("a", app.Id), ("r", r.Name), ("t", t.Key), ("id", id), ("ti", title), ("b", body), ("d", r.Desktop),
            ("dl", string.Join("・", channels)), ("at", Clock()));
        if ((r.Email && r.EmailTo.Trim().Length > 0) || (r.Webhook && r.WebhookUrl.Trim().Length > 0))
        {
            var task = Task.Run(async () =>
            {
                var results = await SendExternal(r, title, body);
                var all = channels.Concat(results).ToList();
                var text = string.Join("・", all);
                _db.Execute("UPDATE meta.Notifications SET Delivery = @d WHERE Id = @id", ("d", text.Length > 1000 ? text[..1000] : text), ("id", nid));
            });
            lock (_pending) { _pending.RemoveAll(p => p.IsCompleted); _pending.Add(task); }
            if (!SendInBackground) task.GetAwaiter().GetResult();
        }
        return nid;
    }

    /// <summary>裏で送っているメール・Webhook が終わるまで待つ(終了前・テスト用)。</summary>
    public void WaitPending(TimeSpan? timeout = null)
    {
        Task[] tasks;
        lock (_pending) tasks = _pending.ToArray();
        Task.WaitAll(tasks, timeout ?? TimeSpan.FromSeconds(30));
    }

    /// <summary>メールと Webhook を送り、「メール: 送信済」などの結果を返す。例外は投げない。</summary>
    public async Task<List<string>> SendExternal(NotifyDef r, string title, string body)
    {
        var results = new List<string>();
        if (r.Email && r.EmailTo.Trim().Length > 0)
        {
            try
            {
                await SendMail(r.EmailTo, title, body);
                results.Add("メール: 送信済");
            }
            catch (Exception ex) { results.Add("メール: 失敗(" + Short(ex) + ")"); }
        }
        if (r.Webhook && r.WebhookUrl.Trim().Length > 0)
        {
            try
            {
                await PostWebhook(r.WebhookUrl.Trim(), r.WebhookFormat, title, body);
                results.Add("Webhook: 送信済");
            }
            catch (Exception ex) { results.Add("Webhook: 失敗(" + Short(ex) + ")"); }
        }
        return results;
    }

    private static string Short(Exception ex)
    {
        var m = (ex.InnerException?.Message ?? ex.Message).Replace("\r", " ").Replace("\n", " ");
        return m.Length > 160 ? m[..160] : m;
    }

    public async Task SendMail(string to, string subject, string body)
    {
        var s = LoadSmtp();
        if (!s.IsConfigured) throw new InvalidOperationException("SMTP サーバーが未設定です(通知の設定)");
        using var msg = new MailMessage { From = new MailAddress(s.From), Subject = subject, Body = body, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        foreach (var a in to.Split([',', ';', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) msg.To.Add(a);
        using var client = new SmtpClient(s.Host, s.Port) { EnableSsl = s.Ssl, DeliveryMethod = SmtpDeliveryMethod.Network, Timeout = 20000 };
        if (s.User.Length > 0) client.Credentials = new NetworkCredential(s.User, s.Password);
        await client.SendMailAsync(msg);
    }

    /// <summary>Webhook に送る JSON。Teams はアダプティブカード付きメッセージ、Slack・汎用は {"text": …}。</summary>
    public static string WebhookPayload(WebhookFormat format, string title, string body)
    {
        if (format == WebhookFormat.Slack)
            return new JsonObject { ["text"] = $"*{title}*\n{body}" }.ToJsonString(Compact);
        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = new JsonArray
            {
                new JsonObject { ["type"] = "TextBlock", ["text"] = title, ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true },
                new JsonObject { ["type"] = "TextBlock", ["text"] = body, ["wrap"] = true },
            },
        };
        return new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray { new JsonObject { ["contentType"] = "application/vnd.microsoft.card.adaptive", ["contentUrl"] = null, ["content"] = card } },
        }.ToJsonString(Compact);
    }

    public static async Task PostWebhook(string url, WebhookFormat format, string title, string body)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new InvalidOperationException("Webhook の URL が正しくありません");
        using var content = new StringContent(WebhookPayload(format, title, body), Encoding.UTF8, "application/json");
        using var res = await Http.PostAsync(uri, content);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode} {res.ReasonPhrase}");
    }

    // ───────── 通知センター ─────────

    public List<NotificationRecord> List(bool unreadOnly, int top = 500)
        => _db.List($"""
            SELECT TOP ({top}) n.*, a.Name AS AppName FROM meta.Notifications n JOIN meta.Apps a ON a.Id = n.AppId
            WHERE (@u = 0 OR n.IsRead = 0) ORDER BY n.Id DESC
            """, Map, ("u", unreadOnly));

    public List<NotificationRecord> NewSince(long lastId)
        => _db.List("""
            SELECT n.*, a.Name AS AppName FROM meta.Notifications n JOIN meta.Apps a ON a.Id = n.AppId
            WHERE n.Id > @id ORDER BY n.Id
            """, Map, ("id", lastId));

    private static NotificationRecord Map(Microsoft.Data.SqlClient.SqlDataReader r) => new()
    {
        Id = Convert.ToInt64(r["Id"], CultureInfo.InvariantCulture), AppId = r.Int("AppId"), AppName = r.Str("AppName"), RuleName = r.Str("RuleName"),
        TableKey = r.Str("TableKey"), RecordId = r["RecordId"] is DBNull ? null : r.Int("RecordId"), Title = r.Str("Title"), Body = r.Str("Body"),
        Desktop = r.Bool("Desktop"), IsRead = r.Bool("IsRead"), Delivery = r.Str("Delivery"), CreatedAt = r.Date("CreatedAt") ?? default,
    };

    public long MaxId() => _db.ScalarAs<long>("SELECT ISNULL(MAX(Id), 0) FROM meta.Notifications");
    public int UnreadCount() => _db.ScalarAs<int>("SELECT COUNT(*) FROM meta.Notifications WHERE IsRead = 0");

    public void MarkRead(IEnumerable<long> ids, bool read = true)
    {
        foreach (var id in ids) _db.Execute("UPDATE meta.Notifications SET IsRead = @r WHERE Id = @id", ("r", read), ("id", id));
    }

    public void MarkAllRead() => _db.Execute("UPDATE meta.Notifications SET IsRead = 1 WHERE IsRead = 0");

    public void Delete(IEnumerable<long> ids)
    {
        foreach (var id in ids) _db.Execute("DELETE FROM meta.Notifications WHERE Id = @id", ("id", id));
    }
}
