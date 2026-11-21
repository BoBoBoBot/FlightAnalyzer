namespace FlightAnalyzer.Models;

/// <summary>
/// 列的时间显示方式。默认 Raw：一律按存储数值显示，导入时不自动套时间格式。
/// 其余三种由右键图例标签手动指定，s/ms/μs 表示该列原始数据的单位类型。
/// </summary>
public enum TimeDisplayMode
{
    /// <summary>原始数值</summary>
    Raw,
    /// <summary>CSV 中原本就是字符串时间格式的列，沿用旧的时间刻度与显示</summary>
    StringTime,
    Seconds,
    Milliseconds,
    Microseconds
}

/// <summary>
/// 一次飞行的数据，包含多个参数列
/// </summary>
public class FlightData
{
    // === 计算列表头编解码 ===
    // 格式: ${列名}[RC公式]
    // 例如: ${功率}[$[RC[-3]]*$[RC[-4]]]

    /// <summary>编码: 将列名和RC公式组合为CSV表头</summary>
    public static string EncodeComputedHeader(string name, string rcFormula)
        => $"${{{name}}}[{rcFormula}]";

    /// <summary>解码: 从CSV表头提取列名和RC公式，若非计算列返回header原样</summary>
    public static (string Name, string RcFormula, bool IsComputed) ParseComputedHeader(string header)
    {
        // 匹配 ${name}[formula] — name不含"}[", formula取剩余直到末尾]
        if (header.StartsWith("${") && header.Length > 4)
        {
            int sepIdx = header.IndexOf("}[");
            if (sepIdx > 2 && header.EndsWith(']'))
            {
                string name = header.Substring(2, sepIdx - 2);
                string formula = header.Substring(sepIdx + 2, header.Length - sepIdx - 3);

                // 公式可能以函数开头（如 LOG10($[RC[-7]])），不能只认 "$[" 开头
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(formula))
                    return (name, formula, true);
            }
        }
        return (header, string.Empty, false);
    }

    /// <summary>飞行名称/文件名</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>文件路径</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>时间序列（秒）</summary>
    public double[] Time { get; set; } = [];

    /// <summary>参数字典：列名 → 值数组</summary>
    public Dictionary<string, double[]> Parameters { get; set; } = new();

    /// <summary>列顺序（保持CSV中的列排列，用于RC偏移计算）</summary>
    public List<string> ColumnOrder { get; set; } = new();

    /// <summary>
    /// 时间列集合（列名）。导入时标记，决定坐标轴是否用时间刻度。
    /// </summary>
    public HashSet<string> TimeColumns { get; set; } = new();

    /// <summary>
    /// CSV 中按字符串时间格式解析出来的列。只有这些列默认按时间显示；
    /// 数值时间戳（含从 0 开始的相对时间戳）默认按原始数值显示，需右键手动切换。
    /// </summary>
    public HashSet<string> StringTimeColumns { get; set; } = new();

    /// <summary>字符串时间列在 CSV 中的原始小数位数（秒的小数），用于按原精度显示</summary>
    public Dictionary<string, int> StringTimeDecimals { get; set; } = new();

    /// <summary>
    /// 值为 Unix 秒（绝对时间）的时间列。这类列不做"减首行"归一化，
    /// 坐标轴与图例直接按 yyyy-MM-dd HH:mm:ss 显示。
    /// </summary>
    public HashSet<string> AbsoluteTimeColumns { get; set; } = new();

    /// <summary>
    /// 绝对时间列的单位换算系数（列名 → 秒 = 值 × 系数）：秒 1、毫秒 1e-3、微秒 1e-6。
    /// </summary>
    public Dictionary<string, double> AbsoluteTimeScales { get; set; } = new();

    /// <summary>
    /// 各时间列的绝对时间起始值（列名 → 首行 DateTime）。
    /// 仅当该列原本是 yyyy-MM-dd HH:mm:ss 这类绝对时间时才有记录，
    /// 数值统一按"相对首行的秒数"存储，这里保留原始起点以便还原。
    /// </summary>
    public Dictionary<string, DateTime> TimeColumnStartTimes { get; set; } = new();

    /// <summary>计算列公式：列名 → 原始公式（如 "${电流}-${电流表}+10"）</summary>
    public Dictionary<string, string> ComputedColumnFormulas { get; set; } = new();

    /// <summary>计算列的RC格式公式：列名 → RC公式（如 "$[RC[-5]]-$[RC[-4]]+10"）</summary>
    public Dictionary<string, string> ComputedColumnRcFormulas { get; set; } = new();

    /// <summary>数据点数量</summary>
    public int PointCount => Time.Length;

    /// <summary>
    /// 判断某列是否为时间列（导入阶段的数据语义；不再决定图表的显示格式）。
    /// </summary>
    public bool IsTimeColumn(string columnName) => TimeColumns.Contains(columnName);

    /// <summary>
    /// 右键图例标签设置的显示模式；未设置的列一律按原始数值显示。
    /// </summary>
    public Dictionary<string, TimeDisplayMode> TimeDisplayModes { get; set; } = new();

    /// <summary>
    /// 存储值还原为原始值的乘数（如列名 ms 的列被归一化成秒，这里记 1000）。
    /// 用于把用户选的单位正确套回原始数据，而不是套在已归一化的存储值上。
    /// </summary>
    public Dictionary<string, double> RawValueFactors { get; set; } = new();

    public TimeDisplayMode GetTimeDisplayMode(string columnName)
        => TimeDisplayModes.TryGetValue(columnName, out var mode)
            ? mode
            : StringTimeColumns.Contains(columnName) ? TimeDisplayMode.StringTime : TimeDisplayMode.Raw;

    /// <summary>显示模式下：存储值 × 该系数 = Unix 秒</summary>
    public double GetTimeDisplayScale(string columnName)
    {
        double unit = GetTimeDisplayMode(columnName) switch
        {
            TimeDisplayMode.Seconds => 1.0,
            TimeDisplayMode.Milliseconds => 1e-3,
            TimeDisplayMode.Microseconds => 1e-6,
            _ => 1.0
        };
        double rawFactor = RawValueFactors.TryGetValue(columnName, out double f) ? f : 1.0;
        return unit * rawFactor;
    }

    /// <summary>
    /// 字符串时间列的显示偏移：CSV 原值当天的时间（秒），不加时区、不加日期；
    /// 数值时间戳列为 0，即从 00:00:00 开始累加。
    /// </summary>
    public double GetTimeDisplayOffsetSeconds(string columnName)
        => TimeColumnStartTimes.TryGetValue(columnName, out var start)
            ? start.TimeOfDay.TotalSeconds
            : 0;
}
