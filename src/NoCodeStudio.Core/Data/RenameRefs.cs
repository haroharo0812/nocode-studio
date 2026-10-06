using System.Text.Json;
using NoCodeStudio.Core.Model;

namespace NoCodeStudio.Core.Data;

/// <summary>列の物理名を変えたとき、画面・レポート・ダッシュボードの中の項目パスを新しい名前に書き換える。</summary>
public static class RenameRefs
{
    public static string Apply(AppDef oldApp, AppDef newApp, string kind, string json)
    {
        try
        {
            switch (kind)
            {
                case DesignRecord.Form:
                {
                    var f = JsonSerializer.Deserialize<FormDef>(json, AppRepository.Json)!;
                    var bt = oldApp.Table(f.TableKey);
                    if (bt == null) return json;
                    foreach (var c in f.Controls) c.Field = Path(oldApp, newApp, bt, c.Field);
                    f.ListColumns = string.Join(",", f.ListColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(p => Path(oldApp, newApp, bt, p)));
                    return Reserialize(json, f);
                }
                case DesignRecord.Report:
                {
                    var r = JsonSerializer.Deserialize<ReportDef>(json, AppRepository.Json)!;
                    var bt = oldApp.Table(r.TableKey);
                    if (bt == null) return json;
                    r.GroupBy = Path(oldApp, newApp, bt, r.GroupBy);
                    r.SortBy = Path(oldApp, newApp, bt, r.SortBy);
                    foreach (var fc in r.Filters) fc.Field = Path(oldApp, newApp, bt, fc.Field);
                    foreach (var b in r.Bands)
                        foreach (var i in b.Items) i.Field = Path(oldApp, newApp, bt, i.Field);
                    return Reserialize(json, r);
                }
                case DesignRecord.Notify:
                {
                    var n = JsonSerializer.Deserialize<NotifyDef>(json, AppRepository.Json)!;
                    var bt = oldApp.Table(n.TableKey);
                    if (bt == null) return json;
                    n.WatchField = Path(oldApp, newApp, bt, n.WatchField);
                    foreach (var fc in n.Filters) fc.Field = Path(oldApp, newApp, bt, fc.Field);
                    return Reserialize(json, n);
                }
                case DesignRecord.Dashboard:
                {
                    var d = JsonSerializer.Deserialize<DashboardDef>(json, AppRepository.Json)!;
                    foreach (var w in d.Widgets)
                    {
                        var bt = oldApp.Table(w.TableKey);
                        if (bt == null) continue;
                        w.Dimension = Path(oldApp, newApp, bt, w.Dimension);
                        w.Series = Path(oldApp, newApp, bt, w.Series);
                        w.Measure = Path(oldApp, newApp, bt, w.Measure);
                        foreach (var fc in w.Filters) fc.Field = Path(oldApp, newApp, bt, fc.Field);
                    }
                    return Reserialize(json, d);
                }
            }
        }
        catch (JsonException)
        {
            // 壊れたデザインはそのまま残す
        }
        return json;
    }

    private static string Reserialize<T>(string original, T def)
    {
        var s = JsonSerializer.Serialize(def, AppRepository.Json);
        // 中身が同じなら元の文字列を返す(不要な更新をしない)
        var before = JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(original, AppRepository.Json), AppRepository.Json);
        return s == before ? original : s;
    }

    /// <summary>旧モデルでパスを辿り、各区切りを列 Key 経由で新しい物理名に置き換える。</summary>
    public static string Path(AppDef oldApp, AppDef newApp, TableDef baseOld, string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        var segs = path.Split('.');
        var t = baseOld;
        for (var i = 0; i < segs.Length; i++)
        {
            var col = t.Column(segs[i]);
            if (col == null) break;
            var nc = newApp.Table(t.Key)?.Columns.FirstOrDefault(c => c.Key == col.Key);
            if (nc != null) segs[i] = nc.Name;
            if (col.Type != FieldType.Lookup) break;
            var next = oldApp.Table(col.RefTableKey);
            if (next == null) break;
            t = next;
        }
        return string.Join('.', segs);
    }
}
