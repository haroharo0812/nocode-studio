using NoCodeStudio.Core.Model;

namespace NoCodeStudio.Core.Query;

/// <summary>
/// テーブルから辿れる項目。参照(リレーション)の先は「顧客.顧客名」のようにドットでつないだパスで表す。
/// パスの各区切りは列の物理名、表示は表示名。
/// </summary>
public sealed class FieldInfo
{
    public string Path { get; init; } = "";
    public string Display { get; init; } = "";
    public FieldType Type { get; init; }
    public ColumnDef? Column { get; init; }

    /// <summary>その列を持つテーブル。</summary>
    public TableDef Owner { get; init; } = null!;

    public bool IsNumeric => Type is FieldType.Integer or FieldType.Decimal or FieldType.Money or FieldType.Formula;
    public bool IsDate => Type is FieldType.Date or FieldType.DateTime;

    public override string ToString() => Display;
}

public static class FieldCatalog
{
    public const string IdField = "Id";
    public const string CreatedField = "CreatedAt";
    public const string UpdatedField = "UpdatedAt";

    public static readonly string[] SystemColumns = [IdField, CreatedField, UpdatedField];

    /// <summary>テーブルの項目一覧。depth は参照を何段たどるか(0 なら自テーブルのみ)。</summary>
    public static List<FieldInfo> Fields(AppDef app, TableDef table, int depth, bool includeSystem = true)
    {
        var list = new List<FieldInfo>();
        Collect(app, table, depth, "", "", list, includeSystem);
        return list;
    }

    private static void Collect(AppDef app, TableDef t, int depth, string prefix, string dispPrefix, List<FieldInfo> list, bool includeSystem)
    {
        if (includeSystem)
            list.Add(new FieldInfo { Path = prefix + IdField, Display = dispPrefix + "ID", Type = FieldType.Integer, Owner = t });
        foreach (var c in t.Columns)
        {
            var path = prefix + c.Name;
            var disp = dispPrefix + c;
            if (c.Type == FieldType.Lookup)
            {
                var rt = app.Table(c.RefTableKey);
                var dc = rt?.ResolveDisplayColumn();
                list.Add(new FieldInfo { Path = path, Display = disp, Type = dc?.Type ?? FieldType.Integer, Column = c, Owner = t });
                if (rt != null && depth > 0)
                    Collect(app, rt, depth - 1, path + ".", disp + ".", list, false);
            }
            else
            {
                list.Add(new FieldInfo { Path = path, Display = disp, Type = c.Type, Column = c, Owner = t });
            }
        }
        if (includeSystem)
        {
            list.Add(new FieldInfo { Path = prefix + CreatedField, Display = dispPrefix + "登録日時", Type = FieldType.DateTime, Owner = t });
            list.Add(new FieldInfo { Path = prefix + UpdatedField, Display = dispPrefix + "更新日時", Type = FieldType.DateTime, Owner = t });
        }
    }

    /// <summary>パスを辿って項目を求める。見つからなければ null。</summary>
    public static FieldInfo? Resolve(AppDef app, TableDef table, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var segs = path.Split('.');
        var t = table;
        var disp = "";
        for (var i = 0; i < segs.Length; i++)
        {
            var s = segs[i];
            var last = i == segs.Length - 1;
            if (last && SystemColumns.Contains(s, StringComparer.OrdinalIgnoreCase))
            {
                var (dn, ty) = s.ToLowerInvariant() switch
                {
                    "id" => ("ID", FieldType.Integer),
                    "createdat" => ("登録日時", FieldType.DateTime),
                    _ => ("更新日時", FieldType.DateTime),
                };
                return new FieldInfo { Path = path, Display = disp + dn, Type = ty, Owner = t };
            }
            var c = t.Column(s);
            if (c == null) return null;
            if (last)
            {
                var type = c.Type;
                if (c.Type == FieldType.Lookup) type = app.Table(c.RefTableKey)?.ResolveDisplayColumn()?.Type ?? FieldType.Integer;
                return new FieldInfo { Path = path, Display = disp + c, Type = type, Column = c, Owner = t };
            }
            if (c.Type != FieldType.Lookup) return null;
            var next = app.Table(c.RefTableKey);
            if (next == null) return null;
            disp += c + ".";
            t = next;
        }
        return null;
    }
}
