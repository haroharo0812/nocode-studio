using System.ComponentModel;
using NoCodeStudio.Core.Query;

namespace NoCodeStudio.Core.Model;

/// <summary>
/// PropertyGrid のドロップダウン(テーブル名・項目名・画面名)が参照する「いま開いているアプリ」。
/// 内部では Key / 物理名パスで持ち、画面には表示名で見せるための変換も担う。
/// </summary>
public static class DesignContext
{
    public static AppDef? App { get; private set; }
    public static string? BaseTableKey { get; private set; }
    public static List<FieldInfo> Fields { get; private set; } = [];

    /// <summary>種類("form" 等)ごとのデザイン名一覧を返す。アプリ側で差し込む。</summary>
    public static Func<string, IEnumerable<string>> DesignNames { get; set; } = _ => [];

    public static void Set(AppDef? app, string? baseTableKey, int depth)
    {
        App = app;
        BaseTableKey = baseTableKey;
        var t = app?.Table(baseTableKey);
        Fields = app != null && t != null ? FieldCatalog.Fields(app, t, depth) : [];
    }

    public static TableDef? BaseTable => App?.Table(BaseTableKey);

    public static string TableDisplay(string? key) => App?.Table(key)?.ToString() ?? "";

    public static string? TableKeyFromDisplay(string? display)
    {
        if (string.IsNullOrWhiteSpace(display) || App == null) return null;
        return App.Tables.FirstOrDefault(t => t.ToString() == display || string.Equals(t.Name, display, StringComparison.OrdinalIgnoreCase))?.Key;
    }

    public static string PathDisplay(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var f = Fields.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (f != null) return f.Display;
        var bt = BaseTable;
        if (App != null && bt != null) return FieldCatalog.Resolve(App, bt, path)?.Display ?? path;
        return path;
    }

    public static string PathFromDisplay(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return "";
        var f = Fields.FirstOrDefault(x => x.Display == display) ?? Fields.FirstOrDefault(x => string.Equals(x.Path, display, StringComparison.OrdinalIgnoreCase));
        return f?.Path ?? display;
    }
}

/// <summary>候補をドロップダウンで出す文字列プロパティの共通部。</summary>
public abstract class ListConverter : StringConverter
{
    protected abstract IEnumerable<string> Values(ITypeDescriptorContext? context);
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => false;
    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
        => new(Values(context).Prepend("").Distinct().ToList());
}

public sealed class TableNameConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context) => DesignContext.App?.Tables.Select(t => t.ToString()) ?? [];
}

/// <summary>いま開いているテーブルを参照している子テーブル。</summary>
public sealed class ChildTableConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context)
        => DesignContext.App?.Tables
            .Where(t => t.Columns.Any(c => c.Type == FieldType.Lookup && c.RefTableKey == DesignContext.BaseTableKey))
            .Select(t => t.ToString()) ?? [];
}

public sealed class FieldPathConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context) => DesignContext.Fields.Select(f => f.Display);
}

/// <summary>選択中のテーブル自身の列(参照の表示列の指定用)。</summary>
public sealed class OwnColumnConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context)
        => context?.Instance is TableDef t ? t.Columns.Where(c => c.Type != FieldType.Lookup).Select(c => c.Name) : [];
}

public sealed class FormNameConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context) => DesignContext.DesignNames(DesignRecord.Form);
}

/// <summary>ボタンの「開く対象」。動作に応じて画面/レポート/ダッシュボードの名前を出す。</summary>
public sealed class DesignNameConverter : ListConverter
{
    protected override IEnumerable<string> Values(ITypeDescriptorContext? context)
    {
        var kind = (context?.Instance as ControlDef)?.Action switch
        {
            ButtonAction.OpenReport => DesignRecord.Report,
            ButtonAction.OpenDashboard => DesignRecord.Dashboard,
            _ => DesignRecord.Form,
        };
        return DesignContext.DesignNames(kind);
    }
}
