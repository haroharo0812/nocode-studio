using System.Text;
using System.Text.RegularExpressions;
using NoCodeStudio.Core.Model;

namespace NoCodeStudio.Core.Schema;

public static partial class SqlNames
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex IdentifierRegex();

    public static bool IsValid(string? name) => name != null && IdentifierRegex().IsMatch(name);

    /// <summary>識別子を角かっこで囲む。名前は検証済みでも必ず通す。</summary>
    public static string Q(string name) => "[" + name.Replace("]", "]]") + "]";

    public static string Table(AppDef app, string tableName) => Q(app.SchemaName) + "." + Q(tableName);

    /// <summary>表示名から物理名の候補を作る。英数字が無ければ prefix+連番。</summary>
    public static string Suggest(string display, string prefix, IEnumerable<string> taken)
    {
        var sb = new StringBuilder();
        foreach (var ch in display)
            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') sb.Append(ch);
        var b = sb.ToString();
        if (b.Length == 0 || !char.IsAsciiLetter(b[0])) b = prefix + b;
        if (b.Length > 60) b = b[..60];
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        foreach (var s in Query.FieldCatalog.SystemColumns) set.Add(s);
        if (b != prefix && !set.Contains(b)) return b;
        for (var i = 1; ; i++)
            if (!set.Contains(b + i)) return b + i;
    }
}

/// <summary>項目の型 → SQL Server の型。</summary>
public static class SqlTypes
{
    public static string Of(ColumnDef c) => c.Type switch
    {
        FieldType.Text or FieldType.Choice => $"NVARCHAR({Math.Clamp(c.Length, 1, 4000)})",
        FieldType.LongText => "NVARCHAR(MAX)",
        FieldType.Integer or FieldType.Lookup => "INT",
        FieldType.Decimal => $"DECIMAL(18,{Math.Clamp(c.Scale, 0, 8)})",
        FieldType.Money => "DECIMAL(18,0)",
        FieldType.Date => "DATE",
        FieldType.DateTime => "DATETIME2(0)",
        FieldType.YesNo => "BIT",
        _ => throw new InvalidOperationException("計算式には物理型がありません"),
    };

    /// <summary>反映済みかどうかの比較に使う指紋。計算式は変換後の式。</summary>
    public static string Signature(TableDef t, ColumnDef c)
    {
        if (c.Type == FieldType.Formula)
            return "F:" + (FormulaTranslator.Translate(t, c.Expression, out var sql) == null ? sql : c.Expression);
        return Of(c);
    }
}
