using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using NoCodeStudio.Core.Model;
using NoCodeStudio.Core.Query;
using static NoCodeStudio.Core.Schema.SqlNames;

namespace NoCodeStudio.Core.Data;

public sealed class ValidationException(IReadOnlyList<string> errors) : Exception(string.Join(Environment.NewLine, errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>1 件ごとの追加・更新・削除を見張る(通知用)。見張り側の失敗は保存を止めない。</summary>
public interface IRecordObserver
{
    void Saved(AppDef app, TableDef table, int id, bool isNew, IReadOnlyDictionary<string, object?>? before);
    object? BeforeDelete(AppDef app, TableDef table, int id);
    void Deleted(object? state);
}

/// <summary>作ったテーブルのデータを読み書きする(実行画面・データ一覧・CSV 取込で使う)。</summary>
public sealed class DataService(Db db)
{
    public Db Db { get; } = db;

    /// <summary>画面・データ一覧からの 1 件ごとの保存・削除を知らせる先(通知)。CSV 取込・アプリの読み込みでは呼ばない。</summary>
    public IRecordObserver? Observer { get; set; }

    /// <summary>見張りの例外はここに残す(保存そのものは成功させる)。</summary>
    public Exception? LastObserverError { get; private set; }

    private void Observe(Action a)
    {
        if (Observer == null) return;
        try { a(); LastObserverError = null; }
        catch (Exception ex) { LastObserverError = ex; }
    }

    /// <summary>参照列の表示用の列名(一覧で参照先の表示項目を出すときの別名)。</summary>
    public static string DisplayAlias(string column) => column + "__表示";

    /// <summary>一覧。参照列は ID と表示文字の両方を返す。search はテキスト系の列と参照先の表示に部分一致。</summary>
    public DataTable List(AppDef app, TableDef table, string? search = null, int top = 1000, string? whereColumn = null, int? whereId = null)
    {
        var src = new SqlSource(app, table);
        var cols = new List<string> { "t0.[Id] AS [Id]" };
        var searchable = new List<string>();
        foreach (var c in table.Columns)
        {
            cols.Add($"t0.{Q(c.Name)} AS {Q(c.Name)}");
            if (c.Type == FieldType.Lookup)
            {
                var e = src.Expr(c.Name);
                cols.Add($"{e} AS {Q(DisplayAlias(c.Name))}");
                searchable.Add($"CAST({e} AS NVARCHAR(4000))");
            }
            else if (c.Type is FieldType.Text or FieldType.LongText or FieldType.Choice)
                searchable.Add($"t0.{Q(c.Name)}");
            else if (c.Type is FieldType.Integer or FieldType.Decimal or FieldType.Money)
                searchable.Add($"CAST(t0.{Q(c.Name)} AS NVARCHAR(50))");
        }
        cols.Add("t0.[CreatedAt] AS [CreatedAt]");
        cols.Add("t0.[UpdatedAt] AS [UpdatedAt]");
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(search) && searchable.Count > 0)
        {
            src.Parameters["@q"] = "%" + search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            where.Add("(" + string.Join(" OR ", searchable.Select(s => s + " LIKE @q")) + ")");
        }
        if (whereColumn != null)
        {
            var c = table.Column(whereColumn) ?? throw new InvalidOperationException($"列 {whereColumn} がありません");
            src.Parameters["@wid"] = (object?)whereId ?? DBNull.Value;
            where.Add($"t0.{Q(c.Name)} = @wid");
        }
        var sql = $"SELECT TOP ({Math.Max(1, top)}) {string.Join(", ", cols)} FROM {src.From}" +
                  (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") + " ORDER BY t0.[Id]";
        return Db.Table(sql, src.Parameters);
    }

    public int Count(AppDef app, TableDef table) => Db.ScalarAs<int>($"SELECT COUNT(*) FROM {Table(app, table.Name)}");

    public Dictionary<string, object?>? Get(AppDef app, TableDef table, int id)
    {
        var dt = Db.Table($"SELECT * FROM {Table(app, table.Name)} WHERE [Id] = @id", ("id", id));
        if (dt.Rows.Count == 0) return null;
        var row = dt.Rows[0];
        return dt.Columns.Cast<DataColumn>().ToDictionary(c => c.ColumnName, c => row[c] is DBNull ? null : row[c], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>入力値を列の型に変換する。変換できなければエラー文を返す。</summary>
    public static object? ConvertInput(ColumnDef c, object? raw, out string? error)
    {
        error = null;
        if (raw is null or DBNull) return null;
        if (raw is string s0 && string.IsNullOrWhiteSpace(s0)) return null;
        try
        {
            var ja = CultureInfo.GetCultureInfo("ja-JP");
            switch (c.Type)
            {
                case FieldType.Text:
                case FieldType.LongText:
                case FieldType.Choice:
                {
                    var s = Convert.ToString(raw, ja)!;
                    if (c.Type != FieldType.LongText && s.Length > c.Length) error = $"「{c}」は {c.Length} 文字以内で入れてください";
                    if (c.Type == FieldType.Choice && !c.ChoiceList.Contains(s)) error = $"「{c}」は選択肢({string.Join("/", c.ChoiceList)})から選んでください";
                    return s;
                }
                case FieldType.Integer:
                case FieldType.Lookup:
                    if (raw is string si) return int.Parse(si.Replace(",", "").Trim(), NumberStyles.Integer, ja);
                    return Convert.ToInt32(raw, ja);
                case FieldType.Decimal:
                case FieldType.Money:
                {
                    var d = raw is string sd ? decimal.Parse(sd.Replace(",", "").Replace("¥", "").Replace("￥", "").Trim(), NumberStyles.Number, ja) : Convert.ToDecimal(raw, ja);
                    return c.Type == FieldType.Money ? Math.Round(d, 0, MidpointRounding.AwayFromZero) : Math.Round(d, Math.Clamp(c.Scale, 0, 8), MidpointRounding.AwayFromZero);
                }
                case FieldType.Date:
                    return (raw is string sdt ? DateTime.Parse(sdt, ja) : Convert.ToDateTime(raw, ja)).Date;
                case FieldType.DateTime:
                    return raw is string sdt2 ? DateTime.Parse(sdt2, ja) : Convert.ToDateTime(raw, ja);
                case FieldType.YesNo:
                    if (raw is string sb) return sb.Trim() is "はい" or "1" or "true" or "True" or "TRUE" or "✓" or "○";
                    return Convert.ToBoolean(raw, ja);
                default:
                    return raw;
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            error = $"「{c}」の値 '{raw}' は{JpEnumConverter.Text(c.Type)}として読めません";
            return null;
        }
    }

    /// <summary>
    /// 1 件を保存する。id が null なら追加、あれば更新。values に無い列は更新しない(追加時は NULL)。
    /// 必須・型・選択肢・参照先の存在を検査し、問題があれば ValidationException。
    /// </summary>
    public int Save(AppDef app, TableDef table, int? id, IDictionary<string, object?> values)
    {
        var errors = new List<string>();
        var set = new List<(ColumnDef Col, object? Value)>();
        foreach (var c in table.Columns.Where(c => c.Type != FieldType.Formula))
        {
            var has = values.TryGetValue(c.Name, out var raw);
            if (!has && id != null) continue;
            var v = ConvertInput(c, raw, out var err);
            if (err != null) errors.Add(err);
            else if (v == null && c.Required) errors.Add($"「{c}」は必須です");
            else if (v is int rid && c.Type == FieldType.Lookup)
            {
                var rt = app.Table(c.RefTableKey);
                if (rt == null || Db.ScalarAs<int>($"SELECT COUNT(*) FROM {Table(app, rt.Name)} WHERE [Id] = @id", ("id", rid)) == 0)
                    errors.Add($"「{c}」の参照先(ID {rid})がありません");
            }
            set.Add((c, v));
        }
        if (id == null)
            foreach (var c in table.Columns.Where(c => c.Required && c.Type != FieldType.Formula && !set.Any(s => s.Col == c)))
                errors.Add($"「{c}」は必須です");
        if (errors.Count > 0) throw new ValidationException(errors.Distinct().ToList());

        var ps = new Dictionary<string, object?>();
        for (var i = 0; i < set.Count; i++) ps["@v" + i] = set[i].Value;
        if (id == null)
        {
            var sql = set.Count == 0
                ? $"INSERT INTO {Table(app, table.Name)} DEFAULT VALUES; SELECT CAST(SCOPE_IDENTITY() AS INT)"
                : $"INSERT INTO {Table(app, table.Name)} ({string.Join(", ", set.Select(s => Q(s.Col.Name)))}) VALUES ({string.Join(", ", set.Select((_, i) => "@v" + i))}); SELECT CAST(SCOPE_IDENTITY() AS INT)";
            int newId;
            using (var con = Db.Open())
            using (var cmd = Db.Command(con, null, sql, ps))
                newId = Convert.ToInt32(cmd.ExecuteScalar());
            Observe(() => Observer!.Saved(app, table, newId, true, null));
            return newId;
        }
        var before = Observer == null ? null : Get(app, table, id.Value);
        ps["@id"] = id.Value;
        var upd = $"UPDATE {Table(app, table.Name)} SET {string.Join(", ", set.Select((s, i) => $"{Q(s.Col.Name)} = @v{i}").Append("[UpdatedAt] = SYSDATETIME()"))} WHERE [Id] = @id";
        using (var con = Db.Open())
        using (var cmd = Db.Command(con, null, upd, ps))
            if (cmd.ExecuteNonQuery() == 0) throw new ValidationException(["保存しようとしたデータは既に削除されています"]);
        Observe(() => Observer!.Saved(app, table, id.Value, false, before));
        return id.Value;
    }

    public void Delete(AppDef app, TableDef table, int id)
    {
        object? state = null;
        Observe(() => state = Observer!.BeforeDelete(app, table, id));
        try
        {
            Db.Execute($"DELETE FROM {Table(app, table.Name)} WHERE [Id] = @id", ("id", id));
            Observe(() => Observer!.Deleted(state));
        }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw new ValidationException(["このデータは他のテーブルから参照されているため削除できません。先に参照している側を削除してください。"]);
        }
    }

    /// <summary>参照型のドロップダウンの候補(ID と表示文字)。</summary>
    public List<KeyValuePair<int, string>> LookupItems(AppDef app, TableDef refTable, int max = 5000)
    {
        var dc = refTable.ResolveDisplayColumn();
        var disp = dc == null ? "CAST([Id] AS NVARCHAR(20))" : $"CAST({Q(dc.Name)} AS NVARCHAR(4000))";
        return Db.List($"SELECT TOP ({max}) [Id], {disp} AS T FROM {Table(app, refTable.Name)} ORDER BY {(dc == null ? "[Id]" : Q(dc.Name))}, [Id]",
            r => new KeyValuePair<int, string>(r.Int("Id"), r.Str("T")));
    }

    // ───────── 書き出し・取り込み ─────────

    public List<Dictionary<string, object?>> ExportRows(AppDef app, TableDef t)
    {
        var dt = Db.Table($"SELECT * FROM {Table(app, t.Name)} ORDER BY [Id]");
        var computed = t.Columns.Where(c => c.Type == FieldType.Formula).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return dt.Rows.Cast<DataRow>().Select(r => dt.Columns.Cast<DataColumn>()
            .Where(c => !computed.Contains(c.ColumnName))
            .ToDictionary(c => c.ColumnName, c => r[c] is DBNull ? null : r[c])).ToList();
    }

    /// <summary>書き出したデータを ID ごと入れ直す(参照関係を保つため制約を一時的に止める)。</summary>
    public void ImportRows(AppDef app, Dictionary<string, List<Dictionary<string, object?>>> data)
    {
        Db.InTransaction((con, tx) =>
        {
            void X(string sql, Dictionary<string, object?>? ps = null)
            {
                using var cmd = Db.Command(con, tx, sql, ps);
                cmd.ExecuteNonQuery();
            }
            foreach (var t in app.Tables) X($"ALTER TABLE {Table(app, t.Name)} NOCHECK CONSTRAINT ALL");
            foreach (var (key, rows) in data)
            {
                var t = app.Table(key);
                if (t == null || rows.Count == 0) continue;
                X($"SET IDENTITY_INSERT {Table(app, t.Name)} ON");
                foreach (var row in rows)
                {
                    var cols = new List<string>();
                    var ps = new Dictionary<string, object?>();
                    foreach (var (k, v) in row)
                    {
                        var isSys = FieldCatalog.SystemColumns.Contains(k, StringComparer.OrdinalIgnoreCase);
                        var c = t.Column(k);
                        if (!isSys && (c == null || c.Type == FieldType.Formula)) continue;
                        cols.Add(Q(isSys ? FieldCatalog.SystemColumns.First(s => s.Equals(k, StringComparison.OrdinalIgnoreCase)) : c!.Name));
                        ps["@c" + ps.Count] = v is System.Text.Json.JsonElement je ? FromJson(je, c) : v;
                    }
                    X($"INSERT INTO {Table(app, t.Name)} ({string.Join(",", cols)}) VALUES ({string.Join(",", ps.Keys)})", ps);
                }
                X($"SET IDENTITY_INSERT {Table(app, t.Name)} OFF");
            }
            foreach (var t in app.Tables) X($"ALTER TABLE {Table(app, t.Name)} WITH CHECK CHECK CONSTRAINT ALL");
        });
    }

    private static object? FromJson(System.Text.Json.JsonElement e, ColumnDef? c)
    {
        switch (e.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Null: return null;
            case System.Text.Json.JsonValueKind.True: return true;
            case System.Text.Json.JsonValueKind.False: return false;
            case System.Text.Json.JsonValueKind.Number: return e.TryGetInt32(out var i) && c?.Type is not (FieldType.Decimal or FieldType.Money) ? i : e.GetDecimal();
            default:
                var s = e.GetString();
                if (c == null || c.Type is FieldType.Date or FieldType.DateTime) return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : s;
                return s;
        }
    }

    /// <summary>
    /// CSV を取り込む。1 行目は見出し(物理名か表示名)。参照列は ID か参照先の表示文字のどちらでもよい。
    /// 1 件でもエラーがあれば何も入れずに行番号つきのエラーを返す。
    /// </summary>
    public (int Inserted, List<string> Errors) ImportCsv(AppDef app, TableDef table, TextReader reader)
    {
        var rows = Csv.Read(reader);
        var errors = new List<string>();
        if (rows.Count == 0) return (0, ["CSV が空です"]);
        var header = rows[0];
        var map = new ColumnDef?[header.Count];
        for (var i = 0; i < header.Count; i++)
        {
            var h = header[i].Trim();
            map[i] = table.Columns.FirstOrDefault(c => c.Type != FieldType.Formula && (string.Equals(c.Name, h, StringComparison.OrdinalIgnoreCase) || c.DisplayName == h));
        }
        if (map.All(m => m == null)) return (0, ["見出し行に、このテーブルの項目名(物理名か表示名)がありません"]);

        var lookupMaps = new Dictionary<ColumnDef, Dictionary<string, int>>();
        foreach (var c in map.Where(m => m?.Type == FieldType.Lookup).Distinct())
        {
            var rt = app.Table(c!.RefTableKey);
            if (rt == null) continue;
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in LookupItems(app, rt, int.MaxValue)) d.TryAdd(kv.Value, kv.Key);
            lookupMaps[c] = d;
        }

        var prepared = new List<Dictionary<string, object?>>();
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < map.Length && i < row.Count; i++)
            {
                var c = map[i];
                if (c == null) continue;
                object? raw = row[i];
                if (c.Type == FieldType.Lookup && !string.IsNullOrWhiteSpace(row[i]) && !int.TryParse(row[i], out _))
                {
                    if (lookupMaps.TryGetValue(c, out var lm) && lm.TryGetValue(row[i].Trim(), out var rid)) raw = rid;
                    else { errors.Add($"{r + 1} 行目: 「{c}」の '{row[i]}' が参照先にありません"); continue; }
                }
                var v = ConvertInput(c, raw, out var err);
                if (err != null) errors.Add($"{r + 1} 行目: {err}");
                values[c.Name] = v;
            }
            foreach (var c in table.Columns.Where(c => c.Required && c.Type != FieldType.Formula))
                if (!values.TryGetValue(c.Name, out var v) || v == null) errors.Add($"{r + 1} 行目: 「{c}」は必須です");
            prepared.Add(values);
            if (errors.Count > 100) break;
        }
        if (errors.Count > 0) return (0, errors);

        Db.InTransaction((con, tx) =>
        {
            foreach (var values in prepared)
            {
                var cols = values.Keys.ToList();
                var ps = new Dictionary<string, object?>();
                for (var i = 0; i < cols.Count; i++) ps["@v" + i] = values[cols[i]];
                using var cmd = Db.Command(con, tx,
                    cols.Count == 0 ? $"INSERT INTO {Table(app, table.Name)} DEFAULT VALUES"
                        : $"INSERT INTO {Table(app, table.Name)} ({string.Join(",", cols.Select(Q))}) VALUES ({string.Join(",", ps.Keys)})", ps);
                cmd.ExecuteNonQuery();
            }
        });
        return (prepared.Count, errors);
    }
}
