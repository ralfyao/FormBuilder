using System.Globalization;
using System.Text;

namespace FormBuilder;

/// <summary>
/// 計算欄位的公式：欄位名稱和數字做 + - * /，可以用括號，例如 (達成客戶要求的能力 + 提升經營效能的企圖) * 0.5。
/// 欄位名稱有空白或運算符號時用 [ ] 括起來；欄位沒填當成 0；除以 0 或欄位不是數字時算不出來（回傳 null）。
/// 彙總函數（明細清單的執行後動作用）：SUM、AVG、COUNT、MAX、MIN、STD（樣本標準差）、STDP（母體標準差），
/// 括號裡是明細欄位，例如 SUM(金額) * 1.05。
/// 文字串接（像 Access）：用 &amp; 把文字、欄位、算式接起來，文字用 "雙引號" 或 '單引號' 括起來，例如 100 - 單價1 / 單價 * 100 &amp; "%"；
/// &amp; 的優先順序最低（先算完 + - * / 再接），單獨一個欄位接起來時用它原本的文字（不會當成數字）。
/// NOW()：目前的日期（yyyy/MM/dd），是文字，用 &amp; 接，例如 "列印日期：" &amp; NOW()
/// 文字函數：LEFT(欄位, n) 取左邊 n 個字、RIGHT(欄位, n) 取右邊 n 個字、MID(欄位, 起點, n) 從第幾個字（從 1 算）取 n 個字（n 省略 = 取到最後），
/// 結果是文字，可以用 &amp; 接，例如 "No." &amp; RIGHT(單號, 5)；第一個參數也可以是 "文字" 或用 &amp; 接起來的文字
/// 條件（像 Access）：IIF(條件, 成立時, 不成立時)，條件用 = &lt;&gt; &lt; &gt; &lt;= &gt;= 比較（兩邊都是數字照數字比，否則照文字比），
/// 只寫一個值時不是 0 / 不是空白 = 成立；可以一層包一層，例如 IIF(WEEKDAY(日期) = 1, "日", IIF(WEEKDAY(日期) = 2, "一", "六"))
/// WEEKDAY(日期)：星期幾的數字，星期日 = 1 … 星期六 = 7（同 Access）；日期沒填算不出來。
/// 從 Access 貼過來前面的 = 可以留著
/// </summary>
public static class Formula
{
    /// <summary>公式用到的欄位名稱（不重複，照出現順序）；格式不對時丟 FormatException</summary>
    public static List<string> Names(string formula) =>
        Tokenize(formula).Where(t => t.Kind == TokenKind.Name).Select(t => t.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>彙總函數括號裡的明細欄位（不重複，照出現順序）；格式不對時丟 FormatException</summary>
    public static List<string> AggregateColumns(string formula) =>
        Tokenize(formula).Where(t => t.Kind == TokenKind.Arg).Select(t => t.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>支援的彙總函數</summary>
    public static readonly string[] Aggregates = { "SUM", "AVG", "COUNT", "MAX", "MIN", "STD", "STDP" };

    /// <summary>支援的文字函數</summary>
    public static readonly string[] TextFunctions = { "LEFT", "RIGHT", "MID" };

    /// <summary>其他函數：條件、星期、時間相差分鐘數、分鐘數轉 時:分</summary>
    public static readonly string[] OtherFunctions = { "IIF", "WEEKDAY", "TIMEDIFF", "HHMM", "ROUND" };

    /// <summary>公式有用到彙總函數（SUM、AVG…）：要從明細加總，Grid 同一列的公式不算這種</summary>
    public static bool HasAggregate(string formula)
    {
        try { return Tokenize(formula).Any(t => t.Kind == TokenKind.Func); }
        catch (FormatException) { return false; }
    }

    /// <summary>
    /// 彙總一欄明細的值（空白的列不算，COUNT 算有值的列數）。沒有任何值時 SUM、COUNT = 0，其他算不出來（丟 FormatException）
    /// </summary>
    public static decimal Aggregate(string function, IEnumerable<object> values)
    {
        var present = values.Where(v => v is not (null or DBNull) && !(v is string s && s.Trim() == "")).ToList();
        // COUNT 只算有值的列數：日期、文字欄位也可以數，不用轉成數字
        if (function.Equals("COUNT", StringComparison.OrdinalIgnoreCase)) return present.Count;
        var numbers = present.Select(ToNumber).ToList();
        if (function.Equals("SUM", StringComparison.OrdinalIgnoreCase)) return numbers.Sum();
        if (numbers.Count == 0) throw new FormatException($"{function} 沒有資料");
        switch (function.ToUpperInvariant())
        {
            case "AVG": return numbers.Average();
            case "MAX": return numbers.Max();
            case "MIN": return numbers.Min();
            case "STD":
            case "STDP":
            {
                bool sample = function.Equals("STD", StringComparison.OrdinalIgnoreCase);
                if (sample && numbers.Count < 2) throw new FormatException("STD 至少要 2 筆");
                decimal avg = numbers.Average();
                double variance = (double)numbers.Sum(n => (n - avg) * (n - avg)) / (sample ? numbers.Count - 1 : numbers.Count);
                return (decimal)Math.Sqrt(variance);
            }
            default: throw new FormatException($"公式不支援 {function}( )");
        }
    }

    /// <summary>文字公式：有用 &amp; 串接、"引號" 文字、NOW() 或 LEFT / RIGHT / MID，結果是文字（用 EvaluateText 算）</summary>
    public static bool IsText(string formula)
    {
        try { return Tokenize(formula).Any(t => t.Kind is TokenKind.Text or TokenKind.Now or TokenKind.TextFunc or TokenKind.Hhmm || t is { Kind: TokenKind.Op, Text: "&" }); }
        catch (FormatException) { return false; }
    }

    /// <summary>公式只有 NOW()（列印樣板的元件可以照「格式」印日期時間）</summary>
    public static bool IsNowOnly(string formula)
    {
        try { return Tokenize(formula) is [{ Kind: TokenKind.Now }]; }
        catch (FormatException) { return false; }
    }

    /// <summary>NOW() 印出來的日期</summary>
    public static string NowText() => DateTime.Now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    /// <summary>檢查公式：格式不對、用到 knownNames 以外的名稱時回傳錯誤訊息；沒問題回傳 null</summary>
    public static string Check(string formula, IEnumerable<string> knownNames)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        try
        {
            var parser = new Parser(Tokenize(formula), _ => 0m, (_, _) => 1m, _ => "") { Strict = true };
            if (IsText(formula)) parser.ParseText(v => v.ToString(CultureInfo.InvariantCulture));
            else parser.Parse();
            var known = new HashSet<string>(knownNames, StringComparer.OrdinalIgnoreCase);
            var unknown = Names(formula).Where(n => !known.Contains(n)).ToList();
            return unknown.Count == 0 ? null : "公式裡這些欄位不在畫面上：" + string.Join("、", unknown);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// 計算公式；valueOf 取欄位的值（null、DBNull、空白 = 0），aggregateOf(函數, 明細欄位) 算彙總函數（null = 不能用彙總函數）。
    /// 算不出來（格式不對、除以 0、欄位不是數字）回傳 null
    /// </summary>
    public static decimal? Evaluate(string formula, Func<string, object> valueOf, Func<string, string, decimal> aggregateOf = null)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        try
        {
            return new Parser(Tokenize(formula), name => ToNumber(valueOf(name)),
                              aggregateOf ?? ((f, name) => throw new FormatException($"這裡不能用 {f}({name})")),
                              name => ToText(valueOf(name), -1)).Parse();
        }
        catch (Exception ex) when (ex is FormatException or DivideByZeroException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>
    /// 計算文字公式（有 &amp; 串接）：算式的結果照 decimals 格式化（&lt; 0 = 自動），單獨的欄位用它原本的文字（沒填 = 空字串）。
    /// 算不出來回傳 null
    /// </summary>
    public static string EvaluateText(string formula, Func<string, object> valueOf, int decimals, Func<string, string, decimal> aggregateOf = null)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        try
        {
            return new Parser(Tokenize(formula), name => ToNumber(valueOf(name)),
                              aggregateOf ?? ((f, name) => throw new FormatException($"這裡不能用 {f}({name})")),
                              name => ToText(valueOf(name), decimals))
                .ParseText(v => Format(v, decimals));
        }
        catch (Exception ex) when (ex is FormatException or DivideByZeroException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>欄位值接進文字：沒填 = 空字串，數字照小數位數，日期 yyyy/MM/dd（有時間才帶時間）</summary>
    private static string ToText(object value, int decimals) => value switch
    {
        null or DBNull => "",
        string s => s.TrimEnd(),
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy/MM/dd") : d.ToString("yyyy/MM/dd HH:mm"),
        TimeSpan t => TypeHelper.FormatTime(t),
        bool b => b ? "是" : "否",
        decimal or double or float or int or long or short or byte => Format(Convert.ToDecimal(value, CultureInfo.InvariantCulture), decimals),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture),
    };

    /// <summary>欄位值轉成數字：沒填 = 0，勾選框 = 1 / 0，時間（time 欄位或 08:30 這種文字）= 當天第幾分鐘，文字要是數字</summary>
    private static decimal ToNumber(object value) => value switch
    {
        null or DBNull => 0m,
        bool b => b ? 1m : 0m,
        TimeSpan t => (decimal)t.TotalMinutes,
        string s when s.Trim() == "" => 0m,
        string s when s.Contains(':') || s.Contains('：') => (decimal)TypeHelper.ParseTime(s).Value.TotalMinutes,
        string s => decimal.Parse(s.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture),
        _ => Convert.ToDecimal(value, CultureInfo.CurrentCulture),
    };

    /// <summary>計算結果顯示在畫面上（欄位、文字標籤）：同 Format，再加千分號，例如 80,700.00</summary>
    public static string Display(decimal value, int decimals) =>
        decimals >= 0 ? Math.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("N" + decimals, CultureInfo.CurrentCulture)
                      : Math.Round(value, 4, MidpointRounding.AwayFromZero).ToString("#,##0.####", CultureInfo.CurrentCulture);

    /// <summary>計算結果轉成要顯示的文字：decimals &lt; 0 = 自動（最多 4 位小數，去掉尾端的 0）</summary>
    public static string Format(decimal value, int decimals) =>
        decimals >= 0 ? Math.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals, CultureInfo.CurrentCulture)
                      : Math.Round(value, 4, MidpointRounding.AwayFromZero).ToString("0.####", CultureInfo.CurrentCulture);

    /// <summary>Func = 彙總函數（後面接括號）；Arg = 彙總函數括號裡的明細欄位名稱；Text = 引號括起來的文字；Now = NOW()；
    /// TextFunc = 文字函數 LEFT / RIGHT / MID（後面接括號）；Comma = 函數參數之間的逗號；Iif = IIF(；Weekday = WEEKDAY(
    /// 比較 = &lt;&gt; &lt; &gt; &lt;= &gt;= 也是 Op</summary>
    private enum TokenKind { Number, Name, Op, LParen, RParen, Func, Arg, Text, Now, TextFunc, Comma, Iif, Weekday, TimeDiff, Hhmm, Round }

    private static bool IsCompare(Token t) => t is { Kind: TokenKind.Op, Text: "=" or "<>" or "<" or ">" or "<=" or ">=" };

    private record Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string formula)
    {
        var tokens = new List<Token>();
        string s = formula ?? "";
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if ("+-*/&".Contains(c)) { tokens.Add(new Token(TokenKind.Op, c.ToString())); i++; continue; }
            if (c is '=' or '<' or '>')
            {
                // 比較：= <> < > <= >=
                string op = i + 1 < s.Length && (c, s[i + 1]) is ('<', '>') or ('<', '=') or ('>', '=') ? s.Substring(i, 2) : c.ToString();
                tokens.Add(new Token(TokenKind.Op, op));
                i += op.Length;
                continue;
            }
            if (c is '"' or '\'')
            {
                // 文字：同一種引號括起來，裡面連打兩個引號 = 一個引號
                var text = new StringBuilder();
                for (i++; ; i++)
                {
                    if (i >= s.Length) throw new FormatException($"公式的文字少了結尾的 {c}");
                    if (s[i] != c) { text.Append(s[i]); continue; }
                    if (i + 1 < s.Length && s[i + 1] == c) { text.Append(c); i++; continue; }
                    break;
                }
                tokens.Add(new Token(TokenKind.Text, text.ToString()));
                i++;
                continue;
            }
            if (c == '(' || c == '（') { tokens.Add(new Token(TokenKind.LParen, "(")); i++; continue; }
            if (c == ')' || c == '）') { tokens.Add(new Token(TokenKind.RParen, ")")); i++; continue; }
            if (c == ',' || c == '，') { tokens.Add(new Token(TokenKind.Comma, ",")); i++; continue; }
            if (c == '[')
            {
                int end = s.IndexOf(']', i + 1);
                if (end < 0) throw new FormatException("公式的 [ 沒有對應的 ]");
                string name = s[(i + 1)..end].Trim();
                if (name == "") throw new FormatException("公式裡有空的 [ ]");
                tokens.Add(new Token(TokenKind.Name, name));
                i = end + 1;
                continue;
            }
            if (char.IsDigit(c) || c == '.')
            {
                int start = i;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                tokens.Add(new Token(TokenKind.Number, s[start..i]));
                continue;
            }
            // 欄位名稱：連續到空白、運算符號、括號為止（中文欄位名稱不用括起來）
            var sb = new StringBuilder();
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && !"+-*/&()（）[]\"',，=<>".Contains(s[i])) sb.Append(s[i++]);
            tokens.Add(new Token(TokenKind.Name, sb.ToString()));
        }
        // 從 Access 貼過來的公式前面有 =
        if (tokens.Count > 0 && tokens[0] is { Kind: TokenKind.Op, Text: "=" }) tokens.RemoveAt(0);
        // NOW()：目前的日期，變成一個 Now 符號
        for (int t = 0; t + 2 < tokens.Count; t++)
        {
            if (tokens[t].Kind == TokenKind.Name && tokens[t].Text.Equals("NOW", StringComparison.OrdinalIgnoreCase)
                && tokens[t + 1].Kind == TokenKind.LParen && tokens[t + 2].Kind == TokenKind.RParen)
            {
                tokens[t] = new Token(TokenKind.Now, "NOW()");
                tokens.RemoveRange(t + 1, 2);
            }
        }
        // 名稱後面接左括號的是彙總函數，括號裡的是明細欄位
        for (int t = 0; t + 1 < tokens.Count; t++)
        {
            if (tokens[t].Kind != TokenKind.Name || tokens[t + 1].Kind != TokenKind.LParen) continue;
            string function = tokens[t].Text.ToUpperInvariant();
            if (function == "NOW") throw new FormatException("NOW 的寫法是 NOW()，括號裡不用放東西");
            if (TextFunctions.Contains(function)) { tokens[t] = new Token(TokenKind.TextFunc, function); continue; }   // 參數在 Parser 解析
            if (function == "IIF") { tokens[t] = new Token(TokenKind.Iif, function); continue; }
            if (function == "WEEKDAY") { tokens[t] = new Token(TokenKind.Weekday, function); continue; }
            if (function == "TIMEDIFF") { tokens[t] = new Token(TokenKind.TimeDiff, function); continue; }
            if (function == "HHMM") { tokens[t] = new Token(TokenKind.Hhmm, function); continue; }
            if (function == "ROUND") { tokens[t] = new Token(TokenKind.Round, function); continue; }
            if (!Aggregates.Contains(function))
                throw new FormatException($"公式不支援「{tokens[t].Text}( )」，可以用：{string.Join("、", Aggregates)}、{string.Join("、", TextFunctions)}、{string.Join("、", OtherFunctions)}、NOW()");
            if (t + 3 >= tokens.Count || tokens[t + 2].Kind != TokenKind.Name || tokens[t + 3].Kind != TokenKind.RParen)
                throw new FormatException($"{function} 的寫法是 {function}(明細欄位)，例如 {function}(金額)");
            tokens[t] = new Token(TokenKind.Func, function);
            tokens[t + 2] = new Token(TokenKind.Arg, tokens[t + 2].Text);
        }
        return tokens;
    }

    /// <summary>
    /// 文字 = 片段 (&amp; 片段)*；片段 = "文字" | 單獨的欄位 | 文字函數 | 運算式；文字函數 = LEFT|RIGHT(文字, 運算式) | MID(文字, 運算式[, 運算式])；
    /// 運算式 = 項 (+|- 項)*；項 = 因子 (*|/ 因子)*；因子 = 數字 | 欄位 | 函數(明細欄位) | 文字函數（要是數字） | (運算式) | -因子
    /// </summary>
    private sealed class Parser
    {
        private readonly List<Token> tokens;
        private readonly Func<string, decimal> valueOf;
        private readonly Func<string, string, decimal> aggregateOf;
        private readonly Func<string, string> textOf;
        private int pos;

        /// <summary>檢查公式用：IIF 兩邊都要算（檢查格式），WEEKDAY 的日期沒填當成可以算</summary>
        public bool Strict { get; init; }

        /// <param name="textOf">欄位原本的文字（文字公式裡單獨接起來的欄位用）</param>
        public Parser(List<Token> tokens, Func<string, decimal> valueOf, Func<string, string, decimal> aggregateOf, Func<string, string> textOf = null)
        {
            this.tokens = tokens;
            this.valueOf = valueOf;
            this.aggregateOf = aggregateOf;
            this.textOf = textOf ?? (name => valueOf(name).ToString(CultureInfo.CurrentCulture));
        }

        public decimal Parse()
        {
            if (tokens.Count == 0) throw new FormatException("公式是空的");
            decimal value = Expression();
            if (pos < tokens.Count) throw new FormatException($"公式在「{tokens[pos].Text}」附近格式不正確");
            return value;
        }

        /// <summary>算式結果接進文字時的格式（ParseText 會換成呼叫端給的格式）</summary>
        private Func<decimal, string> format = v => v.ToString("0.####", CultureInfo.InvariantCulture);

        /// <param name="format">算式結果轉成文字</param>
        public string ParseText(Func<decimal, string> format)
        {
            if (tokens.Count == 0) throw new FormatException("公式是空的");
            this.format = format;
            string text = TextExpression();
            if (pos < tokens.Count) throw new FormatException($"公式在「{tokens[pos].Text}」附近格式不正確");
            return text;
        }

        /// <summary>片段 (&amp; 片段)*</summary>
        private string TextExpression()
        {
            var text = new StringBuilder(Piece());
            while (Peek is { Kind: TokenKind.Op, Text: "&" })
            {
                pos++;
                text.Append(Piece());
            }
            return text.ToString();
        }

        /// <summary>這個位置是一段文字的結尾：後面沒東西、接 &amp;、函數參數的 , )、或是 IIF 條件的比較符號</summary>
        private bool EndsPiece(int index) =>
            index >= tokens.Count || tokens[index] is { Kind: TokenKind.Op, Text: "&" } or { Kind: TokenKind.Comma } or { Kind: TokenKind.RParen }
            || IsCompare(tokens[index]);

        private string Piece()
        {
            var t = Peek ?? throw new FormatException("公式不完整（& 後面少了文字或欄位）");
            bool alone = EndsPiece(pos + 1);
            if (t.Kind == TokenKind.Text && alone) { pos++; return t.Text; }
            if (t.Kind == TokenKind.Now && alone) { pos++; return NowText(); }
            if (t.Kind == TokenKind.Name && alone) { pos++; return textOf(t.Text); }
            if (t.Kind == TokenKind.TextFunc)
            {
                int start = pos;
                string text = CallText();
                if (EndsPiece(pos)) return text;
                pos = start;                                     // 後面還有 + - * /：當成數字算
            }
            if (t.Kind == TokenKind.Iif)
            {
                int start = pos;
                string text = CallIif(numeric: false);
                if (EndsPiece(pos)) return text;
                pos = start;                                     // 後面還有 + - * /：兩邊當成數字算
            }
            if (t.Kind == TokenKind.Hhmm)
            {
                string text = CallHhmm();
                if (!EndsPiece(pos)) throw new FormatException(HhmmIsText);
                return text;
            }
            return format(Expression());
        }

        private const string HhmmIsText = "HHMM( ) 的結果是文字（例如 2:30），只能單獨使用或用 & 接起來；要算小時請用 分鐘數 / 60";

        /// <summary>這個參數是不是單獨一個沒填的欄位（TIMEDIFF 的起、訖沒填時不算）</summary>
        private bool IsEmptyName(int start, int end) =>
            end - start == 1 && tokens[start].Kind == TokenKind.Name && textOf(tokens[start].Text).Trim() == "";

        /// <summary>TIMEDIFF(起, 訖)：訖 - 起 的分鐘數，訖比起早當成跨午夜（加 24 小時）；起或訖沒填 = 0。pos 在 TIMEDIFF 上</summary>
        private decimal CallTimeDiff()
        {
            const string usage = "TIMEDIFF 的寫法是 TIMEDIFF(起, 訖)，例如 TIMEDIFF(起, 訖) / 60 算時數";
            pos += 2;                                            // TIMEDIFF、(
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            int startA = pos;
            decimal from = Expression();
            bool emptyA = IsEmptyName(startA, pos);
            if (Peek is not { Kind: TokenKind.Comma }) throw new FormatException(usage);
            pos++;
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            int startB = pos;
            decimal to = Expression();
            bool emptyB = IsEmptyName(startB, pos);
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException(Peek is { Kind: TokenKind.Comma } ? usage : "TIMEDIFF( ) 的括號沒有成對");
            pos++;
            if (emptyA || emptyB) return 0m;
            decimal minutes = to - from;
            return minutes < 0 ? minutes + 1440 : minutes;
        }

        /// <summary>ROUND(數字, 小數位數)：四捨五入（.5 一律進位）；小數位數省略 = 0，負數 = 整數位（-1 = 十位）；pos 在 ROUND 上</summary>
        private decimal CallRound()
        {
            const string usage = "ROUND 的寫法是 ROUND(數字, 小數位數)，例如 ROUND(TIMEDIFF(起, 訖) / 60, 1)；小數位數省略 = 取整數";
            pos += 2;                                            // ROUND、(
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            decimal value = Expression();
            int digits = 0;
            if (Peek is { Kind: TokenKind.Comma })
            {
                pos++;
                if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
                digits = (int)Math.Truncate(Math.Clamp(Expression(), -20m, 20m));
            }
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException(Peek is { Kind: TokenKind.Comma } ? usage : "ROUND( ) 的括號沒有成對");
            pos++;
            if (digits >= 0) return Math.Round(value, Math.Min(digits, 28), MidpointRounding.AwayFromZero);
            decimal scale = (decimal)Math.Pow(10, -digits);
            return Math.Round(value / scale, MidpointRounding.AwayFromZero) * scale;
        }

        /// <summary>HHMM(分鐘數)：轉成「時:分」文字，例如 150 → 2:30；pos 在 HHMM 上</summary>
        private string CallHhmm()
        {
            const string usage = "HHMM 的寫法是 HHMM(分鐘數)，例如 HHMM(TIMEDIFF(起, 訖))";
            pos += 2;                                            // HHMM、(
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            decimal value = Expression();
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException(Peek is { Kind: TokenKind.Comma } ? usage : "HHMM( ) 的括號沒有成對");
            pos++;
            long total = (long)Math.Round(value, MidpointRounding.AwayFromZero);
            long abs = Math.Abs(total);
            return (total < 0 ? "-" : "") + $"{abs / 60}:{abs % 60:00}";
        }

        /// <summary>IIF(條件, 成立時, 不成立時)；pos 在 IIF 上。numeric = 兩邊照數字算（回傳數字的文字，不四捨五入）</summary>
        private string CallIif(bool numeric)
        {
            const string usage = "IIF 的寫法是 IIF(條件, 成立時, 不成立時)，例如 IIF(數量 > 0, \"有\", \"無\")";
            pos += 2;                                            // IIF、(（Tokenize 確認過後面是左括號）
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            bool condition = Condition();
            string result = null;
            for (int branch = 0; branch < 2; branch++)
            {
                if (Peek is not { Kind: TokenKind.Comma }) throw new FormatException(usage);
                pos++;
                if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
                bool chosen = condition == (branch == 0);
                if (chosen || Strict)
                {
                    string value = numeric ? Expression().ToString(CultureInfo.InvariantCulture) : TextExpression();
                    if (chosen) result = value;
                }
                else pos = ArgumentEnd(pos);                     // 沒選到的那邊不用算（例如欄位不是數字也沒關係）
            }
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException(Peek is { Kind: TokenKind.Comma } ? usage : "IIF( ) 的括號沒有成對");
            pos++;
            return result;
        }

        /// <summary>從 index 開始的函數參數到哪裡結束（同一層的 , 或 )）</summary>
        private int ArgumentEnd(int index)
        {
            for (int depth = 0; index < tokens.Count; index++)
            {
                if (tokens[index].Kind == TokenKind.LParen) depth++;
                else if (tokens[index].Kind == TokenKind.RParen) { if (depth-- == 0) return index; }
                else if (tokens[index].Kind == TokenKind.Comma && depth == 0) return index;
            }
            return index;
        }

        /// <summary>IIF 的條件：值 比較 值；只有一個值時不是 0、不是空白 = 成立</summary>
        private bool Condition()
        {
            int leftStart = pos;
            object left = Operand();
            if (!IsCompare(Peek ?? new Token(TokenKind.Comma, "")))
                return left is decimal d ? d != 0 : ((string)left).Trim() != "";
            string op = tokens[pos++].Text;
            if (Peek is null or { Kind: TokenKind.Comma or TokenKind.RParen }) throw new FormatException($"IIF 的條件「{op}」後面少了要比較的值");
            int rightStart = pos;
            object right = Operand();
            int end = pos;
            int compare;
            if (left is decimal a && right is decimal b) compare = a.CompareTo(b);
            else
            {
                // 有一邊是文字：兩邊都照文字比（數字那邊重新取成文字）
                string x = left as string ?? OperandText(leftStart);
                string y = right as string ?? OperandText(rightStart);
                pos = end;
                compare = string.Compare(x.TrimEnd(), y.TrimEnd(), StringComparison.CurrentCultureIgnoreCase);
            }
            if (IsCompare(Peek ?? new Token(TokenKind.Comma, ""))) throw new FormatException("IIF 的條件一次只能比一次，要比多個請把 IIF 包起來");
            return op switch
            {
                "=" => compare == 0,
                "<>" => compare != 0,
                "<" => compare < 0,
                ">" => compare > 0,
                "<=" => compare <= 0,
                _ => compare >= 0,
            };
        }

        /// <summary>條件的一邊：算得出數字就是數字（decimal），不然當成文字（string）</summary>
        private object Operand()
        {
            int start = pos;
            try
            {
                decimal value = Expression();
                if (EndsPiece(pos)) return value;
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { }
            return OperandText(start);
        }

        private string OperandText(int start)
        {
            pos = start;
            return TextExpression();
        }

        /// <summary>WEEKDAY(日期)：星期日 = 1 … 星期六 = 7；pos 在 WEEKDAY 上</summary>
        private decimal CallWeekday()
        {
            const string usage = "WEEKDAY 的寫法是 WEEKDAY(日期欄位)，例如 WEEKDAY(日期)";
            pos += 2;                                            // WEEKDAY、(
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            string text = TextExpression().Trim();
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException(Peek is { Kind: TokenKind.Comma } ? usage : "WEEKDAY( ) 的括號沒有成對");
            pos++;
            if (text == "" && Strict) return 1m;
            if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var date)
                && !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                throw new FormatException(text == "" ? "WEEKDAY 的日期沒有填" : $"WEEKDAY 的「{text}」不是日期");
            return (int)date.DayOfWeek + 1;
        }

        /// <summary>LEFT(文字, n)、RIGHT(文字, n)、MID(文字, 起點[, n])；pos 在函數名稱上</summary>
        private string CallText()
        {
            string function = tokens[pos].Text;
            string usage = function == "MID"
                ? "MID 的寫法是 MID(欄位, 起點, 字數)，例如 MID(單號, 3, 4)；字數省略 = 取到最後"
                : $"{function} 的寫法是 {function}(欄位, 字數)，例如 {function}(單號, 5)";
            pos += 2;                                            // 函數名稱、(（Tokenize 確認過後面是左括號）
            if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
            string text = TextExpression();
            var numbers = new List<int>();
            while (Peek is { Kind: TokenKind.Comma })
            {
                pos++;
                if (Peek is null or { Kind: TokenKind.RParen or TokenKind.Comma }) throw new FormatException(usage);
                numbers.Add((int)Math.Truncate(Math.Clamp(Expression(), -1_000_000m, 1_000_000m)));
            }
            if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException($"{function}( ) 的括號沒有成對");
            pos++;
            switch (function)
            {
                case "LEFT":
                case "RIGHT":
                {
                    if (numbers.Count != 1) throw new FormatException(usage);
                    int n = Math.Clamp(numbers[0], 0, text.Length);
                    return function == "LEFT" ? text[..n] : text[(text.Length - n)..];
                }
                default:                                         // MID
                {
                    if (numbers.Count is not (1 or 2)) throw new FormatException(usage);
                    int start = Math.Max(numbers[0], 1) - 1;
                    if (start >= text.Length) return "";
                    int n = numbers.Count == 2 ? Math.Clamp(numbers[1], 0, text.Length - start) : text.Length - start;
                    return text.Substring(start, n);
                }
            }
        }

        private Token Peek => pos < tokens.Count ? tokens[pos] : null;

        private decimal Expression()
        {
            decimal value = Term();
            while (Peek is { Kind: TokenKind.Op, Text: "+" or "-" } op)
            {
                pos++;
                decimal right = Term();
                value = op.Text == "+" ? value + right : value - right;
            }
            return value;
        }

        private decimal Term()
        {
            decimal value = Factor();
            while (Peek is { Kind: TokenKind.Op, Text: "*" or "/" } op)
            {
                pos++;
                decimal right = Factor();
                value = op.Text == "*" ? value * right : value / (right == 0 ? 1 : right);// 除以 0 丟 DivideByZeroException -> 改為:如分母0則分母改為1
            }
            return value;
        }

        private decimal Factor()
        {
            var t = Peek ?? throw new FormatException("公式不完整（最後少了數字或欄位）");
            pos++;
            switch (t.Kind)
            {
                case TokenKind.Number:
                    if (!decimal.TryParse(t.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                        throw new FormatException($"公式裡的數字「{t.Text}」格式不正確");
                    return number;
                case TokenKind.Name:
                    return valueOf(t.Text);
                case TokenKind.Func:
                    pos += 3;                                    // (、明細欄位、) 在 Tokenize 檢查過了
                    return aggregateOf(t.Text, tokens[pos - 2].Text);
                case TokenKind.LParen:
                    decimal value = Expression();
                    if (Peek is { Kind: TokenKind.Op, Text: "&" }) throw new FormatException("& 不能放在括號裡，請把括號拿掉（& 本來就最後才接）");
                    if (Peek is not { Kind: TokenKind.RParen }) throw new FormatException("公式的括號沒有成對");
                    pos++;
                    return value;
                case TokenKind.Op when t.Text == "-":
                    return -Factor();
                case TokenKind.Op when t.Text == "+":
                    return Factor();
                case TokenKind.Text:
                    throw new FormatException($"文字「{t.Text}」只能用 & 接起來，不能做 + - * /");
                case TokenKind.Now:
                    throw new FormatException("NOW() 是日期，只能單獨使用或用 & 接起來，不能做 + - * /");
                case TokenKind.TextFunc:
                {
                    // LEFT / RIGHT / MID 取出來的是數字時可以拿來算，例如 RIGHT(單號, 3) + 1
                    pos--;
                    string text = CallText().Trim();
                    if (text == "") return 0m;
                    if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var parsed))
                        throw new FormatException($"{t.Text}( ) 取出來的「{text}」不是數字，不能做 + - * /（要接文字請用 &）");
                    return parsed;
                }
                case TokenKind.Iif:
                {
                    pos--;
                    string text = CallIif(numeric: true);
                    return decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
                }
                case TokenKind.Weekday:
                    pos--;
                    return CallWeekday();
                case TokenKind.TimeDiff:
                    pos--;
                    return CallTimeDiff();
                case TokenKind.Round:
                    pos--;
                    return CallRound();
                case TokenKind.Hhmm:
                    throw new FormatException(HhmmIsText);
                case TokenKind.Op when IsCompare(t):
                    throw new FormatException($"比較符號「{t.Text}」只能放在 IIF 的條件裡，例如 IIF(數量 {t.Text} 0, \"是\", \"否\")");
                case TokenKind.Comma:
                    throw new FormatException("逗號只能放在函數的括號裡分隔參數");
                case TokenKind.Op when t.Text == "&":
                    throw new FormatException("& 要放在兩段文字或算式中間，而且不能放在括號裡");
                default:
                    throw new FormatException($"公式在「{t.Text}」附近格式不正確");
            }
        }
    }
}
