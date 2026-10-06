using System.ComponentModel;
using System.Text.Json.Serialization;

namespace NoCodeStudio.Core.Model;

/// <summary>1 つの業務アプリ。テーブル定義と、画面・レポート・ダッシュボード(Designs)を持つ。</summary>
public sealed class AppDef
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<TableDef> Tables { get; set; } = [];

    /// <summary>このアプリの利用者テーブルを置く SQL のスキーマ名。</summary>
    [JsonIgnore] public string SchemaName => $"app{Id:000}";

    public TableDef? Table(string? key) => key == null ? null : Tables.FirstOrDefault(t => t.Key == key);
    public TableDef? TableByName(string name) => Tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Name;
}

public sealed class TableDef
{
    [Browsable(false)] public int Id { get; set; }

    /// <summary>名前を変えても変わらない識別子。画面・レポートはこれでテーブルを指す。</summary>
    [Browsable(false)] public string Key { get; set; } = Guid.NewGuid().ToString("N");

    [Category("基本"), DisplayName("物理名"), Description("SQL Server 上のテーブル名(英字で始まる英数字と _)。")]
    public string Name { get; set; } = "";

    [Category("基本"), DisplayName("表示名"), Description("画面やレポートに出る名前。日本語可。")]
    public string DisplayName { get; set; } = "";

    [Category("基本"), DisplayName("表示に使う項目"), Description("他のテーブルから参照されたとき、ドロップダウンや一覧に出す項目。")]
    [TypeConverter(typeof(OwnColumnConverter))]
    public string DisplayColumn { get; set; } = "";

    [Browsable(false)] public int X { get; set; }
    [Browsable(false)] public int Y { get; set; }

    /// <summary>DB に反映済みの物理名。null は未反映(新規)。</summary>
    [Browsable(false)] public string? AppliedName { get; set; }

    [Browsable(false)] public List<ColumnDef> Columns { get; set; } = [];

    public ColumnDef? Column(string name) => Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>参照されたときに見せる列。指定が無ければ最初のテキスト列、それも無ければ Id。</summary>
    public ColumnDef? ResolveDisplayColumn()
    {
        var c = string.IsNullOrEmpty(DisplayColumn) ? null : Column(DisplayColumn);
        if (c != null && c.Type is not FieldType.Lookup) return c;
        return Columns.FirstOrDefault(x => x.Type == FieldType.Text) ?? Columns.FirstOrDefault(x => x.Type is not FieldType.Lookup);
    }

    public override string ToString() => string.IsNullOrEmpty(DisplayName) ? Name : DisplayName;
}

public sealed class ColumnDef
{
    [Browsable(false)] public int Id { get; set; }
    [Browsable(false)] public string Key { get; set; } = Guid.NewGuid().ToString("N");

    [Category("基本"), DisplayName("物理名"), Description("SQL Server 上の列名(英字で始まる英数字と _)。")]
    public string Name { get; set; } = "";

    [Category("基本"), DisplayName("表示名")]
    public string DisplayName { get; set; } = "";

    [Category("基本"), DisplayName("型")]
    public FieldType Type { get; set; } = FieldType.Text;

    [Category("基本"), DisplayName("必須"), Description("入力画面で空のまま保存できなくする。")]
    public bool Required { get; set; }

    [Category("型の詳細"), DisplayName("最大文字数"), Description("テキスト・選択肢の最大文字数(1〜4000)。")]
    public int Length { get; set; } = 100;

    [Category("型の詳細"), DisplayName("小数点以下桁数"), Description("小数の桁数(0〜8)。")]
    public int Scale { get; set; } = 2;

    [Category("型の詳細"), DisplayName("選択肢"), Description("選択肢型の候補。1 行に 1 つ。")]
    [Editor("System.ComponentModel.Design.MultilineStringEditor, System.Design", "System.Drawing.Design.UITypeEditor, System.Drawing")]
    public string Choices { get; set; } = "";

    [Browsable(false)] public string? RefTableKey { get; set; }

    [Category("型の詳細"), DisplayName("参照先テーブル"), Description("参照型の参照先。")]
    [TypeConverter(typeof(TableNameConverter)), JsonIgnore]
    public string RefTable
    {
        get => DesignContext.TableDisplay(RefTableKey);
        set => RefTableKey = DesignContext.TableKeyFromDisplay(value);
    }

    [Category("型の詳細"), DisplayName("計算式"), Description("計算式型の式。例: [数量] * [単価]。使える関数: ROUND ABS ISNULL YEAR MONTH DAY DATEDIFF DATEADD。")]
    public string Expression { get; set; } = "";

    [Browsable(false)] public string? AppliedName { get; set; }

    /// <summary>DB に反映したときの型の指紋。現在の指紋と違えば ALTER する。</summary>
    [Browsable(false)] public string? AppliedSignature { get; set; }

    [Browsable(false)]
    public string[] ChoiceList => Choices.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Browsable(false)] public bool IsNumeric => Type is FieldType.Integer or FieldType.Decimal or FieldType.Money or FieldType.Formula;

    public override string ToString() => string.IsNullOrEmpty(DisplayName) ? Name : DisplayName;
}

/// <summary>画面・レポート・ダッシュボードの保存単位。</summary>
public sealed class DesignRecord
{
    public int Id { get; set; }
    public int AppId { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime UpdatedAt { get; set; }

    public const string Form = "form";
    public const string Report = "report";
    public const string Dashboard = "dashboard";
    public const string Notify = "notify";
}
