using System.ComponentModel;
using System.Globalization;
using System.Reflection;

namespace NoCodeStudio.Core.Model;

/// <summary>DB 設計で選べる項目の型。物理型との対応は <see cref="Schema.SqlTypes"/>。</summary>
[TypeConverter(typeof(JpEnumConverter))]
public enum FieldType
{
    [Description("テキスト")] Text,
    [Description("長文")] LongText,
    [Description("整数")] Integer,
    [Description("小数")] Decimal,
    [Description("金額")] Money,
    [Description("日付")] Date,
    [Description("日時")] DateTime,
    [Description("はい/いいえ")] YesNo,
    [Description("選択肢")] Choice,
    [Description("参照(リレーション)")] Lookup,
    [Description("計算式")] Formula,
}

/// <summary>画面に置ける部品。</summary>
[TypeConverter(typeof(JpEnumConverter))]
public enum ControlKind
{
    [Description("ラベル")] Label,
    [Description("テキストボックス")] TextBox,
    [Description("複数行テキスト")] MultiLineText,
    [Description("数値")] Number,
    [Description("日付")] DatePicker,
    [Description("チェックボックス")] CheckBox,
    [Description("ドロップダウン")] DropDown,
    [Description("ボタン")] Button,
    [Description("明細一覧(子テーブル)")] SubGrid,
    [Description("グループ枠")] GroupBox,
    [Description("区切り線")] Line,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum ButtonAction
{
    [Description("保存")] Save,
    [Description("新規")] New,
    [Description("削除")] Delete,
    [Description("前のレコード")] Previous,
    [Description("次のレコード")] Next,
    [Description("画面を開く")] OpenForm,
    [Description("レポートを開く")] OpenReport,
    [Description("ダッシュボードを開く")] OpenDashboard,
    [Description("閉じる")] Close,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum ReportItemKind
{
    [Description("ラベル")] Label,
    [Description("フィールド")] Field,
    [Description("集計")] Summary,
    [Description("線")] Line,
    [Description("枠")] Box,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum BandKind
{
    [Description("レポートヘッダー")] ReportHeader,
    [Description("ページヘッダー")] PageHeader,
    [Description("グループヘッダー")] GroupHeader,
    [Description("明細")] Detail,
    [Description("グループフッター")] GroupFooter,
    [Description("レポートフッター")] ReportFooter,
    [Description("ページフッター")] PageFooter,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum AggregateFunc
{
    [Description("件数")] Count,
    [Description("合計")] Sum,
    [Description("平均")] Avg,
    [Description("最大")] Max,
    [Description("最小")] Min,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum TextAlign
{
    [Description("左")] Left,
    [Description("中央")] Center,
    [Description("右")] Right,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum PageOrientation
{
    [Description("縦")] Portrait,
    [Description("横")] Landscape,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum WidgetKind
{
    [Description("KPIカード")] Kpi,
    [Description("縦棒グラフ")] Column,
    [Description("横棒グラフ")] Bar,
    [Description("折れ線グラフ")] Line,
    [Description("円グラフ")] Pie,
    [Description("集計表")] Table,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum DateGrouping
{
    [Description("そのまま")] None,
    [Description("年")] Year,
    [Description("四半期")] Quarter,
    [Description("月")] Month,
    [Description("日")] Day,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum WidgetSort
{
    [Description("分類の昇順")] CategoryAsc,
    [Description("値の大きい順")] ValueDesc,
    [Description("値の小さい順")] ValueAsc,
}

[TypeConverter(typeof(JpEnumConverter))]
public enum FilterOp
{
    [Description("等しい")] Eq,
    [Description("等しくない")] Ne,
    [Description("より大きい")] Gt,
    [Description("以上")] Ge,
    [Description("より小さい")] Lt,
    [Description("以下")] Le,
    [Description("含む")] Contains,
    [Description("空")] IsEmpty,
    [Description("空でない")] IsNotEmpty,
}

/// <summary>enum を [Description] の日本語で PropertyGrid に出す。</summary>
public sealed class JpEnumConverter(Type type) : EnumConverter(type)
{
    public static string Text(Enum value)
    {
        var f = value.GetType().GetField(value.ToString());
        return f?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? value.ToString();
    }

    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
    {
        if (destinationType == typeof(string) && value is Enum e) return Text(e);
        return base.ConvertTo(context, culture, value, destinationType);
    }

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string s)
            foreach (var v in Enum.GetValues(EnumType))
                if (Text((Enum)v) == s || v.ToString() == s) return v;
        return base.ConvertFrom(context, culture, value);
    }
}
