using System.Data;
using Microsoft.Data.SqlClient;

namespace NoCodeStudio.Core.Data;

/// <summary>
/// ADO.NET の薄いラッパー。SQL はすべてパラメータ化し、値の文字列連結はしない。
/// </summary>
public sealed class Db
{
    public Db(string connectionString) => ConnectionString = connectionString;

    public string ConnectionString { get; }

    public SqlConnection Open()
    {
        var con = new SqlConnection(ConnectionString);
        con.Open();
        return con;
    }

    public static SqlCommand Command(SqlConnection con, SqlTransaction? tx, string sql, IEnumerable<KeyValuePair<string, object?>>? ps)
    {
        var cmd = new SqlCommand(sql, con, tx) { CommandTimeout = 120 };
        if (ps != null)
            foreach (var (k, v) in ps)
                cmd.Parameters.AddWithValue(k.StartsWith('@') ? k : "@" + k, v ?? DBNull.Value);
        return cmd;
    }

    public static Dictionary<string, object?> P(params (string Name, object? Value)[] ps)
        => ps.ToDictionary(p => p.Name, p => p.Value);

    public DataTable Table(string sql, params (string, object?)[] ps)
    {
        using var con = Open();
        using var cmd = Command(con, null, sql, P(ps));
        var dt = new DataTable();
        using var rd = cmd.ExecuteReader();
        dt.Load(rd);
        return dt;
    }

    public DataTable Table(string sql, IEnumerable<KeyValuePair<string, object?>> ps)
    {
        using var con = Open();
        using var cmd = Command(con, null, sql, ps);
        var dt = new DataTable();
        using var rd = cmd.ExecuteReader();
        dt.Load(rd);
        return dt;
    }

    public List<T> List<T>(string sql, Func<SqlDataReader, T> map, params (string, object?)[] ps)
    {
        using var con = Open();
        using var cmd = Command(con, null, sql, P(ps));
        using var rd = cmd.ExecuteReader();
        var list = new List<T>();
        while (rd.Read()) list.Add(map(rd));
        return list;
    }

    public int Execute(string sql, params (string, object?)[] ps)
    {
        using var con = Open();
        using var cmd = Command(con, null, sql, P(ps));
        return cmd.ExecuteNonQuery();
    }

    public object? Scalar(string sql, params (string, object?)[] ps)
    {
        using var con = Open();
        using var cmd = Command(con, null, sql, P(ps));
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public T ScalarAs<T>(string sql, params (string, object?)[] ps)
    {
        var v = Scalar(sql, ps);
        if (v == null) return default!;
        return (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public void InTransaction(Action<SqlConnection, SqlTransaction> work)
    {
        using var con = Open();
        using var tx = con.BeginTransaction();
        try
        {
            work(con, tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}

public static class ReaderExt
{
    public static string Str(this SqlDataReader r, string col) => r[col] is DBNull ? "" : Convert.ToString(r[col])!;
    public static int Int(this SqlDataReader r, string col) => r[col] is DBNull ? 0 : Convert.ToInt32(r[col]);
    public static decimal Dec(this SqlDataReader r, string col) => r[col] is DBNull ? 0m : Convert.ToDecimal(r[col]);
    public static DateTime? Date(this SqlDataReader r, string col) => r[col] is DBNull ? null : Convert.ToDateTime(r[col]);
    public static bool Bool(this SqlDataReader r, string col) => r[col] is not DBNull && Convert.ToBoolean(r[col]);
}
