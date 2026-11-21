using System.Globalization;
using FlightAnalyzer.Models;

namespace FlightAnalyzer.Services;

/// <summary>
/// 时间轴格式化与刻度生成（秒 ↔ 时间文本）。
/// 统一 X 轴、Y 轴、鼠标悬停标签的显示规则，避免多处硬编码 MM:SS。
/// 显示规则：有小时用 H:MM:SS，否则 MM:SS；刻度步长小于 1 秒时带小数位。
/// </summary>
public static class TimeAxisFormatter
{
    /// <summary>候选刻度步长（秒），从毫秒级到 1 年</summary>
    private static readonly double[] NiceSteps =
    [
        0.001, 0.002, 0.005,
        0.01, 0.02, 0.05,
        0.1, 0.2, 0.5,
        1, 2, 5, 10, 15, 30,
        60, 120, 300, 600, 900, 1800,
        3600, 7200, 14400, 21600, 43200, 86400,
        172800, 604800, 2592000, 7776000, 31536000,
    ];

    /// <summary>按可视跨度挑选整齐的刻度步长，目标约 targetTicks 个刻度</summary>
    public static double PickStep(double span, int targetTicks = 8)
    {
        if (double.IsNaN(span) || double.IsInfinity(span) || span <= 0)
            return 1;

        targetTicks = Math.Max(2, targetTicks);
        double raw = span / targetTicks;

        double step;
        int idx = Array.FindIndex(NiceSteps, s => s >= raw);
        if (idx < 0)
        {
            // 超出候选表（跨度极大）：直接按跨度均分，避免退化成最小步长导致几百个刻度
            step = raw;
        }
        else if (idx == 0)
        {
            step = NiceSteps[0];
        }
        else
        {
            // 在相邻两个候选步长中选"刻度数更接近目标"的那个，
            // 避免 110 秒要 6 个刻度时直接跳到 30 秒步长、只剩 4 个刻度
            double bigger = NiceSteps[idx];
            double smaller = NiceSteps[idx - 1];
            double countWithBigger = span / bigger;
            double countWithSmaller = span / smaller;

            step = Math.Abs(countWithSmaller - targetTicks) < Math.Abs(countWithBigger - targetTicks)
                ? smaller
                : bigger;
        }

        // 兜底：刻度数超过目标 1.5 倍就按跨度均分，保证不会画出几百个标签
        if (span / step > targetTicks * 1.5)
            step = span / targetTicks;

        return step;
    }

    /// <summary>生成时间刻度：位置数组 + 对应标签</summary>
    /// <param name="unixTime">位置值为 Unix 秒时按日期时间显示</param>
    /// <param name="offsetSeconds">相对时间列的起点偏移（秒），Unix 时间戳列为 0</param>
    public static (double[] Positions, string[] Labels) BuildTicks(double min, double max, int targetTicks = 8,
        bool unixTime = false, double unixScale = 1, double offsetSeconds = 0)
    {
        if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max) || max <= min)
            return (Array.Empty<double>(), Array.Empty<string>());

        // 时间戳列可能是毫秒/微秒，步长必须按"秒"来挑，再换算回原始单位，
        // 否则会用秒级候选表去衡量毫秒值（出现 43.2 秒这种非整齐步长）
        double scale = unixTime ? unixScale : 1;
        double stepSeconds = PickStep((max - min) * scale, targetTicks);
        double step = stepSeconds / scale;

        var positions = new List<double>();

        // 从第一个不小于 min 的整数步长位置开始，保留 1e-9 容差抵消浮点误差
        double pos = Math.Ceiling(min / step - 1e-9) * step;
        for (int guard = 0; pos <= max + 1e-9 && guard < 500; guard++, pos += step)
            positions.Add(pos);

        var labels = new string[positions.Count];
        for (int i = 0; i < positions.Count; i++)
            labels[i] = unixTime
                ? FormatDateTime(positions[i], step, max - min, scale, offsetSeconds)
                : Format(positions[i], step);

        return (positions.ToArray(), labels);
    }

    /// <summary>把秒数格式化为时间文本，精度由刻度步长决定</summary>
    public static string Format(double seconds, double step)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds))
            return "--";

        int decimals = step >= 1 ? 0 : step >= 0.1 ? 1 : step >= 0.01 ? 2 : 3;

        long scale = 1;
        for (int i = 0; i < decimals; i++)
            scale *= 10;

        bool negative = seconds < 0;
        double abs = Math.Abs(seconds);

        // 先用整数单位做四舍五入，避免 59.999 被格式化成 "00:60.0"
        long units = (long)Math.Round(abs * scale, MidpointRounding.AwayFromZero);
        long totalSeconds = units / scale;
        long fraction = units % scale;

        long hours = totalSeconds / 3600;
        long minutes = totalSeconds % 3600 / 60;
        long secs = totalSeconds % 60;

        string text = hours > 0
            ? $"{hours}:{minutes:D2}:{secs:D2}"
            : $"{minutes:D2}:{secs:D2}";

        // 超过 2 天改用 "天 + 时:分"，避免出现 2160:00:00 这种难读的小时数
        if (hours >= 48)
            text = $"{hours / 24}d {hours % 24:D2}:{minutes:D2}";

        if (decimals > 0)
            text += "." + fraction.ToString(new string('0', decimals), CultureInfo.InvariantCulture);

        return negative ? "-" + text : text;
    }

    /// <summary>
    /// 时间戳 → 日期时间文本；跨天显示月-日，否则只显示时分秒。
    /// <paramref name="scale"/> 是"值 × scale = 秒"，用于毫秒/微秒时间戳。
    /// <paramref name="decimals"/> 传 0/3/6 时按该单位最高精度输出（图例标签、十字线标签）；
    /// 传 -1 时按刻度步长自适应（坐标轴刻度，避免长标签挤在一起）。
    /// </summary>
    public static string FormatDateTime(double unixValue, double step, double span,
        double scale = 1, double offsetSeconds = 0, int decimals = -1)
    {
        if (double.IsNaN(unixValue) || double.IsInfinity(unixValue))
            return "--";

        double seconds = unixValue * scale + offsetSeconds;
        double stepSeconds = step * scale;
        double spanSeconds = span * scale;

        var dt = DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime
            .AddSeconds(seconds)
            .ToLocalTime();

        bool showDate = spanSeconds >= 86400 || stepSeconds >= 3600;
        string datePart = showDate ? dt.ToString("MM-dd ", CultureInfo.InvariantCulture) : "";
        string timePart = dt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        int digits = decimals >= 0
            ? Math.Min(decimals, 6)
            : stepSeconds >= 1 ? 0 : stepSeconds >= 0.1 ? 1 : stepSeconds >= 0.01 ? 2 : 3;
        if (digits == 0)
            return datePart + timePart;

        string millis = dt.ToString("fff", CultureInfo.InvariantCulture);
        string micros = (dt.Ticks % TimeSpan.TicksPerSecond / 10L).ToString("D6", CultureInfo.InvariantCulture);
        string frac = digits <= 3 ? millis[..digits] : micros[..digits];
        return datePart + timePart + "." + frac;
    }

    /// <summary>鼠标悬停的日期时间文本；decimals 指定时按该单位最高精度显示</summary>
    public static string FormatHoverDateTime(double unixValue, double span,
        double scale = 1, double offsetSeconds = 0, int decimals = -1)
    {
        double spanSeconds = span * scale;
        double step = spanSeconds <= 2 ? 0.001 : spanSeconds <= 30 ? 0.01 : spanSeconds <= 600 ? 0.1 : 1;
        // step 是"秒"单位，换算回原始单位再格式化
        return FormatDateTime(unixValue, step / scale, span, scale, offsetSeconds, decimals);
    }

    /// <summary>原始数据类型对应的最高显示精度：秒 0 位、毫秒 3 位、微秒 6 位</summary>
    public static int DecimalsForMode(TimeDisplayMode mode) => mode switch
    {
        TimeDisplayMode.Seconds => 0,
        TimeDisplayMode.Milliseconds => 3,
        TimeDisplayMode.Microseconds => 6,
        _ => -1
    };

    /// <summary>鼠标悬停标签：按当前可视跨度决定小数位</summary>
    public static string FormatHover(double seconds, double span)
    {
        double step = span <= 2 ? 0.001 : span <= 30 ? 0.01 : span <= 600 ? 0.1 : 1;
        return Format(seconds, step);
    }
}
