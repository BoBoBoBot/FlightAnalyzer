using System.Globalization;

namespace FlightAnalyzer.Services;

/// <summary>
/// 公式函数目录：既是解析器的求值表，也是"!"帮助窗口的数据源。
/// 变量用 ${列名} 引用（相当于 Excel 的单元格引用），函数写法与 Excel 基本一致。
/// </summary>
public static class FormulaFunctions
{
    public sealed class FunctionInfo
    {
        public required string Name { get; init; }
        public required string Syntax { get; init; }
        public required string Category { get; init; }
        public required string Description { get; init; }
        public required string Example { get; init; }
        public int MinArgs { get; init; }
        public int MaxArgs { get; init; } = int.MaxValue;
        public required Func<double[], double> Eval { get; init; }
    }

    // ---------- 取值辅助 ----------

    private static double Sum(double[] a) { double s = 0; foreach (var v in a) s += v; return s; }
    private static double Avg(double[] a) => a.Length == 0 ? double.NaN : Sum(a) / a.Length;
    private static double Min(double[] a) { double m = a[0]; foreach (var v in a) if (v < m) m = v; return m; }
    private static double Max(double[] a) { double m = a[0]; foreach (var v in a) if (v > m) m = v; return m; }
    private static double Median(double[] a)
    {
        var c = (double[])a.Clone();
        Array.Sort(c);
        int mid = c.Length / 2;
        return c.Length % 2 == 1 ? c[mid] : (c[mid - 1] + c[mid]) / 2.0;
    }

    private static int Digits(double[] a, int index, int fallback = 0)
        => a.Length > index ? (int)Math.Round(a[index]) : fallback;

    /// <summary>按指定位数舍入，支持负数位数（如 -1 表示十位）</summary>
    private static double RoundTo(double x, int digits, MidpointRounding mode)
    {
        if (digits == 0) return Math.Round(x, 0, mode);

        double f = Math.Pow(10, Math.Abs(digits));
        return digits > 0
            ? Math.Round(x * f, 0, mode) / f
            : Math.Round(x / f, 0, mode) * f;
    }

    /// <summary>Excel 式取整：沿远离/朝向零的方向进位到指定位数</summary>
    private static double RoundDirection(double x, int digits, bool awayFromZero)
    {
        if (x == 0) return 0;

        double f = Math.Pow(10, Math.Abs(digits));
        double scaled = digits > 0 ? Math.Abs(x) * f : Math.Abs(x) / f;
        double rounded = awayFromZero ? Math.Ceiling(scaled) : Math.Floor(scaled);
        double result = digits > 0 ? rounded / f : rounded * f;
        return Math.Sign(x) * result;
    }

    private static double CeilingTo(double x, double significance)
        => significance == 0 ? 0 : Math.Ceiling(x / significance) * significance;

    private static double FloorTo(double x, double significance)
        => significance == 0 ? 0 : Math.Floor(x / significance) * significance;

    /// <summary>DATETIME 系列共用：把年月日时分秒换算成 Unix 秒</summary>
    private static double BuildUnixSeconds(double[] a)
    {
        try
        {
            double seconds = a.Length > 5 ? a[5] : 0;
            var dt = new DateTime(
                (int)a[0], (int)a[1], (int)a[2],
                a.Length > 3 ? (int)a[3] : 0,
                a.Length > 4 ? (int)a[4] : 0,
                (int)Math.Floor(seconds),
                DateTimeKind.Local);

            return new DateTimeOffset(dt).ToUnixTimeSeconds() + (seconds - Math.Floor(seconds));
        }
        catch
        {
            return double.NaN;
        }
    }

    /// <summary>Unix 秒 → 本地时间</summary>
    private static DateTime ToLocal(double unixSeconds)
        => DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime.AddSeconds(unixSeconds).ToLocalTime();

    private static double Bool(bool b) => b ? 1 : 0;
    private static bool Truthy(double v) => v != 0;

    // ---------- 函数目录 ----------

    private static readonly List<FunctionInfo> _all =
    [
        // ===== 数学 =====
        new() { Name = "ABS", Category = "数学", Syntax = "ABS(x)", Description = "绝对值",
                Example = "ABS(${电流})", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Abs(a[0]) },
        new() { Name = "SIGN", Category = "数学", Syntax = "SIGN(x)", Description = "符号：正数返回 1，负数返回 -1，零返回 0",
                Example = "SIGN(${位置})", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Sign(a[0]) },
        new() { Name = "SQRT", Category = "数学", Syntax = "SQRT(x)", Description = "平方根（x 为负时返回 NaN）",
                Example = "SQRT(${功率})", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Sqrt(a[0]) },
        new() { Name = "POWER", Category = "数学", Syntax = "POWER(x, y)", Description = "x 的 y 次方，等价于 x^y",
                Example = "POWER(${电流}, 2)", MinArgs = 2, MaxArgs = 2, Eval = a => Math.Pow(a[0], a[1]) },
        new() { Name = "EXP", Category = "数学", Syntax = "EXP(x)", Description = "自然常数 e 的 x 次方",
                Example = "EXP(${温度}/10)", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Exp(a[0]) },
        new() { Name = "LN", Category = "数学", Syntax = "LN(x)", Description = "自然对数（x ≤ 0 时返回 NaN）",
                Example = "LN(${电压})", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Log(a[0]) },
        new() { Name = "LOG10", Category = "数学", Syntax = "LOG10(x)", Description = "以 10 为底的对数",
                Example = "LOG10(${电压})", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Log10(a[0]) },
        new() { Name = "LOG", Category = "数学", Syntax = "LOG(x, 底数)", Description = "指定底数的对数",
                Example = "LOG(${电压}, 2)", MinArgs = 2, MaxArgs = 2, Eval = a => Math.Log(a[0], a[1]) },
        new() { Name = "ROUND", Category = "数学", Syntax = "ROUND(x, 位数)", Description = "四舍五入到指定位数，位数为负则舍入到十位/百位",
                Example = "ROUND(${电流}, 2)", MinArgs = 1, MaxArgs = 2,
                Eval = a => RoundTo(a[0], Digits(a, 1), MidpointRounding.AwayFromZero) },
        new() { Name = "ROUNDUP", Category = "数学", Syntax = "ROUNDUP(x, 位数)", Description = "沿远离零方向进位",
                Example = "ROUNDUP(${电压}, 1)", MinArgs = 1, MaxArgs = 2,
                Eval = a => RoundDirection(a[0], Digits(a, 1), awayFromZero: true) },
        new() { Name = "ROUNDDOWN", Category = "数学", Syntax = "ROUNDDOWN(x, 位数)", Description = "朝零方向截断",
                Example = "ROUNDDOWN(${电压}, 1)", MinArgs = 1, MaxArgs = 2,
                Eval = a => RoundDirection(a[0], Digits(a, 1), awayFromZero: false) },
        new() { Name = "INT", Category = "数学", Syntax = "INT(x)", Description = "向下取整（负数也向下，同 Excel）",
                Example = "INT(${位置}/100)", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Floor(a[0]) },
        new() { Name = "TRUNC", Category = "数学", Syntax = "TRUNC(x, 位数)", Description = "截断到指定位数，不四舍五入",
                Example = "TRUNC(${电流}, 1)", MinArgs = 1, MaxArgs = 2,
                Eval = a => RoundDirection(a[0], Digits(a, 1), awayFromZero: false) },
        new() { Name = "CEILING", Category = "数学", Syntax = "CEILING(x, 基数)", Description = "向上取到基数的整数倍（基数默认 1）",
                Example = "CEILING(${位置}, 10)", MinArgs = 1, MaxArgs = 2,
                Eval = a => CeilingTo(a[0], a.Length > 1 ? a[1] : 1) },
        new() { Name = "FLOOR", Category = "数学", Syntax = "FLOOR(x, 基数)", Description = "向下取到基数的整数倍（基数默认 1）",
                Example = "FLOOR(${位置}, 10)", MinArgs = 1, MaxArgs = 2,
                Eval = a => FloorTo(a[0], a.Length > 1 ? a[1] : 1) },
        new() { Name = "MOD", Category = "数学", Syntax = "MOD(x, y)", Description = "取余，结果符号跟除数（同 Excel）",
                Example = "MOD(${位置}, 360)", MinArgs = 2, MaxArgs = 2,
                Eval = a => a[1] == 0 ? double.NaN : a[0] - a[1] * Math.Floor(a[0] / a[1]) },
        new() { Name = "PI", Category = "数学", Syntax = "PI()", Description = "圆周率 π",
                Example = "2*PI()*${转速}", MinArgs = 0, MaxArgs = 0, Eval = _ => Math.PI },

        // ===== 统计（按参数计算，一行一个结果）=====
        new() { Name = "SUM", Category = "统计", Syntax = "SUM(a, b, ...)", Description = "参数求和",
                Example = "SUM(${A}, ${B}, 5)", MinArgs = 1, Eval = Sum },
        new() { Name = "AVERAGE", Category = "统计", Syntax = "AVERAGE(a, b, ...)", Description = "参数平均值（可用别名 AVG）",
                Example = "AVERAGE(${温度1}, ${温度2})", MinArgs = 1, Eval = Avg },
        new() { Name = "MIN", Category = "统计", Syntax = "MIN(a, b, ...)", Description = "参数最小值",
                Example = "MIN(${A}, ${B})", MinArgs = 1, Eval = Min },
        new() { Name = "MAX", Category = "统计", Syntax = "MAX(a, b, ...)", Description = "参数最大值",
                Example = "MAX(${A}, ${B})", MinArgs = 1, Eval = Max },
        new() { Name = "MEDIAN", Category = "统计", Syntax = "MEDIAN(a, b, ...)", Description = "参数中位数",
                Example = "MEDIAN(${A}, ${B}, ${C})", MinArgs = 1, Eval = Median },
        new() { Name = "FIRST", Category = "统计", Syntax = "FIRST(${列名})", Description = "取该列第一个有值的单元格（整列通用，与当前行无关）",
                Example = "${Altitude} - FIRST(${Altitude})", MinArgs = 1, MaxArgs = 1, Eval = a => a[0] },
        new() { Name = "LAST", Category = "统计", Syntax = "LAST(${列名})", Description = "取该列最后一个有值的单元格（整列通用，与当前行无关）",
                Example = "${Altitude} / LAST(${Altitude})", MinArgs = 1, MaxArgs = 1, Eval = a => a[0] },

        // ===== 三角函数（弧度）=====
        new() { Name = "SIN", Category = "三角", Syntax = "SIN(x)", Description = "正弦（x 为弧度）",
                Example = "SIN(RADIANS(${角度}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Sin(a[0]) },
        new() { Name = "COS", Category = "三角", Syntax = "COS(x)", Description = "余弦（x 为弧度）",
                Example = "COS(RADIANS(${角度}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Cos(a[0]) },
        new() { Name = "TAN", Category = "三角", Syntax = "TAN(x)", Description = "正切（x 为弧度）",
                Example = "TAN(RADIANS(${角度}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Tan(a[0]) },
        new() { Name = "ASIN", Category = "三角", Syntax = "ASIN(x)", Description = "反正弦，返回弧度",
                Example = "DEGREES(ASIN(${比值}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Asin(a[0]) },
        new() { Name = "ACOS", Category = "三角", Syntax = "ACOS(x)", Description = "反余弦，返回弧度",
                Example = "DEGREES(ACOS(${比值}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Acos(a[0]) },
        new() { Name = "ATAN", Category = "三角", Syntax = "ATAN(x)", Description = "反正切，返回弧度",
                Example = "DEGREES(ATAN(${斜率}))", MinArgs = 1, MaxArgs = 1, Eval = a => Math.Atan(a[0]) },
        new() { Name = "ATAN2", Category = "三角", Syntax = "ATAN2(y, x)", Description = "四象限反正切，返回弧度",
                Example = "DEGREES(ATAN2(${Y}, ${X}))", MinArgs = 2, MaxArgs = 2, Eval = a => Math.Atan2(a[0], a[1]) },
        new() { Name = "DEGREES", Category = "三角", Syntax = "DEGREES(x)", Description = "弧度转角度",
                Example = "DEGREES(${弧度})", MinArgs = 1, MaxArgs = 1, Eval = a => a[0] * 180.0 / Math.PI },
        new() { Name = "RADIANS", Category = "三角", Syntax = "RADIANS(x)", Description = "角度转弧度",
                Example = "SIN(RADIANS(30))", MinArgs = 1, MaxArgs = 1, Eval = a => a[0] * Math.PI / 180.0 },

        // ===== 时间 =====
        new() { Name = "DATETIME", Category = "时间", Syntax = "DATETIME(年, 月, 日[, 时, 分, 秒])",
                Description = "把日期时间换算成 Unix 时间戳（秒，1970 起算，本地时区）。结果落在时间戳区间的列会被当成绝对时间列，坐标轴与图例直接按日期显示",
                Example = "DATETIME(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => BuildUnixSeconds(a) },
        new() { Name = "DATETIME_MS", Category = "时间", Syntax = "DATETIME_MS(年, 月, 日[, 时, 分, 秒])",
                Description = "同 DATETIME，但结果是毫秒时间戳",
                Example = "DATETIME_MS(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => BuildUnixSeconds(a) * 1000.0 },
        new() { Name = "DATETIME_US", Category = "时间", Syntax = "DATETIME_US(年, 月, 日[, 时, 分, 秒])",
                Description = "同 DATETIME，但结果是微秒时间戳",
                Example = "DATETIME_US(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => BuildUnixSeconds(a) * 1e6 },
        new() { Name = "UNIXTIME", Category = "时间", Syntax = "UNIXTIME(年, 月, 日[, 时, 分, 秒])",
                Description = "同 DATETIME（秒级时间戳，取整）",
                Example = "UNIXTIME(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => Math.Floor(BuildUnixSeconds(a)) },
        new() { Name = "UNIXTIME_MS", Category = "时间", Syntax = "UNIXTIME_MS(年, 月, 日[, 时, 分, 秒])",
                Description = "毫秒级时间戳（取整）",
                Example = "UNIXTIME_MS(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => Math.Floor(BuildUnixSeconds(a) * 1000.0) },
        new() { Name = "UNIXTIME_US", Category = "时间", Syntax = "UNIXTIME_US(年, 月, 日[, 时, 分, 秒])",
                Description = "微秒级时间戳（取整）",
                Example = "UNIXTIME_US(2026, 6, 3, 9, 4, 34)", MinArgs = 3, MaxArgs = 6,
                Eval = a => Math.Floor(BuildUnixSeconds(a) * 1e6) },
        new() { Name = "YEAR", Category = "时间", Syntax = "YEAR(时间戳)", Description = "取 Unix 时间戳对应的年（本地时区）",
                Example = "YEAR(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a => ToLocal(a[0]).Year },
        new() { Name = "MONTH", Category = "时间", Syntax = "MONTH(时间戳)", Description = "取月（1~12）",
                Example = "MONTH(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a => ToLocal(a[0]).Month },
        new() { Name = "DAY", Category = "时间", Syntax = "DAY(时间戳)", Description = "取日（1~31）",
                Example = "DAY(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a => ToLocal(a[0]).Day },
        new() { Name = "HOUR", Category = "时间", Syntax = "HOUR(时间戳)", Description = "取时（0~23）",
                Example = "HOUR(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a => ToLocal(a[0]).Hour },
        new() { Name = "MINUTE", Category = "时间", Syntax = "MINUTE(时间戳)", Description = "取分（0~59）",
                Example = "MINUTE(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a => ToLocal(a[0]).Minute },
        new() { Name = "SECOND", Category = "时间", Syntax = "SECOND(时间戳)", Description = "取秒（0~59，含小数）",
                Example = "SECOND(${Time})", MinArgs = 1, MaxArgs = 1,
                Eval = a =>
                {
                    var dt = ToLocal(a[0]);
                    return dt.Second + (a[0] - Math.Floor(a[0]));
                } },

        // ===== 逻辑 =====
        new() { Name = "IF", Category = "逻辑", Syntax = "IF(条件, 真值, 假值)", Description = "条件为真（非 0）取第二个参数，否则取第三个",
                Example = "IF(${电流}>10, 1, 0)", MinArgs = 3, MaxArgs = 3,
                Eval = a => Truthy(a[0]) ? a[1] : a[2] },
        new() { Name = "AND", Category = "逻辑", Syntax = "AND(a, b, ...)", Description = "全部非 0 返回 1，否则 0",
                Example = "AND(${A}>0, ${B}>0)", MinArgs = 1, Eval = a => Bool(a.All(Truthy)) },
        new() { Name = "OR", Category = "逻辑", Syntax = "OR(a, b, ...)", Description = "任一非 0 返回 1，否则 0",
                Example = "OR(${A}>100, ${B}>100)", MinArgs = 1, Eval = a => Bool(a.Any(Truthy)) },
        new() { Name = "NOT", Category = "逻辑", Syntax = "NOT(x)", Description = "取反：0 返回 1，非 0 返回 0",
                Example = "NOT(${标志})", MinArgs = 1, MaxArgs = 1, Eval = a => Bool(!Truthy(a[0])) },
    ];

    /// <summary>别名（不计入帮助列表）</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AVG"] = "AVERAGE",
    };

    private static Dictionary<string, FunctionInfo> ByName = null!;

    /// <summary>时间拆解函数的毫秒/微秒版本（按秒版本的同一套逻辑生成）</summary>
    private static readonly (string Name, string Desc, Func<double, double> Get)[] TimeParts =
    [
        ("YEAR", "取年（YYYY）", v => ToLocal(v).Year),
        ("MONTH", "取月（1~12）", v => ToLocal(v).Month),
        ("DAY", "取日（1~31）", v => ToLocal(v).Day),
        ("HOUR", "取时（0~23）", v => ToLocal(v).Hour),
        ("MINUTE", "取分（0~59）", v => ToLocal(v).Minute),
        ("SECOND", "取秒（0~59，含小数）", v => ToLocal(v).Second + (v - Math.Floor(v))),
    ];

    static FormulaFunctions()
    {
        foreach (var (name, desc, get) in TimeParts)
        {
            _all.Add(new FunctionInfo
            {
                Name = name + "_MS",
                Category = "时间",
                Syntax = $"{name}_MS(毫秒时间戳)",
                Description = desc + "，输入按毫秒时间戳解释",
                Example = $"{name}_MS(${{TimeMs}})",
                MinArgs = 1,
                MaxArgs = 1,
                Eval = a => get(a[0] / 1000.0),
            });

            _all.Add(new FunctionInfo
            {
                Name = name + "_US",
                Category = "时间",
                Syntax = $"{name}_US(微秒时间戳)",
                Description = desc + "，输入按微秒时间戳解释",
                Example = $"{name}_US(${{TimeUs}})",
                MinArgs = 1,
                MaxArgs = 1,
                Eval = a => get(a[0] / 1e6),
            });
        }

        ByName = BuildIndex();
    }

    private static Dictionary<string, FunctionInfo> BuildIndex()
    {
        var dict = new Dictionary<string, FunctionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in _all)
            dict[f.Name] = f;
        return dict;
    }

    /// <summary>全部函数（按分类排序，供帮助窗口展示）</summary>
    public static IReadOnlyList<FunctionInfo> All => _all;

    /// <summary>按名称查找函数（大小写不敏感，支持别名）</summary>
    public static bool TryGet(string name, out FunctionInfo info)
    {
        if (Aliases.TryGetValue(name, out var target))
            name = target;
        return ByName.TryGetValue(name, out info!);
    }

    /// <summary>运算符说明（供帮助窗口展示）</summary>
    public static IReadOnlyList<(string Op, string Desc, string Example)> Operators { get; } =
    [
        ("${列名}", "引用某一列的值（相当于 Excel 的单元格引用）", "${电流} - ${电流表}"),
        ("+  -  *  /", "四则运算，可用括号改变优先级", "(${A} + ${B}) / 2"),
        ("^", "乘方，等价 POWER(x, y)", "${转速}^2"),
        (">  <  >=  <=  =  <>", "比较运算，成立返回 1，否则 0（可配合 IF）", "IF(${温度} >= 80, 1, 0)"),
        ("函数调用", "函数名不区分大小写，参数用英文逗号分隔", "ROUND(${电流}, 2)"),
    ];

    /// <summary>把帮助窗口里的一条函数格式化成可插入的片段</summary>
    public static string ToInsertText(FunctionInfo info)
    {
        int p = info.Syntax.IndexOf('(');
        return p > 0 ? info.Syntax[..(p + 1)] : info.Name + "(";
    }

    internal static string FormatNumber(double v)
        => double.IsNaN(v) ? "NaN" : v.ToString("G6", CultureInfo.InvariantCulture);
}
