using System.ComponentModel;
using System.Text.Json.Serialization;

namespace NoCodeStudio.Core.Model;

/// <summary>デザイナー上で位置と大きさを持つ部品。</summary>
public interface IPlaced
{
    int X { get; set; }
    int Y { get; set; }
    int W { get; set; }
    int H { get; set; }
}

/// <summary>抽出条件。項目は内部パス(例 Order.Customer.Name)で持つ。</summary>
public sealed class FilterCond
{
    [Browsable(false)] public string Field { get; set; } = "";

    [DisplayName("項目"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string FieldDisplay { get => DesignContext.PathDisplay(Field); set => Field = DesignContext.PathFromDisplay(value); }

    [DisplayName("条件")] public FilterOp Op { get; set; } = FilterOp.Eq;

    [DisplayName("値"), Description("日付は 2026/04/01 のように。「今日」「今月」「今年」「今日+3」「3日後」「7日前」も使える。")]
    public string Value { get; set; } = "";

    public override string ToString() => $"{FieldDisplay} {JpEnumConverter.Text(Op)} {Value}";
}

// ───────────────────────── 画面 ─────────────────────────

public sealed class FormDef
{
    [Category("画面"), DisplayName("画面名")] public string Name { get; set; } = "";

    [Browsable(false)] public string TableKey { get; set; } = "";

    [Category("画面"), DisplayName("テーブル"), Description("この画面で入力・表示するテーブル。"), TypeConverter(typeof(TableNameConverter)), JsonIgnore]
    public string TableName { get => DesignContext.TableDisplay(TableKey); set => TableKey = DesignContext.TableKeyFromDisplay(value) ?? ""; }

    [Category("画面"), DisplayName("幅")] public int Width { get; set; } = 640;
    [Category("画面"), DisplayName("高さ")] public int Height { get; set; } = 420;

    [Category("画面"), DisplayName("一覧に出す項目"), Description("実行時の左側の一覧に出す項目(カンマ区切りの物理名)。空なら先頭の 4 項目。")]
    public string ListColumns { get; set; } = "";

    [Browsable(false)] public List<ControlDef> Controls { get; set; } = [];
}

public sealed class ControlDef : IPlaced
{
    [Category("部品"), DisplayName("種類"), ReadOnly(true)] public ControlKind Kind { get; set; }

    [Category("配置"), DisplayName("X")] public int X { get; set; }
    [Category("配置"), DisplayName("Y")] public int Y { get; set; }
    [Category("配置"), DisplayName("幅")] public int W { get; set; } = 160;
    [Category("配置"), DisplayName("高さ")] public int H { get; set; } = 24;

    [Category("部品"), DisplayName("文字"), Description("ラベル・ボタン・グループ枠に表示する文字。")]
    public string Text { get; set; } = "";

    [Browsable(false)] public string Field { get; set; } = "";

    [Category("データ"), DisplayName("項目"), Description("入力部品が読み書きする項目。"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string FieldDisplay { get => DesignContext.PathDisplay(Field); set => Field = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("読み取り専用")] public bool ReadOnly { get; set; }

    [Category("ボタン"), DisplayName("動作")] public ButtonAction Action { get; set; } = ButtonAction.Save;

    [Category("ボタン"), DisplayName("開く対象"), Description("画面・レポート・ダッシュボードを開く動作のときの対象名。"), TypeConverter(typeof(DesignNameConverter))]
    public string Target { get; set; } = "";

    [Browsable(false)] public string ChildTableKey { get; set; } = "";

    [Category("明細一覧"), DisplayName("子テーブル"), Description("このレコードを参照している子テーブル。"), TypeConverter(typeof(ChildTableConverter)), JsonIgnore]
    public string ChildTable { get => DesignContext.TableDisplay(ChildTableKey); set => ChildTableKey = DesignContext.TableKeyFromDisplay(value) ?? ""; }

    [Category("明細一覧"), DisplayName("明細を編集する画面"), Description("行をダブルクリックしたとき・追加したときに開く画面。空なら一覧のみ。"), TypeConverter(typeof(FormNameConverter))]
    public string ChildForm { get; set; } = "";

    [Category("見た目"), DisplayName("文字サイズ")] public float FontSize { get; set; } = 9f;
    [Category("見た目"), DisplayName("太字")] public bool Bold { get; set; }

    [Category("見た目"), DisplayName("文字色"), Description("#RRGGBB。空なら既定。")] public string ForeColor { get; set; } = "";
    [Category("見た目"), DisplayName("背景色"), Description("#RRGGBB。空なら既定。")] public string BackColor { get; set; } = "";

    public override string ToString() => $"{JpEnumConverter.Text(Kind)} {(string.IsNullOrEmpty(Field) ? Text : FieldDisplay)}";
}

// ───────────────────────── レポート ─────────────────────────

public sealed class ReportDef
{
    [Category("レポート"), DisplayName("レポート名")] public string Name { get; set; } = "";

    [Browsable(false)] public string TableKey { get; set; } = "";

    [Category("データ"), DisplayName("テーブル"), TypeConverter(typeof(TableNameConverter)), JsonIgnore]
    public string TableName { get => DesignContext.TableDisplay(TableKey); set => TableKey = DesignContext.TableKeyFromDisplay(value) ?? ""; }

    [Browsable(false)] public string GroupBy { get; set; } = "";

    [Category("データ"), DisplayName("グループ化する項目"), Description("空ならグループヘッダー/フッターは出ない。"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string GroupByDisplay { get => DesignContext.PathDisplay(GroupBy); set => GroupBy = DesignContext.PathFromDisplay(value); }

    [Browsable(false)] public string SortBy { get; set; } = "";

    [Category("データ"), DisplayName("並べ替える項目"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string SortByDisplay { get => DesignContext.PathDisplay(SortBy); set => SortBy = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("降順")] public bool SortDesc { get; set; }

    [Category("データ"), DisplayName("抽出条件")] public List<FilterCond> Filters { get; set; } = [];

    [Category("用紙"), DisplayName("向き")] public PageOrientation Orientation { get; set; } = PageOrientation.Portrait;

    [Category("用紙"), DisplayName("余白"), Description("1/100 インチ単位。")] public int Margin { get; set; } = 40;

    [Category("用紙"), DisplayName("明細の縞模様")] public bool Zebra { get; set; } = true;

    [Browsable(false)] public List<BandDef> Bands { get; set; } = [];

    /// <summary>用紙(A4)の幅・高さ。1/100 インチ。</summary>
    [JsonIgnore, Browsable(false)] public int PageWidth => Orientation == PageOrientation.Portrait ? 827 : 1169;
    [JsonIgnore, Browsable(false)] public int PageHeight => Orientation == PageOrientation.Portrait ? 1169 : 827;
    [JsonIgnore, Browsable(false)] public int BodyWidth => PageWidth - Margin * 2;

    public BandDef Band(BandKind kind)
    {
        var b = Bands.FirstOrDefault(x => x.Kind == kind);
        if (b == null)
        {
            b = new BandDef { Kind = kind, Height = kind is BandKind.Detail ? 24 : 0 };
            Bands.Add(b);
            Bands.Sort((a, c) => a.Kind.CompareTo(c.Kind));
        }
        return b;
    }

    /// <summary>7 種類のバンドを順番どおりにそろえる。</summary>
    public void Normalize()
    {
        foreach (var k in Enum.GetValues<BandKind>()) Band(k);
        Bands.Sort((a, c) => a.Kind.CompareTo(c.Kind));
    }
}

public sealed class BandDef
{
    [DisplayName("バンド"), ReadOnly(true)] public BandKind Kind { get; set; }
    [DisplayName("高さ")] public int Height { get; set; }
    [Browsable(false)] public List<ReportItem> Items { get; set; } = [];
}

public sealed class ReportItem : IPlaced
{
    [Category("部品"), DisplayName("種類"), ReadOnly(true)] public ReportItemKind Kind { get; set; }

    [Category("配置"), DisplayName("X")] public int X { get; set; }
    [Category("配置"), DisplayName("Y"), Description("バンドの上端からの位置。")] public int Y { get; set; }
    [Category("配置"), DisplayName("幅")] public int W { get; set; } = 120;
    [Category("配置"), DisplayName("高さ")] public int H { get; set; } = 20;

    [Category("部品"), DisplayName("文字"), Description("ラベルの文字。{Page} {Pages} {Today} {Now} {Group} が使える。")]
    public string Text { get; set; } = "";

    [Browsable(false)] public string Field { get; set; } = "";

    [Category("データ"), DisplayName("項目"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string FieldDisplay { get => DesignContext.PathDisplay(Field); set => Field = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("集計方法")] public AggregateFunc Func { get; set; } = AggregateFunc.Sum;

    [Category("データ"), DisplayName("書式"), Description("例: #,0 / #,0.00 / ¥#,0 / yyyy/MM/dd。空なら型に合わせた既定。")]
    public string Format { get; set; } = "";

    [Category("見た目"), DisplayName("文字サイズ")] public float FontSize { get; set; } = 9f;
    [Category("見た目"), DisplayName("太字")] public bool Bold { get; set; }
    [Category("見た目"), DisplayName("揃え")] public TextAlign Align { get; set; } = TextAlign.Left;
    [Category("見た目"), DisplayName("枠線")] public bool Border { get; set; }
    [Category("見た目"), DisplayName("背景色"), Description("#RRGGBB。空なら透明。")] public string BackColor { get; set; } = "";

    public override string ToString() => $"{JpEnumConverter.Text(Kind)} {(string.IsNullOrEmpty(Field) ? Text : FieldDisplay)}";
}

// ───────────────────────── BI ─────────────────────────

public sealed class DashboardDef
{
    [Category("ダッシュボード"), DisplayName("名前")] public string Name { get; set; } = "";
    [Category("ダッシュボード"), DisplayName("幅")] public int Width { get; set; } = 1100;
    [Category("ダッシュボード"), DisplayName("高さ")] public int Height { get; set; } = 700;
    [Browsable(false)] public List<WidgetDef> Widgets { get; set; } = [];
}

public sealed class WidgetDef : IPlaced
{
    [Category("グラフ"), DisplayName("種類")] public WidgetKind Kind { get; set; } = WidgetKind.Column;
    [Category("グラフ"), DisplayName("タイトル")] public string Title { get; set; } = "";

    [Category("配置"), DisplayName("X")] public int X { get; set; }
    [Category("配置"), DisplayName("Y")] public int Y { get; set; }
    [Category("配置"), DisplayName("幅")] public int W { get; set; } = 360;
    [Category("配置"), DisplayName("高さ")] public int H { get; set; } = 240;

    [Browsable(false)] public string TableKey { get; set; } = "";

    [Category("データ"), DisplayName("テーブル"), TypeConverter(typeof(TableNameConverter)), JsonIgnore]
    public string TableName { get => DesignContext.TableDisplay(TableKey); set => TableKey = DesignContext.TableKeyFromDisplay(value) ?? ""; }

    [Browsable(false)] public string Dimension { get; set; } = "";

    [Category("データ"), DisplayName("分類(軸)"), Description("横軸・円の区分になる項目。KPI では空。"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string DimensionDisplay { get => DesignContext.PathDisplay(Dimension); set => Dimension = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("日付のまとめ方"), Description("分類が日付のとき。")] public DateGrouping DateGroup { get; set; } = DateGrouping.Month;

    [Browsable(false)] public string Series { get; set; } = "";

    [Category("データ"), DisplayName("系列"), Description("色分けする項目(任意)。集計表では列になる。"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string SeriesDisplay { get => DesignContext.PathDisplay(Series); set => Series = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("集計方法")] public AggregateFunc Func { get; set; } = AggregateFunc.Count;

    [Browsable(false)] public string Measure { get; set; } = "";

    [Category("データ"), DisplayName("集計する項目"), Description("件数のときは空でよい。"), TypeConverter(typeof(FieldPathConverter)), JsonIgnore]
    public string MeasureDisplay { get => DesignContext.PathDisplay(Measure); set => Measure = DesignContext.PathFromDisplay(value); }

    [Category("データ"), DisplayName("抽出条件")] public List<FilterCond> Filters { get; set; } = [];

    [Category("データ"), DisplayName("並び順")] public WidgetSort Sort { get; set; } = WidgetSort.CategoryAsc;

    [Category("データ"), DisplayName("上位件数"), Description("0 なら全件。超えた分は「その他」にまとめる。")] public int TopN { get; set; }

    [Category("見た目"), DisplayName("書式"), Description("数値の書式。例: #,0 / ¥#,0 / 0.0")] public string Format { get; set; } = "#,0";

    [Category("見た目"), DisplayName("値を表示")] public bool ShowValues { get; set; } = true;

    public override string ToString() => $"{JpEnumConverter.Text(Kind)} {Title}";
}
