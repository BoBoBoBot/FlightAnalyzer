using SkiaSharp;

namespace FlightAnalyzer.Services;

/// <summary>
/// 时间刻度生成器：按"当前可视范围 + 轴像素长度 + 标签实测宽度"动态生成时间刻度。
/// 与 ScottPlot 的 NumericAutomatic 一样每次渲染都重算，缩放后刻度会自动跟随，
/// 不像 NumericManual 那样位置固定（放大后刻度变稀甚至消失、标签精度也不匹配）。
/// </summary>
public class TimeTickGenerator : ScottPlot.ITickGenerator
{
    /// <summary>刻度数量上限</summary>
    public int MaxTickCount { get; set; } = 12;

    /// <summary>相邻刻度标签的最小像素间距（初值，最终按文字实测宽度收缩）</summary>
    public float MinimumTickSpacing { get; set; } = 80;

    /// <summary>每个主刻度区间内的次刻度数量（用于画细网格，与默认数字刻度一致）</summary>
    public int MinorTicksPerInterval { get; set; } = 4;

    /// <summary>位置值是否为时间戳（true 时标签按日期时间显示）</summary>
    public bool UnixTime { get; set; }

    /// <summary>时间戳单位换算系数（值 × 系数 = 秒）：秒 1、毫秒 1e-3、微秒 1e-6</summary>
    public double UnixTimeScale { get; set; } = 1;

    /// <summary>相对时间列的起点偏移（秒）；Unix 时间戳列为 0</summary>
    public double UnixOffsetSeconds { get; set; }

    public ScottPlot.Tick[] Ticks { get; private set; } = [];

    public void Regenerate(ScottPlot.CoordinateRange range, ScottPlot.Edge edge, ScottPlot.PixelLength size,
        SKPaint paint, ScottPlot.LabelStyle style)
    {
        double span = range.Max - range.Min;
        if (double.IsNaN(span) || double.IsInfinity(span) || span <= 0)
        {
            Ticks = [];
            return;
        }

        // 先按轴长度给一个目标刻度数，再按标签实际宽度回调
        int target = MinimumTickSpacing > 0
            ? (int)(size.Length / MinimumTickSpacing) + 1
            : 8;
        target = Math.Clamp(target, 2, MaxTickCount);

        double[] positions = [];
        string[] labels = [];

        // 纵向轴（左/右）标签是上下堆叠，占位取行高；横向轴（上/下）才是左右占位取文字宽度
        bool vertical = edge is ScottPlot.Edge.Left or ScottPlot.Edge.Right;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            (positions, labels) = TimeAxisFormatter.BuildTicks(range.Min, range.Max, target, UnixTime, UnixTimeScale, UnixOffsetSeconds);
            if (positions.Length <= 2) break;

            float total = 0;
            foreach (var label in labels)
            {
                total += vertical
                    ? Math.Max(paint.TextSize, 8f) + 8f
                    : MeasureLabel(paint, label) + 12;
            }

            // 放得下就收工
            if (total <= size.Length * 0.98f) break;

            // 放不下：按超出比例缩减目标刻度数，最少留 2 个
            int next = (int)Math.Floor(target * (size.Length * 0.98f) / Math.Max(total, 1f));
            next = Math.Min(next, target - 1);
            if (next < 2) next = 2;
            target = next;
        }

        if (positions.Length == 0)
        {
            Ticks = [];
            return;
        }

        var ticks = new List<ScottPlot.Tick>(positions.Length * (MinorTicksPerInterval + 1));

        for (int i = 0; i < positions.Length; i++)
        {
            ticks.Add(new ScottPlot.Tick(positions[i], labels[i]));

            // 主刻度之间补次刻度（无标签），让网格密度与默认数字刻度一致
            if (i + 1 < positions.Length && MinorTicksPerInterval > 0)
            {
                double gap = (positions[i + 1] - positions[i]) / (MinorTicksPerInterval + 1);
                for (int k = 1; k <= MinorTicksPerInterval; k++)
                    ticks.Add(new ScottPlot.Tick(positions[i] + gap * k, string.Empty, false));
            }
        }

        Ticks = ticks.ToArray();
    }

    /// <summary>量出标签宽度；paint 没带字体时退化为按字符数估算</summary>
    private static float MeasureLabel(SKPaint paint, string label)
    {
        if (string.IsNullOrEmpty(label)) return 0;

        float measured = 0;
        try { measured = paint.MeasureText(label); } catch { }

        float estimated = label.Length * Math.Max(paint.TextSize, 8f) * 0.6f;
        return Math.Max(measured, estimated);
    }
}
