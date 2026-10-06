using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Schema;

namespace NoCodeStudio.Core.Data;

/// <summary>アプリ・テーブル定義・デザイン(画面/レポート/ダッシュボード)をメタデータ(meta スキーマ)へ読み書きする。</summary>
public sealed class AppRepository(Db db)
{
    public Db Db { get; } = db;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ───────── アプリ ─────────

    public List<AppDef> ListApps() => Db.List("SELECT Id, Name, Description FROM meta.Apps ORDER BY Id",
        r => new AppDef { Id = r.Int("Id"), Name = r.Str("Name"), Description = r.Str("Description") });

    public AppDef CreateApp(string name, string description = "")
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("アプリ名を入れてください");
        var id = Db.ScalarAs<int>("INSERT INTO meta.Apps(Name, Description) OUTPUT INSERTED.Id VALUES (@n, @d)", ("n", name.Trim()), ("d", description));
        var app = new AppDef { Id = id, Name = name.Trim(), Description = description };
        Db.Execute($"IF SCHEMA_ID(N'{app.SchemaName}') IS NULL EXEC(N'CREATE SCHEMA [{app.SchemaName}]')");
        return app;
    }

    public void RenameApp(int id, string name, string description)
        => Db.Execute("UPDATE meta.Apps SET Name = @n, Description = @d, UpdatedAt = SYSDATETIME() WHERE Id = @id", ("n", name), ("d", description), ("id", id));

    /// <summary>アプリを消す。利用者テーブル(データごと)とスキーマも消す。</summary>
    public void DeleteApp(int id)
    {
        var schema = $"app{id:000}";
        var state = PhysicalState.Read(Db, schema);
        Db.InTransaction((con, tx) =>
        {
            foreach (var fk in state.ForeignKeys)
                Exec(con, tx, $"ALTER TABLE [{schema}].{SqlNames.Q(fk.Table)} DROP CONSTRAINT {SqlNames.Q(fk.Name)}");
            foreach (var t in state.Tables.Keys)
                Exec(con, tx, $"DROP TABLE [{schema}].{SqlNames.Q(t)}");
            Exec(con, tx, $"IF SCHEMA_ID(N'{schema}') IS NOT NULL DROP SCHEMA [{schema}]");
            Exec(con, tx, "DELETE FROM meta.Apps WHERE Id = " + id);
        });
    }

    private static void Exec(SqlConnection con, SqlTransaction tx, string sql)
    {
        using var cmd = new SqlCommand(sql, con, tx) { CommandTimeout = 300 };
        cmd.ExecuteNonQuery();
    }

    public AppDef LoadApp(int id)
    {
        var app = Db.List("SELECT Id, Name, Description FROM meta.Apps WHERE Id = @id",
            r => new AppDef { Id = r.Int("Id"), Name = r.Str("Name"), Description = r.Str("Description") }, ("id", id)).FirstOrDefault()
            ?? throw new InvalidOperationException($"アプリ {id} がありません");
        app.Tables = Db.List("SELECT * FROM meta.Tables WHERE AppId = @id ORDER BY SortOrder, Id", r => new TableDef
        {
            Id = r.Int("Id"), Key = r.Str("TableKey"), Name = r.Str("Name"), DisplayName = r.Str("DisplayName"),
            DisplayColumn = r.Str("DisplayColumn"), X = r.Int("X"), Y = r.Int("Y"),
            AppliedName = r["AppliedName"] is DBNull ? null : r.Str("AppliedName"),
        }, ("id", id));
        var cols = Db.List("""
            SELECT c.* FROM meta.Columns c JOIN meta.Tables t ON t.Id = c.TableId
            WHERE t.AppId = @id ORDER BY c.SortOrder, c.Id
            """, r => (TableId: r.Int("TableId"), Col: new ColumnDef
        {
            Id = r.Int("Id"), Key = r.Str("ColumnKey"), Name = r.Str("Name"), DisplayName = r.Str("DisplayName"),
            Type = Enum.TryParse<FieldType>(r.Str("FieldType"), out var ft) ? ft : FieldType.Text,
            Required = r.Bool("Required"), Length = r.Int("Length"), Scale = r.Int("Scale"), Choices = r.Str("Choices"),
            RefTableKey = r["RefTableKey"] is DBNull ? null : r.Str("RefTableKey"), Expression = r.Str("Expression"),
            AppliedName = r["AppliedName"] is DBNull ? null : r.Str("AppliedName"),
            AppliedSignature = r["AppliedSignature"] is DBNull ? null : r.Str("AppliedSignature"),
        }), ("id", id));
        foreach (var t in app.Tables)
            t.Columns = cols.Where(c => c.TableId == t.Id).Select(c => c.Col).ToList();
        return app;
    }

    /// <summary>
    /// テーブル定義を丸ごと保存する(無くなった表・列は消す)。
    /// 列や表の物理名が変わったときは、画面・レポート・ダッシュボードの項目参照も新しい名前へ書き換える。
    /// </summary>
    public void SaveTables(AppDef app)
    {
        var old = LoadApp(app.Id);
        Db.InTransaction((con, tx) =>
        {
            var keep = app.Tables.Select(t => t.Key).ToList();
            foreach (var ot in old.Tables.Where(o => !keep.Contains(o.Key)))
                Cmd(con, tx, "DELETE FROM meta.Tables WHERE Id = @id", ("id", ot.Id));

            var order = 0;
            foreach (var t in app.Tables)
            {
                if (string.IsNullOrWhiteSpace(t.DisplayName)) t.DisplayName = t.Name;
                t.Id = Convert.ToInt32(Scalar(con, tx, """
                    MERGE meta.Tables AS d USING (SELECT @app AS AppId, @k AS TableKey) AS s
                    ON d.AppId = s.AppId AND d.TableKey = s.TableKey
                    WHEN MATCHED THEN UPDATE SET Name = @n, DisplayName = @dn, DisplayColumn = @dc, X = @x, Y = @y, AppliedName = @an, SortOrder = @o
                    WHEN NOT MATCHED THEN INSERT (AppId, TableKey, Name, DisplayName, DisplayColumn, X, Y, AppliedName, SortOrder)
                         VALUES (@app, @k, @n, @dn, @dc, @x, @y, @an, @o)
                    OUTPUT INSERTED.Id;
                    """, ("app", app.Id), ("k", t.Key), ("n", t.Name), ("dn", t.DisplayName), ("dc", t.DisplayColumn ?? ""),
                    ("x", t.X), ("y", t.Y), ("an", t.AppliedName), ("o", order++)));
                Cmd(con, tx, "DELETE FROM meta.Columns WHERE TableId = @t", ("t", t.Id));
                var co = 0;
                foreach (var c in t.Columns)
                {
                    if (string.IsNullOrWhiteSpace(c.DisplayName)) c.DisplayName = c.Name;
                    c.Id = Convert.ToInt32(Scalar(con, tx, """
                        INSERT INTO meta.Columns(TableId, ColumnKey, Name, DisplayName, FieldType, Required, Length, Scale, Choices, RefTableKey, Expression, AppliedName, AppliedSignature, SortOrder)
                        OUTPUT INSERTED.Id VALUES (@t, @k, @n, @dn, @ft, @rq, @len, @sc, @ch, @rt, @ex, @an, @as, @o)
                        """, ("t", t.Id), ("k", c.Key), ("n", c.Name), ("dn", c.DisplayName), ("ft", c.Type.ToString()), ("rq", c.Required),
                        ("len", c.Length), ("sc", c.Scale), ("ch", c.Choices ?? ""), ("rt", c.Type == FieldType.Lookup ? c.RefTableKey : null),
                        ("ex", c.Expression ?? ""), ("an", c.AppliedName), ("as", c.AppliedSignature), ("o", co++)));
                }
            }
            Cmd(con, tx, "UPDATE meta.Apps SET UpdatedAt = SYSDATETIME() WHERE Id = @id", ("id", app.Id));

            // 名前の変更を各デザインへ伝える
            foreach (var d in ListDesigns(app.Id, null, con, tx))
            {
                var json = RenameRefs.Apply(old, app, d.Kind, d.Json);
                if (json != d.Json)
                    Cmd(con, tx, "UPDATE meta.Designs SET Json = @j WHERE Id = @id", ("j", json), ("id", d.Id));
            }
        });
    }

    private static void Cmd(SqlConnection con, SqlTransaction tx, string sql, params (string, object?)[] ps)
    {
        using var cmd = Db.Command(con, tx, sql, Db.P(ps));
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqlConnection con, SqlTransaction tx, string sql, params (string, object?)[] ps)
    {
        using var cmd = Db.Command(con, tx, sql, Db.P(ps));
        return cmd.ExecuteScalar();
    }

    // ───────── DB への反映 ─────────

    public DdlPlan PlanDdl(AppDef app) => DdlPlanner.Plan(app, PhysicalState.Read(Db, app.SchemaName));

    /// <summary>計画した DDL を 1 つのトランザクションで実行し、成功したら定義を保存する。失敗時は全部取り消す。</summary>
    public void ApplyDdl(AppDef app, DdlPlan plan)
    {
        if (plan.Errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, plan.Errors));
        try
        {
            Db.InTransaction((con, tx) =>
            {
                foreach (var s in plan.Steps)
                {
                    try { Exec(con, tx, s.Sql); }
                    catch (SqlException ex) { throw new InvalidOperationException($"「{s.Description}」で失敗しました: {ex.Message}", ex); }
                }
            });
        }
        catch (Exception ex)
        {
            Db.Execute("INSERT INTO meta.DdlHistory(AppId, StepCount, Succeeded, Script, ErrorMessage) VALUES (@a, @n, 0, @s, @e)",
                ("a", app.Id), ("n", plan.Steps.Count), ("s", plan.Script), ("e", ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message));
            throw;
        }
        DdlPlanner.MarkApplied(app);
        SaveTables(app);
        if (plan.Steps.Count > 0)
            Db.Execute("INSERT INTO meta.DdlHistory(AppId, StepCount, Succeeded, Script) VALUES (@a, @n, 1, @s)",
                ("a", app.Id), ("n", plan.Steps.Count), ("s", plan.Script));
    }

    public System.Data.DataTable DdlHistory(int appId)
        => Db.Table("SELECT ExecutedAt AS 実行日時, StepCount AS 手順数, CASE Succeeded WHEN 1 THEN N'成功' ELSE N'失敗' END AS 結果, ErrorMessage AS エラー, Script AS SQL FROM meta.DdlHistory WHERE AppId = @a ORDER BY Id DESC", ("a", appId));

    // ───────── デザイン ─────────

    public List<DesignRecord> ListDesigns(int appId, string? kind) => ListDesigns(appId, kind, null, null);

    private List<DesignRecord> ListDesigns(int appId, string? kind, SqlConnection? con, SqlTransaction? tx)
    {
        const string sql = "SELECT * FROM meta.Designs WHERE AppId = @a AND (@k IS NULL OR Kind = @k) ORDER BY Kind, Name";
        static DesignRecord Map(SqlDataReader r) => new()
        {
            Id = r.Int("Id"), AppId = r.Int("AppId"), Kind = r.Str("Kind"), Name = r.Str("Name"), Json = r.Str("Json"), UpdatedAt = r.Date("UpdatedAt") ?? default,
        };
        if (con == null) return Db.List(sql, Map, ("a", appId), ("k", kind));
        using var cmd = Db.Command(con, tx, sql, Db.P(("a", appId), ("k", kind)));
        using var rd = cmd.ExecuteReader();
        var list = new List<DesignRecord>();
        while (rd.Read()) list.Add(Map(rd));
        return list;
    }

    public T? LoadDesign<T>(int appId, string kind, string name) where T : class
    {
        var json = Db.Scalar("SELECT Json FROM meta.Designs WHERE AppId = @a AND Kind = @k AND Name = @n", ("a", appId), ("k", kind), ("n", name)) as string;
        return json == null ? null : JsonSerializer.Deserialize<T>(json, Json);
    }

    /// <summary>デザインを保存する。oldName を渡すと名前の変更として扱う。</summary>
    public void SaveDesign(int appId, string kind, string name, object def, string? oldName = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("名前を入れてください");
        var json = JsonSerializer.Serialize(def, def.GetType(), Json);
        var from = oldName ?? name;
        if (from != name && Db.ScalarAs<int>("SELECT COUNT(*) FROM meta.Designs WHERE AppId = @a AND Kind = @k AND Name = @n", ("a", appId), ("k", kind), ("n", name)) > 0)
            throw new InvalidOperationException($"「{name}」は既にあります");
        var n = Db.Execute("UPDATE meta.Designs SET Name = @n, Json = @j, UpdatedAt = SYSDATETIME() WHERE AppId = @a AND Kind = @k AND Name = @f",
            ("n", name), ("j", json), ("a", appId), ("k", kind), ("f", from));
        if (n == 0)
            Db.Execute("INSERT INTO meta.Designs(AppId, Kind, Name, Json) VALUES (@a, @k, @n, @j)", ("a", appId), ("k", kind), ("n", name), ("j", json));
    }

    public void DeleteDesign(int appId, string kind, string name)
        => Db.Execute("DELETE FROM meta.Designs WHERE AppId = @a AND Kind = @k AND Name = @n", ("a", appId), ("k", kind), ("n", name));

    // ───────── 書き出し・読み込み ─────────

    public sealed class AppPackage
    {
        public string Format { get; set; } = "NoCodeStudio.App/1";
        public AppDef App { get; set; } = new();
        public List<DesignRecord> Designs { get; set; } = [];
        public Dictionary<string, List<Dictionary<string, object?>>> Data { get; set; } = [];
    }

    /// <summary>アプリの定義(と任意でデータ)を JSON にする。</summary>
    public string Export(int appId, bool withData, DataService? data = null)
    {
        var app = LoadApp(appId);
        var pkg = new AppPackage { App = app, Designs = ListDesigns(appId, null) };
        if (withData && data != null)
            foreach (var t in app.Tables.Where(t => t.AppliedName != null))
                pkg.Data[t.Key] = data.ExportRows(app, t);
        return JsonSerializer.Serialize(pkg, Json);
    }

    /// <summary>JSON から新しいアプリとして取り込む。DB への反映とデータ投入まで行う。</summary>
    public AppDef Import(string json, DataService data, string? newName = null)
    {
        var pkg = JsonSerializer.Deserialize<AppPackage>(json, Json) ?? throw new InvalidOperationException("読み込めない形式です");
        if (!pkg.Format.StartsWith("NoCodeStudio.App/")) throw new InvalidOperationException("ノーコード開発スタジオの書き出しファイルではありません");
        var src = pkg.App;
        var app = CreateApp(newName ?? src.Name, src.Description);
        app.Tables = src.Tables;
        foreach (var t in app.Tables)
        {
            t.AppliedName = null;
            foreach (var c in t.Columns) { c.AppliedName = null; c.AppliedSignature = null; }
        }
        SaveTables(app);
        var plan = PlanDdl(app);
        ApplyDdl(app, plan);
        foreach (var d in pkg.Designs)
            Db.Execute("INSERT INTO meta.Designs(AppId, Kind, Name, Json) VALUES (@a, @k, @n, @j)", ("a", app.Id), ("k", d.Kind), ("n", d.Name), ("j", d.Json));
        if (pkg.Data.Count > 0) data.ImportRows(app, pkg.Data);
        return LoadApp(app.Id);
    }
}
