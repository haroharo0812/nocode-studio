using System.ComponentModel;
using System.Text.Json.Serialization;

namespace NoCodeStudio.Core.Model;

[TypeConverter(typeof(JpEnumConverter))]
public enum NotifyTrigger
{
    [Description("レコードを追加したとき")] Created,
    [Description("レコードを更新したとき")] Updated,
    [Description("追加・更新したとき")] CreatedOrUpdated,
    [Description("レコードを削除したとき")] Deleted,
    [Description("毎日決まった時刻にチェック")] Schedule,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum WebhookFormat
{
    [Description("Teams(ワークフローの Webhook)")] Teams,
    [Description("Slack・汎用({\"text\": …})")] Slack,
}

/// <summary>
/// 通知ルール。きっかけ(追加・更新・削除・毎日の定期チェック)と条件に合ったレコードについて、
/// タイトル・本文のひな形({項目名} を値に置き換える)を作り、通知センター・デスクトップ・メール・Webhook に送る。
/// </summary>
public sealed class NotifyDef
{
    [Category("1. 基本"), DisplayName("通知名")] public string Name { get; set; } = "";

    [Category("1. 基本"), DisplayName("有効"), Description("オフにすると通知しない。")] public bool Enabled { get; set; } = true;

    [Browsable(false)] public string TableKey { get; set; } = "";

    [Category("1. 基本"), DisplayName("テーブル"), TypeConverter(typeof(TableNameConverter)), JsonIgnore]
    public string TableName { get => DesignContext.TableDisplay(TableKey); set => TableKey = DesignContext.TableKeyFromDisplay(value) ?? ""; }

    [Category("2. きっかけ"), DisplayName("きっかけ")] public NotifyTrigger Trigger { get; set; } = NotifyTrigger.Created;

    [Browsable(false)] public string WatchField { get; set; } = "";

    [Category("2. きっかけ"), DisplayName("変化を見る項目"), Description("更新のとき、この項目の値が変わった場合だけ通知する(空ならどの更新でも)。自テーブルの項目のみ。"),
     TypeConverter(typeof(OwnFieldConverter)), JsonIgnore]
    public string WatchFieldDisplay { get => DesignContext.PathDisplay(WatchField); set => WatchField = DesignContext.PathFromDisplay(value); }

    [Category("2. きっかけ"), DisplayName("チェック時刻"), Description("毎日のチェックを行う時刻(HH:mm)。スタジオか実行画面が開いていれば自動で動く。")]
    public string ScheduleTime { get; set; } = "08:30";

    [Category("2. きっかけ"), DisplayName("毎日くり返す"), Description("定期チェックで、条件に合う間は毎日通知する。オフなら 1 レコードにつき 1 回だけ。")]
    public bool RepeatDaily { get; set; }

    [Category("3. 条件"), DisplayName("条件"), Description("すべて満たすレコードだけ通知する。日付は「今日+3」「3日後」「7日前」なども使える。")]
    public List<FilterCond> Filters { get; set; } = [];

    [Category("4. 送り先"), DisplayName("デスクトップに表示"), Description("スタジオ・実行画面を開いている PC の右下に通知を出す。通知センターには常に記録される。")]
    public bool Desktop { get; set; } = true;

    [Category("4. 送り先"), DisplayName("メールで送る"), Description("「通知の設定」で SMTP サーバーを設定しておく。")]
    public bool Email { get; set; }

    [Category("4. 送り先"), DisplayName("メールの宛先"), Description("カンマ区切りで複数可。")]
    public string EmailTo { get; set; } = "";

    [Category("4. 送り先"), DisplayName("Webhook で送る"), Description("Teams のワークフロー(Webhook 要求を受信したらチャネルに投稿)や Slack の Incoming Webhook。")]
    public bool Webhook { get; set; }

    [Category("4. 送り先"), DisplayName("Webhook の URL")] public string WebhookUrl { get; set; } = "";

    [Category("4. 送り先"), DisplayName("Webhook の形式")] public WebhookFormat WebhookFormat { get; set; } = WebhookFormat.Teams;

    [Browsable(false)] public string Title { get; set; } = "";
    [Browsable(false)] public string Body { get; set; } = "";
}

/// <summary>いま開いているテーブル自身の項目(参照先を辿らない)。</summary>
public sealed class OwnFieldConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context)
        => DesignContext.Fields.Where(f => !f.Path.Contains('.') && f.Column != null).Select(f => f.Display);
}

/// <summary>通知センターに残る 1 件。</summary>
public sealed class NotificationRecord
{
    public long Id { get; set; }
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string TableKey { get; set; } = "";
    public int? RecordId { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Desktop { get; set; }
    public bool IsRead { get; set; }
    public string Delivery { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
