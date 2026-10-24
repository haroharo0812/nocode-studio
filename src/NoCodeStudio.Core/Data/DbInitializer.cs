using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace NoCodeStudio.Core.Data;

/// <summary>DB が無ければ作り、メタデータのスキーマを流し込む。アプリが 1 つも無ければサンプルアプリを作る。</summary>
public static partial class DbInitializer
{
    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSplitter();

    public static void EnsureDatabase(string connectionString, bool withSample = true)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var dbName = b.InitialCatalog;
        b.InitialCatalog = "master";
        using (var con = new SqlConnection(b.ConnectionString))
        {
            con.Open();
            using var cmd = new SqlCommand("IF DB_ID(@n) IS NULL EXEC('CREATE DATABASE [' + @n + ']')", con);
            cmd.Parameters.AddWithValue("@n", dbName);
            cmd.ExecuteNonQuery();

            // SQL Server Express は新しい DB を AUTO_CLOSE ON で作る。使っていない間に DB が閉じ、
            // 起動のたびに開き直して数秒遅れるので OFF にする（既にある DB にも効く）
            using var autoClose = new SqlCommand(
                "IF EXISTS (SELECT 1 FROM sys.databases WHERE name = @n AND is_auto_close_on = 1) BEGIN DECLARE @off nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(@n) + N' SET AUTO_CLOSE OFF'; EXEC (@off); END", con);
            autoClose.Parameters.AddWithValue("@n", dbName);
            autoClose.ExecuteNonQuery();
        }

        var db = new Db(connectionString);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoCodeStudio.Core.Data.Schema.sql")!)
        using (var rd = new StreamReader(s))
        using (var con = db.Open())
            foreach (var batch in GoSplitter().Split(rd.ReadToEnd()).Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                using var cmd = new SqlCommand(batch, con);
                cmd.ExecuteNonQuery();
            }

        if (withSample && db.ScalarAs<int>("SELECT COUNT(*) FROM meta.Apps") == 0)
            SampleApp.Create(new AppRepository(db), new DataService(db), DateTime.Today);
        if (withSample) SampleApp.UpgradeExisting(new AppRepository(db));
    }

    /// <summary>テスト用: DB を消す。</summary>
    public static void DropDatabase(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var dbName = b.InitialCatalog;
        b.InitialCatalog = "master";
        SqlConnection.ClearAllPools();
        using var con = new SqlConnection(b.ConnectionString);
        con.Open();
        using var cmd = new SqlCommand($"IF DB_ID(@n) IS NOT NULL BEGIN ALTER DATABASE [{dbName.Replace("]", "]]")}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName.Replace("]", "]]")}]; END", con);
        cmd.Parameters.AddWithValue("@n", dbName);
        cmd.ExecuteNonQuery();
    }
}
