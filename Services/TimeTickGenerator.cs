using SkiaSharp;

namespace FlightAnalyzer.Services;

/// <summary>
/// 时间刻度生成器：按"当前可视范围 + 轴像素长度"动态生成时间刻度。
/// 与 ScottPlot 的 NumericAutomatic 一样每次渲染都重算，缩放后刻度会自动跟随，
/// 不像 NumericManual 那样位置固定（放大后刻度变稀甚至消失、标签精度也不匹配）。
/// </summary>
public class TimeTickGenerator : ScottPlot.ITickGenerator
{
    /// <summary>刻度数量上限</summary>
    public int MaxTickCount { get; set; } = 12;

    /// <summary>相邻刻度标签的最小像素间距（决定小面板上刻度不会挤在一起）</summary>
    public float MinimumTickSpacing { get; set; } = 70;

    /// <summary>每个主刻度区间内的次刻度数量（用于画细网格，与默认数字刻度一致）</summary>
    public int MinorTicksPerInterval { get; set; } = 4;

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

        // 根据轴的实际像素长度决定要几个刻度，避免窄面板上标签重叠
        int target = MinimumTickSpacing > 0
            ? (int)(size.Length / MinimumTickSpacing) + 1
            : 8;
        target = Math.Clamp(target, 2, MaxTickCount);

        var (positions, labels) = TimeAxisFormatter.BuildTicks(range.Min, range.Max, target);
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
}
