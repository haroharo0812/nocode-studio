using NoCodeStudio.Core.Data;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Query;
using static NoCodeStudio.Core.Schema.SqlNames;

namespace NoCodeStudio.Core.Schema;

/// <summary>DB に今ある物理テーブルの姿(アプリのスキーマ内だけ)。</summary>
public sealed class PhysicalState
{
    public Dictionary<string, Dictionary<string, bool>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase); // 表 → (列 → 計算列か)
    public List<PhysicalFk> ForeignKeys { get; } = [];

    public sealed record PhysicalFk(string Name, string Table, string Column, string RefTable);

    public static PhysicalState Read(Db db, string schema)
    {
        var s = new PhysicalState();
        foreach (var (t, c, comp) in db.List("""
            SELECT t.name AS T, c.name AS C, c.is_computed AS K
            FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id
            WHERE t.schema_id = SCHEMA_ID(@s) ORDER BY t.name, c.column_id
            """, r => (r.Str("T"), r.Str("C"), r.Bool("K")), ("s", schema)))
        {
            if (!s.Tables.TryGetValue(t, out var cols)) s.Tables[t] = cols = new(StringComparer.OrdinalIgnoreCase);
            cols[c] = comp;
        }
        s.ForeignKeys.AddRange(db.List("""
            SELECT fk.name AS N, OBJECT_NAME(fk.parent_object_id) AS T, pc.name AS C, OBJECT_NAME(fk.referenced_object_id) AS R
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            WHERE fk.schema_id = SCHEMA_ID(@s)
            """, r => new PhysicalFk(r.Str("N"), r.Str("T"), r.Str("C"), r.Str("R")), ("s", schema)));
        return s;
    }
}

public sealed record DdlStep(string Description, string Sql, bool Destructive = false);

public sealed class DdlPlan
{
    public List<string> Errors { get; } = [];
    public List<DdlStep> Steps { get; } = [];
    public bool HasDestructive => Steps.Any(s => s.Destructive);
    public string Script => string.Join(Environment.NewLine + "GO" + Environment.NewLine, Steps.Select(s => "-- " + s.Description + Environment.NewLine + s.Sql));
}

/// <summary>
/// テーブル定義(メタデータ)と DB の物理状態を比べて、追いつかせる DDL を順番どおりに組み立てる。
/// 順序: 不要な外部キー削除 → 表の改名 → 表の作成 → 列の削除/改名/変更/追加 → 表の削除 → 外部キー追加。
/// 計算列は依存関係で ALTER できないため、変更のある表では一度外して最後に付け直す。
/// </summary>
public static class DdlPlanner
{
    public static List<string> Validate(AppDef app)
    {
        var errors = new List<string>();
        var tnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in app.Tables)
        {
            if (!IsValid(t.Name)) errors.Add($"テーブル「{t}」の物理名 '{t.Name}' は英字で始まる英数字と _ (64 文字以内) にしてください");
            else if (!tnames.Add(t.Name)) errors.Add($"テーブルの物理名 '{t.Name}' が重複しています");
            var cnames = new HashSet<string>(FieldCatalog.SystemColumns, StringComparer.OrdinalIgnoreCase);
            foreach (var c in t.Columns)
            {
                var where = $"「{t}」の項目「{c}」";
                if (!IsValid(c.Name)) errors.Add($"{where}: 物理名 '{c.Name}' は英字で始まる英数字と _ (64 文字以内) にしてください");
                else if (!cnames.Add(c.Name)) errors.Add($"{where}: 物理名 '{c.Name}' が重複しているか、予約された名前 (Id/CreatedAt/UpdatedAt) です");
                if (c.Type == FieldType.Lookup && app.Table(c.RefTableKey) == null) errors.Add($"{where}: 参照先テーブルを選んでください");
                if (c.Type == FieldType.Formula && FormulaTranslator.Translate(t, c.Expression, out _) is { } fe) errors.Add($"{where}: {fe}");
                if (c.Type == FieldType.Choice && c.ChoiceList.Length == 0) errors.Add($"{where}: 選択肢を 1 つ以上入れてください");
                if (c.Type is FieldType.Text or FieldType.Choice && c.Length is < 1 or > 4000) errors.Add($"{where}: 最大文字数は 1〜4000 です");
            }
        }
        return errors;
    }

    public static DdlPlan Plan(AppDef app, PhysicalState state)
    {
        var plan = new DdlPlan();
        plan.Errors.AddRange(Validate(app));
        if (plan.Errors.Count > 0) return plan;

        var schema = Q(app.SchemaName);
        string T(string name) => schema + "." + Q(name);

        // 物理表 ↔ モデル表の対応
        var physOf = new Dictionary<TableDef, string?>();
        foreach (var t in app.Tables)
            physOf[t] = t.AppliedName != null && state.Tables.ContainsKey(t.AppliedName) ? state.Tables.Keys.First(k => k.Equals(t.AppliedName, StringComparison.OrdinalIgnoreCase)) : null;
        var mappedTables = new HashSet<string>(physOf.Values.Where(v => v != null)!, StringComparer.OrdinalIgnoreCase);

        // 欲しい外部キー
        var desiredFks = new List<PhysicalState.PhysicalFk>();
        foreach (var t in app.Tables)
            foreach (var c in t.Columns.Where(c => c.Type == FieldType.Lookup))
                desiredFks.Add(new($"FK_{t.Name}_{c.Name}", t.Name, c.Name, app.Table(c.RefTableKey)!.Name));
        static bool Same(PhysicalState.PhysicalFk a, PhysicalState.PhysicalFk b)
            => string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Table, b.Table, StringComparison.OrdinalIgnoreCase)
               && string.Equals(a.Column, b.Column, StringComparison.OrdinalIgnoreCase) && string.Equals(a.RefTable, b.RefTable, StringComparison.OrdinalIgnoreCase);

        if (state.Tables.Count == 0 || app.Tables.Count > 0)
            plan.Steps.Add(new("スキーマを用意", $"IF SCHEMA_ID(N'{app.SchemaName}') IS NULL EXEC(N'CREATE SCHEMA {schema}')"));

        // 1. 不要な外部キーを外す
        foreach (var fk in state.ForeignKeys.Where(fk => !desiredFks.Any(d => Same(d, fk))))
            plan.Steps.Add(new($"外部キー {fk.Name} を外す", $"ALTER TABLE {T(fk.Table)} DROP CONSTRAINT {Q(fk.Name)}"));

        // 2. 表の改名
        foreach (var t in app.Tables)
            if (physOf[t] is { } p && p != t.Name)
                plan.Steps.Add(new($"テーブル {p} → {t.Name} に改名", $"EXEC sp_rename N'{app.SchemaName}.{p}', N'{t.Name}'"));

        // 3. 新しい表
        foreach (var t in app.Tables.Where(t => physOf[t] == null))
        {
            var cols = new List<string> { "[Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY" };
            cols.AddRange(t.Columns.Where(c => c.Type != FieldType.Formula).Select(c => $"{Q(c.Name)} {SqlTypes.Of(c)} NULL"));
            cols.Add("[CreatedAt] DATETIME2(0) NOT NULL DEFAULT SYSDATETIME()");
            cols.Add("[UpdatedAt] DATETIME2(0) NOT NULL DEFAULT SYSDATETIME()");
            plan.Steps.Add(new($"テーブル {t.Name}({t}) を作成", $"CREATE TABLE {T(t.Name)} (\n  {string.Join(",\n  ", cols)}\n)"));
            foreach (var c in t.Columns.Where(c => c.Type == FieldType.Formula))
                plan.Steps.Add(new($"{t.Name} に計算列 {c.Name} を追加", FormulaColumnSql(T(t.Name), t, c)));
        }

        // 4. 既存の表の列
        foreach (var t in app.Tables)
        {
            if (physOf[t] is not { } p) continue;
            var phys = state.Tables[p];
            var ops = new List<DdlStep>();
            var drops = new List<DdlStep>();
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = false;
            foreach (var c in t.Columns.Where(c => c.Type != FieldType.Formula))
            {
                var pc = c.AppliedName != null && phys.TryGetValue(c.AppliedName, out var isComp) && !isComp
                    ? phys.Keys.First(k => k.Equals(c.AppliedName, StringComparison.OrdinalIgnoreCase)) : null;
                if (pc == null)
                {
                    ops.Add(new($"{t.Name} に列 {c.Name}({c}) を追加", $"ALTER TABLE {T(t.Name)} ADD {Q(c.Name)} {SqlTypes.Of(c)} NULL"));
                    changed = true;
                    continue;
                }
                mapped.Add(pc);
                if (pc != c.Name)
                {
                    ops.Insert(0, new($"{t.Name} の列 {pc} → {c.Name} に改名", $"EXEC sp_rename N'{app.SchemaName}.{t.Name}.{pc}', N'{c.Name}', 'COLUMN'"));
                    changed = true;
                }
                if (c.AppliedSignature != SqlTypes.Signature(t, c))
                {
                    ops.Add(new($"{t.Name} の列 {c.Name} の型を {SqlTypes.Of(c)} に変更(変換できない値があると失敗します)",
                        $"ALTER TABLE {T(t.Name)} ALTER COLUMN {Q(c.Name)} {SqlTypes.Of(c)} NULL", true));
                    changed = true;
                }
            }
            foreach (var (name, isComp) in phys)
                if (!isComp && !mapped.Contains(name) && !FieldCatalog.SystemColumns.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    drops.Add(new($"{t.Name} の列 {name} を削除(データも消えます)", $"ALTER TABLE {T(t.Name)} DROP COLUMN {Q(name)}", true));
                    changed = true;
                }

            var formulas = t.Columns.Where(c => c.Type == FieldType.Formula).ToList();
            var physFormulas = phys.Where(kv => kv.Value).Select(kv => kv.Key).ToList();
            var formulaSame = formulas.Count == physFormulas.Count && formulas.All(c =>
                c.AppliedName != null && c.AppliedName == c.Name && physFormulas.Contains(c.Name, StringComparer.OrdinalIgnoreCase)
                && c.AppliedSignature == SqlTypes.Signature(t, c));
            if (!changed && formulaSame) continue;

            // 計算列はいったん外す(依存している列を変更できないため)
            foreach (var f in physFormulas)
                plan.Steps.Add(new($"{t.Name} の計算列 {f} を一時的に外す", $"ALTER TABLE {T(t.Name)} DROP COLUMN {Q(f)}"));
            plan.Steps.AddRange(drops);
            plan.Steps.AddRange(ops);
            foreach (var c in formulas)
                plan.Steps.Add(new($"{t.Name} に計算列 {c.Name} を付ける", FormulaColumnSql(T(t.Name), t, c)));
        }

        // 5. 使われなくなった表を削除
        foreach (var p in state.Tables.Keys.Where(k => !mappedTables.Contains(k)))
            plan.Steps.Add(new($"テーブル {p} を削除(データも消えます)", $"DROP TABLE {T(p)}", true));

        // 6. 外部キーを付ける
        foreach (var d in desiredFks.Where(d => !state.ForeignKeys.Any(fk => Same(d, fk))))
            plan.Steps.Add(new($"外部キー {d.Name}({d.Table}.{d.Column} → {d.RefTable})",
                $"ALTER TABLE {T(d.Table)} WITH CHECK ADD CONSTRAINT {Q(d.Name)} FOREIGN KEY ({Q(d.Column)}) REFERENCES {T(d.RefTable)}([Id])"));

        // 何も変わらないときはスキーマ用意だけになるので空にする
        if (plan.Steps.Count == 1 && state.Tables.Count > 0 && plan.Steps[0].Description == "スキーマを用意") plan.Steps.Clear();
        return plan;
    }

    private static string FormulaColumnSql(string table, TableDef t, ColumnDef c)
    {
        FormulaTranslator.Translate(t, c.Expression, out var sql);
        return $"ALTER TABLE {table} ADD {Q(c.Name)} AS ({sql})";
    }

    /// <summary>反映が成功した後、モデルの「反映済み」印を今の値にそろえる。</summary>
    public static void MarkApplied(AppDef app)
    {
        foreach (var t in app.Tables)
        {
            t.AppliedName = t.Name;
            foreach (var c in t.Columns)
            {
                c.AppliedName = c.Name;
                c.AppliedSignature = SqlTypes.Signature(t, c);
            }
        }
    }
}
