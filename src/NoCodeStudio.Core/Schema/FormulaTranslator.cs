using System.Text;
using NoCodeStudio.Core.Model;

namespace NoCodeStudio.Core.Schema;

/// <summary>
/// 計算式型の式 ( [数量] * [単価] など ) を SQL Server の計算列の式に変換する。
/// 列参照・数値・文字列・演算子・許可した関数だけを通し、それ以外はエラーにする。
/// </summary>
public static class FormulaTranslator
{
    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ROUND", "ABS", "ISNULL", "COALESCE", "YEAR", "MONTH", "DAY", "DATEDIFF", "DATEADD",
        "LEN", "UPPER", "LOWER", "CONCAT", "CEILING", "FLOOR", "IIF",
    };

    private static readonly HashSet<string> DateParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "YEAR", "QUARTER", "MONTH", "WEEK", "DAY", "HOUR", "MINUTE",
    };

    /// <summary>成功なら null、失敗ならエラー文。</summary>
    public static string? Translate(TableDef table, string expr, out string sql)
    {
        sql = "";
        if (string.IsNullOrWhiteSpace(expr)) return "計算式が空です";
        var sb = new StringBuilder();
        var depth = 0;
        var i = 0;
        var tokens = 0;
        while (i < expr.Length)
        {
            var ch = expr[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            tokens++;
            if (ch == '[')
            {
                var end = expr.IndexOf(']', i);
                if (end < 0) return "[ に対応する ] がありません";
                var name = expr[(i + 1)..end].Trim();
                var col = table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                          ?? table.Columns.FirstOrDefault(c => c.DisplayName == name);
                if (name.Equals("Id", StringComparison.OrdinalIgnoreCase)) sb.Append("[Id]");
                else if (col == null) return $"項目 [{name}] がありません";
                else if (col.Type == FieldType.Formula) return $"計算式の中で計算式の項目 [{name}] は使えません";
                else sb.Append(SqlNames.Q(col.Name));
                i = end + 1;
            }
            else if (char.IsAsciiDigit(ch) || (ch == '.' && i + 1 < expr.Length && char.IsAsciiDigit(expr[i + 1])))
            {
                var st = i;
                while (i < expr.Length && (char.IsAsciiDigit(expr[i]) || expr[i] == '.')) i++;
                var num = expr[st..i];
                if (num.Count(c => c == '.') > 1) return $"数値 {num} が正しくありません";
                sb.Append(num);
            }
            else if (ch == '\'' || ch == '「')
            {
                var close = ch == '\'' ? '\'' : '」';
                var text = new StringBuilder();
                i++;
                var closed = false;
                while (i < expr.Length)
                {
                    if (expr[i] == close)
                    {
                        if (close == '\'' && i + 1 < expr.Length && expr[i + 1] == '\'') { text.Append('\''); i += 2; continue; }
                        closed = true;
                        i++;
                        break;
                    }
                    text.Append(expr[i]);
                    i++;
                }
                if (!closed) return "文字列が閉じていません";
                sb.Append("N'").Append(text.ToString().Replace("'", "''")).Append('\'');
            }
            else if ("+-*/%,".Contains(ch)) { sb.Append(' ').Append(ch).Append(' '); i++; }
            else if (ch == '=' || ch == '<' || ch == '>')
            {
                // IIF の条件用。<= >= <> を 1 トークンにする
                var op = ch.ToString();
                if (i + 1 < expr.Length && (expr[i + 1] == '=' || (ch == '<' && expr[i + 1] == '>'))) { op += expr[i + 1]; i++; }
                sb.Append(' ').Append(op).Append(' ');
                i++;
            }
            else if (ch == '(') { depth++; sb.Append('('); i++; }
            else if (ch == ')') { depth--; if (depth < 0) return ") が多すぎます"; sb.Append(')'); i++; }
            else if (char.IsAsciiLetter(ch))
            {
                var st = i;
                while (i < expr.Length && char.IsAsciiLetterOrDigit(expr[i])) i++;
                var word = expr[st..i];
                var j = i;
                while (j < expr.Length && char.IsWhiteSpace(expr[j])) j++;
                var call = j < expr.Length && expr[j] == '(';
                if (call && word.Equals("TODAY", StringComparison.OrdinalIgnoreCase))
                {
                    // TODAY() → 今日の日付
                    var k = j + 1;
                    while (k < expr.Length && char.IsWhiteSpace(expr[k])) k++;
                    if (k >= expr.Length || expr[k] != ')') return "TODAY() に引数は指定できません";
                    sb.Append("CAST(GETDATE() AS DATE)");
                    i = k + 1;
                }
                else if (call && Functions.Contains(word)) sb.Append(word.ToUpperInvariant());
                else if (!call && DateParts.Contains(word)) sb.Append(word.ToUpperInvariant());
                else return $"{word} は使えません(使える関数: {string.Join(" ", Functions.Order())} TODAY)";
            }
            else return $"使えない文字 '{ch}' があります";
        }
        if (depth != 0) return "かっこの数が合いません";
        if (tokens == 0) return "計算式が空です";
        sql = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        return null;
    }
}
