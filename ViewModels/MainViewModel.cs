using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlightAnalyzer.Models;
using FlightAnalyzer.Services;
using Microsoft.Win32;
using ScottPlot;
using System.Windows;
using System.Drawing;
using System.Windows.Media;
using ScottPlot.Plottables;
using System.Windows.Controls;
using System.Diagnostics;

namespace FlightAnalyzer.ViewModels;

public partial class FileNode : ObservableObject
{
    public string FileName { get; set; } = string.Empty;
    public FlightData Data { get; set; } = null!;
    public ObservableCollection<ColumnNode> Columns { get; set; } = new();

    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>[PATCH-ANALYSIS-RENAME] 通知文件名变更（内存重命名后刷新左侧树显示）</summary>
    public void NotifyFileNameChanged() => OnPropertyChanged(nameof(FileName));
}

public partial class ColumnNode : ObservableObject
{
    public string Name { get; set; } = string.Empty;
    public string ParentFileName { get; set; } = string.Empty;
    public FlightData Data { get; set; } = null!;

    /// <summary>是否为计算列</summary>
    public bool IsComputed { get; set; }

    [ObservableProperty]
    private bool _isPlotted;

    [ObservableProperty]
    private bool _isVisible = true;

    public void NotifyPlottedChanged() => OnPropertyChanged(nameof(IsPlotted));

    /// <summary>通知名称变更（供外部修改Name后刷新UI）</summary>
    public void NotifyNameChanged() => OnPropertyChanged(nameof(Name));

    /// <summary>[PATCH-ANALYSIS-RENAME] 通知所属文档名变更</summary>
    public void NotifyParentFileNameChanged() => OnPropertyChanged(nameof(ParentFileName));
}

public partial class CurveItem : ObservableObject
{
    [ObservableProperty]
    public string name= string.Empty;
    [ObservableProperty]
    public string fileName = string.Empty;
    [ObservableProperty]
    public string legendText = string.Empty; //自定义图例 文件名加曲线名

    /// <summary>是否为计算列（计算列不显示强调点）</summary>
    public bool IsComputed { get; set; }

    private ScottPlot.Color color;
    public ScottPlot.Color Color
    {
        get => color;
        set
        {
            color = value;

            // 1. 将 ScottPlot.Color 转换为 WPF 的 Media.Color
            System.Windows.Media.Color mediaColor = System.Windows.Media.Color.FromArgb(
                color.A,
                color.R,
                color.G,
                color.B
            );

            // 2. 赋值给 WPF 的 SolidColorBrush
            Brush = new System.Windows.Media.SolidColorBrush(mediaColor);
        }
    }
    public System.Windows.Media.Brush Brush { get; set; } = System.Windows.Media.Brushes.Red;

    public ColumnNode Column { get; set; } = null!;
}

/// <summary>
/// X轴模式
/// </summary>
public enum XAxisMode
{
    /// <summary>基于点索引（当前默认模式）</summary>
    IndexBased,
    /// <summary>使用指定列作为X轴</summary>
    ColumnBased
}

/// <summary>
/// 单个图表面板
/// </summary>
public partial class ChartPanel : ObservableObject
{
    public string Title { get; set; } = "图表";
    public ObservableCollection<CurveItem> Curves { get; } = new();
    public Plot? Plot { get; set; }
    public MainViewModel? Parent { get; set; }
    public ScottPlot.Plottables.Crosshair? Crosshair { get; set; }//十字架
    public ScottPlot.Plottables.Text? MyHighlightText { get; set; }//十字架点值
    public ScottPlot.Plottables.VerticalLine? VerticalLine { get; set; }//垂直线条

    [ObservableProperty]
    private XAxisMode _xAxisMode = XAxisMode.IndexBased;

    [ObservableProperty]
    private string? _xAxisColumnName;

    /// <summary>可用的X轴列名列表（从当前曲线关联的文件中收集）</summary>
    public ObservableCollection<string> AvailableXAxisColumns { get; } = new();

    public event Action? RefreshRequested;

    /// <summary>当前是否深色主题</summary>
    public bool IsDark { get; set; }

    /// <summary>底部显示文本</summary>
    public string DisplayText => Curves.Count > 0 ? $"{Title} ({Curves.Count}条)" : "拖拽列名到此处";

    private static readonly ScottPlot.Color[] Palette =
    [
        ScottPlot.Color.FromHex("#0078D4"), // 标准强调蓝 – 微软系统蓝，白底上清晰有力
        ScottPlot.Color.FromHex("#E74856"), // 醒目但柔和的暖红 – 比正红更现代
        ScottPlot.Color.FromHex("#881798"), // 浓郁紫 – 偏中性但仍然有色彩张力
        ScottPlot.Color.FromHex("#10893E"), // 深翠绿 – 白底上足够突出，不荧光
        ScottPlot.Color.FromHex("#6B4C30"), // 深咖啡 – 具有温暖的稳定感
        ScottPlot.Color.FromHex("#C239B3"), // 现代粉紫 – 白底上显得华丽而清晰
        ScottPlot.Color.FromHex("#567C73"), // 碧绿 – 中性冷静，用于区别青与绿
        ScottPlot.Color.FromHex("#D13438"), // 暗红 – 强烈的警示感，但仍内敛
        ScottPlot.Color.FromHex("#F2C811"), // 暖金黄 – 明亮但不刺目，白底上很跳
        ScottPlot.Color.FromHex("#0099BC"), // 清澈青 – 保留了通透感但加深了色调
        ScottPlot.Color.FromHex("#001F5C"), // 深邃海军蓝 – 作为暗色锚点
        ScottPlot.Color.FromHex("#FF8C00"), // 活力橙 – 比 #F7630C 更亮，更显眼
        ScottPlot.Color.FromHex("#10893E"), // 深翠绿 – 白底上足够突出，不荧光
    ];
    private double _sampleIntervalSec;

    /// <summary>从当前曲线的文件里找到包含该列的数据（列名在不同文件中可能重名）</summary>
    private FlightData? FindDataForColumn(string columnName)
        => Curves.Select(c => c.Column.Data).FirstOrDefault(d => d.Parameters.ContainsKey(columnName));

    /// <summary>按列名取显示模式；未手动切换的列一律是原始数值</summary>
    public TimeDisplayMode GetTimeDisplayMode(string columnName)
        => FindDataForColumn(columnName)?.GetTimeDisplayMode(columnName) ?? TimeDisplayMode.Raw;

    /// <summary>标签显示精度：字符串时间列按 CSV 原始小数位，数值时间戳按 s/ms/μs 最高精度</summary>
    public int GetDisplayDecimals(string columnName)
    {
        var data = FindDataForColumn(columnName);
        if (data == null) return -1;
        return data.GetTimeDisplayMode(columnName) == TimeDisplayMode.StringTime
            ? data.StringTimeDecimals.GetValueOrDefault(columnName)
            : TimeAxisFormatter.DecimalsForMode(data.GetTimeDisplayMode(columnName));
    }

    /// <summary>当前 X 轴列是否由用户手动切到了时间显示</summary>
    public bool IsXAxisTime => XAxisMode == XAxisMode.ColumnBased
        && !string.IsNullOrEmpty(XAxisColumnName)
        && GetTimeDisplayMode(XAxisColumnName!) != TimeDisplayMode.Raw;

    /// <summary>Y 轴是否按时间显示（每次 Refresh 重新计算）</summary>
    public bool IsYAxisTime { get; private set; }

    /// <summary>Y 轴时间戳换算系数（存储值 × 系数 = 秒）</summary>
    public double YAxisUnixScale { get; private set; } = 1;

    /// <summary>Y 轴时间起点偏移（秒）</summary>
    public double YAxisUnixOffset { get; private set; }

    /// <summary>X 轴时间戳换算系数（存储值 × 系数 = 秒）</summary>
    public double XAxisUnixScale => XAxisMode == XAxisMode.ColumnBased && XAxisColumnName != null
        ? FindDataForColumn(XAxisColumnName)?.GetTimeDisplayScale(XAxisColumnName) ?? 1
        : 1;

    /// <summary>X 轴时间起点偏移（秒）</summary>
    public double XAxisUnixOffset => XAxisMode == XAxisMode.ColumnBased && XAxisColumnName != null
        ? FindDataForColumn(XAxisColumnName)?.GetTimeDisplayOffsetSeconds(XAxisColumnName) ?? 0
        : 0;

    /// <summary>当前 X 轴可视跨度（秒），供悬停标签决定小数位</summary>
    public double CurrentXSpan { get; private set; }

    /// <summary>当前 Y 轴数据跨度（秒），纵轴为时间轴时供悬停标签决定小数位</summary>
    public double CurrentYSpan { get; private set; }

    /// <summary>该曲线是否被用作 X 轴（被用作 X 轴时不参与绘制）</summary>
    private bool IsXAxisCurve(CurveItem curve)
        => XAxisMode == XAxisMode.ColumnBased
           && !string.IsNullOrEmpty(XAxisColumnName)
           && curve.Column.Name == XAxisColumnName;


    public ChartPanel()
    {
    }

    public void AddCurve(ColumnNode column)
    {
        if (Curves.Any(c => c.Column == column))
            return;

        if (!column.Data.Parameters.TryGetValue(column.Name, out var values))
            return;

        var curve = new CurveItem
        {
            Name = column.Name,
            FileName = column.ParentFileName,
            LegendText = $"{column.ParentFileName} - {column.Name}",
            Color = Palette[Curves.Count % Palette.Length],
            Column = column,
            IsComputed = column.IsComputed
        };

        Curves.Add(curve);
        UpdateAvailableXAxisColumns();
        OnPropertyChanged(nameof(DisplayText));
        Refresh();
    }

    public void RemoveCurve(CurveItem curve)
    {
        Curves.Remove(curve);
        UpdateAvailableXAxisColumns();
        OnPropertyChanged(nameof(DisplayText));
        Refresh();
    }

    public void ClearCurves()
    {
        Curves.Clear();
        UpdateAvailableXAxisColumns();
        OnPropertyChanged(nameof(DisplayText));
        Refresh();
    }

    /// <summary>仅请求重新渲染（不重新绘制曲线、不自动缩放）</summary>
    public void RequestRender()
    {
        RefreshRequested?.Invoke();
    }

    /// <summary>
    /// 更新可用的X轴列名列表（从当前曲线关联的文件中收集）
    /// </summary>
    public void UpdateAvailableXAxisColumns()
    {
        AvailableXAxisColumns.Clear();
        var seenColumns = new HashSet<string>();

        foreach (var curve in Curves)
        {
            foreach (var colName in curve.Column.Data.Parameters.Keys)
            {
                if (seenColumns.Add(colName))
                    AvailableXAxisColumns.Add(colName);
            }
        }

        // 如果当前选中的X轴列不在可用列表中，清空选择
        if (!string.IsNullOrEmpty(XAxisColumnName) && !AvailableXAxisColumns.Contains(XAxisColumnName))
        {
            XAxisColumnName = null;
        }
    }

    /// <summary>
    /// 把指定列设为该图表的X轴（中键拖拽列名到图表时调用）。
    /// 该列必须存在于本图表已有曲线的数据中，否则返回 false。
    /// </summary>
    public bool SetXAxisColumn(string columnName)
    {
        if (string.IsNullOrEmpty(columnName) || Curves.Count == 0) return false;
        if (!Curves.Any(c => c.Column.Data.Parameters.ContainsKey(columnName))) return false;

        // 先补进可用列表，否则 UpdateAvailableXAxisColumns 会把选择清空
        if (!AvailableXAxisColumns.Contains(columnName))
            AvailableXAxisColumns.Add(columnName);

        XAxisMode = XAxisMode.ColumnBased;
        XAxisColumnName = columnName;
        return true;
    }

    /// <summary>
    /// 生成基于点索引的X轴数据（默认模式）
    /// </summary>
    private double[] GenerateIndexBasedXData(int count)
    {
        return Enumerable.Range(0, count).Select(i => (double)i * _sampleIntervalSec).ToArray();
    }

    /// <summary>
    /// 检查X轴列是否有有效数据（非全NaN）
    /// </summary>
    private bool HasValidXAxisData(ColumnNode column, string? xAxisColumnName)
    {
        if (string.IsNullOrEmpty(xAxisColumnName))
            return false;

        if (!column.Data.Parameters.TryGetValue(xAxisColumnName, out var xValues))
            return false;

        // 检查是否有至少2个非NaN值
        int validCount = 0;
        for (int i = 0; i < xValues.Length && validCount < 2; i++)
        {
            if (!double.IsNaN(xValues[i]))
                validCount++;
        }

        return validCount >= 2;
    }

    /// <summary>
    /// 取所有曲线在指定X轴列上的有效数据范围（用于生成时间刻度）
    /// </summary>
    private (double Min, double Max)? GetXAxisDataRange()
    {
        if (Curves.Count == 0 || string.IsNullOrEmpty(XAxisColumnName)) return null;

        double minX = double.MaxValue;
        double maxX = double.MinValue;

        foreach (var curve in Curves)
        {
            if (!curve.Column.Data.Parameters.TryGetValue(XAxisColumnName, out var xValues))
                continue;

            foreach (var v in xValues)
            {
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                minX = Math.Min(minX, v);
                maxX = Math.Max(maxX, v);
            }
        }

        return minX > maxX ? null : (minX, maxX);
    }

    /// <summary>
    /// Y 轴格式：第一条添加的曲线是时间列时，纵坐标改用时间刻度；
    /// 否则回退为默认数字刻度。
    /// </summary>
    private void ApplyLeftAxisFormat()
    {
        IsYAxisTime = false;
        YAxisUnixScale = 1;
        YAxisUnixOffset = 0;
        CurrentYSpan = 0;
        if (Plot == null) return;

        var plotted = Curves.Where(c => !IsXAxisCurve(c)).ToList();
        if (plotted.Count == 0)
        {
            Plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
            return;
        }

        // 以"第一条添加的数据"决定纵坐标含义
        var first = plotted[0];
        var timeMode = first.Column.Data.GetTimeDisplayMode(first.Column.Name);
        if (timeMode == TimeDisplayMode.Raw)
        {
            Plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
            return;
        }

        double minY = double.MaxValue;
        double maxY = double.MinValue;
        foreach (var curve in plotted)
        {
            if (!curve.Column.Data.Parameters.TryGetValue(curve.Column.Name, out var values)) continue;
            foreach (double v in values)
            {
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                minY = Math.Min(minY, v);
                maxY = Math.Max(maxY, v);
            }
        }

        if (minY > maxY)
        {
            Plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
            return;
        }

        // 字符串时间列显示原墙钟时刻（只取当天时间部分，不加时区）
        if (timeMode == TimeDisplayMode.StringTime)
        {
            double wallOffset = first.Column.Data.GetTimeDisplayOffsetSeconds(first.Column.Name);
            Plot.Axes.Left.TickGenerator = new TimeTickGenerator
            {
                UnixTimeScale = 1,
                UnixOffsetSeconds = wallOffset
            };
            IsYAxisTime = true;
            YAxisUnixScale = 1;
            YAxisUnixOffset = wallOffset;
            CurrentYSpan = maxY - minY;
            return;
        }

        double unixScale = first.Column.Data.GetTimeDisplayScale(first.Column.Name);
        double unixOffset = first.Column.Data.GetTimeDisplayOffsetSeconds(first.Column.Name);
        Plot.Axes.Left.TickGenerator = new TimeTickGenerator
        {
            UnixTimeScale = unixScale,
            UnixOffsetSeconds = unixOffset
        };
        IsYAxisTime = true;
        YAxisUnixScale = unixScale;
        YAxisUnixOffset = unixOffset;
        CurrentYSpan = maxY - minY;
    }

    /// <summary>
    /// 计算所有显示曲线的数据边界（最大包围盒）
    /// </summary>
    private (double Left, double Right, double Bottom, double Top)? CalculateDataBounds()
    {
        if (Curves.Count == 0) return null;

        double minX = double.MaxValue;
        double maxX = double.MinValue;
        double minY = double.MaxValue;
        double maxY = double.MinValue;
        bool hasData = false;

        foreach (var curve in Curves)
        {
            // 如果当前曲线的列被用作X轴，则跳过不参与边界计算
            if (IsXAxisCurve(curve))
            {
                continue;
            }

            if (!curve.Column.Data.Parameters.TryGetValue(curve.Column.Name, out var values))
                continue;

            // 获取X轴数据
            double[] xValues;
            bool useColumnBased = XAxisMode == XAxisMode.ColumnBased
                && !string.IsNullOrEmpty(XAxisColumnName)
                && HasValidXAxisData(curve.Column, XAxisColumnName);

            if (useColumnBased && curve.Column.Data.Parameters.TryGetValue(XAxisColumnName!, out var rawXValues))
            {
                // 使用指定列，需要考虑NaN过滤
                var filteredX = new List<double>();
                var filteredY = new List<double>();
                int len = Math.Min(rawXValues.Length, values.Length);
                for (int i = 0; i < len; i++)
                {
                    if (!double.IsNaN(rawXValues[i]) && !double.IsNaN(values[i]))
                    {
                        filteredX.Add(rawXValues[i]);
                        filteredY.Add(values[i]);
                    }
                }
                xValues = filteredX.ToArray();
                values = filteredY.ToArray();
            }
            else
            {
                // 使用索引模式
                xValues = Enumerable.Range(0, values.Length).Select(i => (double)i * _sampleIntervalSec).ToArray();
            }

            // 更新边界
            for (int i = 0; i < xValues.Length; i++)
            {
                if (!double.IsNaN(xValues[i]) && !double.IsNaN(values[i]))
                {
                    minX = Math.Min(minX, xValues[i]);
                    maxX = Math.Max(maxX, xValues[i]);
                    minY = Math.Min(minY, values[i]);
                    maxY = Math.Max(maxY, values[i]);
                    hasData = true;
                }
            }
        }

        if (!hasData) return null;

        // 添加一些边距（5%）
        double paddingX = (maxX - minX) * 0.05;
        double paddingY = (maxY - minY) * 0.05;
        if (paddingX < 0.001) paddingX = 0.1; // 最小边距
        if (paddingY < 0.001) paddingY = 0.1;

        return (minX - paddingX, maxX + paddingX, minY - paddingY, maxY + paddingY);
    }

    /// <summary>
    /// 从Y数据数组中过滤NaN值，返回有效点的索引列表
    /// </summary>
    private static List<int> GetValidIndices(double[] data)
    {
        var indices = new List<int>();
        for (int i = 0; i < data.Length; i++)
        {
            if (!double.IsNaN(data[i]))
                indices.Add(i);
        }
        return indices;
    }

    public void Refresh(bool suppressAutoScale = false)
    {
        if (Plot == null) return;

        Plot.Clear();

        // 先应用主题颜色
        if (IsDark)
        {
            Plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
            Plot.DataBackground.Color = ScottPlot.Colors.Transparent;
            Plot.Axes.Color(ScottPlot.Color.FromHex("#d0d0d0"));
            Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#3d3d3d");
        }
        else
        {
            Plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
            Plot.DataBackground.Color = ScottPlot.Colors.Transparent;
            Plot.Axes.Color(ScottPlot.Color.FromHex("#555555"));
            Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#e1e1e1");
        }

        if (Curves.Count == 0)
        {
            Plot.Title("");
            RefreshRequested?.Invoke();
            return;
        }

        // 索引模式下 X 轴就是点序号（0,1,2…），不再依赖"每帧间隔"设置
        _sampleIntervalSec = 1;

        foreach (var curve in Curves)
        {
            // 如果当前曲线的列被用作X轴，则跳过不显示
            if (IsXAxisCurve(curve))
            {
                continue;
            }

            if (!curve.Column.Data.Parameters.TryGetValue(curve.Column.Name, out var values)) continue;

            int count = values.Length;
            double[] xData, yData;

            // 根据XAxisMode生成X轴数据
            bool useColumnBased = XAxisMode == XAxisMode.ColumnBased
                && !string.IsNullOrEmpty(XAxisColumnName)
                && HasValidXAxisData(curve.Column, XAxisColumnName);

            if (useColumnBased)
            {
                // 使用指定列作为X轴
                if (curve.Column.Data.Parameters.TryGetValue(XAxisColumnName, out var xValues))
                {
                    // 过滤NaN/空值：跳过X或Y为NaN的点
                    var filteredX = new List<double>();
                    var filteredY = new List<double>();
                    int len = Math.Min(xValues.Length, values.Length);
                    for (int i = 0; i < len; i++)
                    {
                        if (!double.IsNaN(xValues[i]) && !double.IsNaN(values[i]))
                        {
                            filteredX.Add(xValues[i]);
                            filteredY.Add(values[i]);
                        }
                    }

                    if (filteredX.Count >= 2) // 至少2个有效点才显示
                    {
                        xData = filteredX.ToArray();
                        yData = filteredY.ToArray();

                        // 超过1万点就降采样，提升渲染性能
                        if (xData.Length > 10000)
                        {
                            int step = Math.Max(1, xData.Length / 10000);
                            int newLen = xData.Length / step;
                            var sampledX = new double[newLen];
                            var sampledY = new double[newLen];
                            for (int i = 0; i < newLen; i++)
                            {
                                sampledX[i] = xData[i * step];
                                sampledY[i] = yData[i * step];
                            }
                            xData = sampledX;
                            yData = sampledY;
                        }
                    }
                    else
                    {
                        // 有效点不足，跳过此曲线
                        continue;
                    }
                }
                else
                {
                    // 指定列不存在，回退到索引模式
                    xData = GenerateIndexBasedXData(values.Length);
                    yData = values;
                }
            }
            else
            {
                // 默认索引模式：过滤NaN值
                var filteredIndices = new List<int>();
                for (int i = 0; i < values.Length; i++)
                {
                    if (!double.IsNaN(values[i]))
                        filteredIndices.Add(i);
                }

                if (filteredIndices.Count >= 2)
                {
                    xData = new double[filteredIndices.Count];
                    yData = new double[filteredIndices.Count];
                    for (int j = 0; j < filteredIndices.Count; j++)
                    {
                        int idx = filteredIndices[j];
                        xData[j] = idx * _sampleIntervalSec;
                        yData[j] = values[idx];
                    }
                }
                else
                {
                    continue; // 有效点不足，跳过此曲线
                }
            }

            var scatter = Plot.Add.Scatter(xData, yData);
            scatter.LegendText = $"{curve.FileName} - {curve.Name}";
            scatter.Color = curve.Color;
            scatter.LineWidth = 1.2f;
            // 根据设置决定是否显示数据点标记（计算列不显示强调点）
            bool showPoints = !curve.IsComputed && (Parent?.Settings.ShowDataPoints ?? true);
            if (showPoints)
            {
                scatter.MarkerSize = Parent?.Settings.DataPointSize ?? 3.2f;
                scatter.MarkerShape = ScottPlot.MarkerShape.FilledCircle;
            }
            else
            {
                scatter.MarkerSize = 0;
            }
        }

        Plot.Title("");
        Plot.XLabel("");
        Plot.Font.Automatic();
        Plot.Legend.FontSize = 12;
        Plot.ShowLegend(Alignment.UpperLeft);
        //Plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
        //Plot.DataBackground.Color = ScottPlot.Colors.Transparent;
        Plot.Axes.Bottom.TickLabelStyle.FontSize = 12;
        Plot.Axes.Left.TickLabelStyle.FontSize = 12;
        Plot.Axes.Bottom.Label.FontSize = 12;
        Plot.Axes.Left.Label.FontSize = 12;

        Plot.Axes.Bottom.Label.FontName = "Microsoft YaHei UI";
        // 根据X轴模式设置标签（检查是否有有效数据）
        bool anyCurveUsesColumn = false;
        if (XAxisMode == XAxisMode.ColumnBased && !string.IsNullOrEmpty(XAxisColumnName))
        {
            foreach (var curve in Curves)
            {
                if (HasValidXAxisData(curve.Column, XAxisColumnName))
                {
                    anyCurveUsesColumn = true;
                    break;
                }
            }
        }

        if (anyCurveUsesColumn)
        {
            Plot.Axes.Bottom.Label.Text = XAxisColumnName;

            // 时间列 → 时间刻度；普通数值列 → 默认数字刻度
            var xRange = GetXAxisDataRange();
            CurrentXSpan = xRange.HasValue ? xRange.Value.Max - xRange.Value.Min : 0;

            if (IsXAxisTime && xRange.HasValue)
            {
                // 字符串时间列显示原墙钟时刻；数值时间戳从 00:00:00 起累加
                bool stringTime = XAxisColumnName != null
                    && GetTimeDisplayMode(XAxisColumnName) == TimeDisplayMode.StringTime;
                Plot.Axes.Bottom.TickGenerator = new TimeTickGenerator
                {
                    UnixTimeScale = stringTime ? 1 : XAxisUnixScale,
                    UnixOffsetSeconds = XAxisUnixOffset
                };
            }
            else
            {
                Plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
            }
        }
        else
        {
            Plot.Axes.Bottom.Label.Text = "Index";
            CurrentXSpan = Curves.Count > 0 && _sampleIntervalSec > 0
                ? (Curves.Max(c => c.Column.Data.Parameters.TryGetValue(c.Column.Name, out var v) ? v.Length : 0) - 1) * _sampleIntervalSec
                : 0;
            // 使用自动数字刻度生成器
            Plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
        }

        // Y 轴：第一条曲线是时间列时，纵坐标也按时间显示
        ApplyLeftAxisFormat();
        Plot.Font.Automatic();//图标如果有中文必须刷新一次



        Plot.ShowLegend();

        // 重建十字线（Plot.Clear 会删除旧的）
        Crosshair = Plot.Add.Crosshair(0, 0);
        Crosshair.TextColor = ScottPlot.Colors.White;
        Crosshair.TextBackgroundColor = Palette[0];
        Crosshair.HorizontalLine.Color = Palette[0];
        Crosshair.VerticalLine.Color = Palette[0];
        Crosshair.IsVisible = false;
        Crosshair.MarkerShape = MarkerShape.OpenCircle;
        Crosshair.MarkerSize = 12;


        // 重建十字线对应点文字信息
        MyHighlightText = Plot.Add.Text("", 0, 0);
        MyHighlightText.LabelAlignment = Alignment.LowerLeft;
        MyHighlightText.LabelBold = true;
        MyHighlightText.LabelFontSize = 13;
        MyHighlightText.OffsetX = 7;
        MyHighlightText.OffsetY = -7;

        // 垂直线
        VerticalLine = Plot.Add.VerticalLine(0);
        VerticalLine.IsVisible = false;
        VerticalLine.LineWidth = 1;
        VerticalLine.Color = ScottPlot.Color.FromHex("#ff1238");

        if (!suppressAutoScale)
        {
            // 计算所有曲线的最大包围盒并设置轴范围
            var bounds = CalculateDataBounds();
            if (bounds.HasValue)
            {
                Plot.Axes.SetLimits(bounds.Value.Left, bounds.Value.Right, bounds.Value.Bottom, bounds.Value.Top);
            }
            else
            {
                Plot.Axes.AutoScale();
            }
        }

        Plot.Legend.IsVisible = false;

        RefreshRequested?.Invoke();
    }

    partial void OnXAxisModeChanged(XAxisMode value)
    {
        Refresh();
    }

    partial void OnXAxisColumnNameChanged(string? value)
    {
        Refresh();
    }
}

public partial class MainViewModel : ObservableObject
{
    private readonly IFlightImportService _importService = new CsvFlightImportService();

    /// <summary>持久化设置</summary>
    public SettingsViewModel Settings { get; } = SettingsViewModel.Load();

    public ObservableCollection<FileNode> FileTree { get; } = new();

    /// <summary>图表面板集合</summary>
    public ObservableCollection<ChartPanel> ChartPanels { get; } = new();

    [ObservableProperty]
    private int _panelCount = 2;

    /// <summary>主题：Light / Dark / System</summary>
    [ObservableProperty]
    private string _themeMode = "System";

    [ObservableProperty]
    private string _statusText = "就绪 - 导入CSV，拖拽列名到图表";

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isProgressVisible;

    [ObservableProperty]
    private string _progressText = "";

    [ObservableProperty]
    private bool _isImporting;

    /// <summary>图表联动缩放开关</summary>
    [ObservableProperty]
    private bool _syncZoom;

    /// <summary>当前所有面板中已绘制的列（用于左侧树显示 OK 标记）</summary>
    public HashSet<(string fileName, string colName)> PlottedColumns { get; } = new();

    /// <summary>面板数量变化后触发，供 View 重新联动 X 轴</summary>
    public event Action? PanelsChanged;

    /// <summary>当前选中的文件节点</summary>
    [ObservableProperty]
    private FileNode? _selectedFileNode;

    public MainViewModel()
    {
        // 从持久化设置恢复
        ThemeMode = Settings.ThemeMode;
        SyncZoom = Settings.SyncZoom;
        PanelCount = Settings.PanelCount;

        SetupPanels(PanelCount);
    }

    partial void OnPanelCountChanged(int value)
    {
        Settings.PanelCount = value;
        SetupPanels(value);
    }

    partial void OnSyncZoomChanged(bool value)
    {
        Settings.Save();
        PanelsChanged?.Invoke();
    }

    private void SetupPanels(int count)
    {
        count = Math.Clamp(count, 1, 6);
        PanelCount = count;

        while (ChartPanels.Count > count)
        {
            var removed = ChartPanels[^1];
            removed.ClearCurves();
            ChartPanels.RemoveAt(ChartPanels.Count - 1);
        }

        while (ChartPanels.Count < count)
        {
            var panel = new ChartPanel { Title = $"图表 {ChartPanels.Count + 1}", Parent = this };
            panel.Curves.CollectionChanged += (_, _) => UpdatePlottedColumns();
            ChartPanels.Add(panel);
        }

        // 更新标题
        for (int i = 0; i < ChartPanels.Count; i++)
            ChartPanels[i].Title = $"图表 {i + 1}";

        UpdatePlottedColumns();
        PanelsChanged?.Invoke();
    }

    private void UpdatePlottedColumns()
    {
        PlottedColumns.Clear();
        foreach (var panel in ChartPanels)
            foreach (var curve in panel.Curves)
                PlottedColumns.Add((curve.FileName, curve.Name));

        // 通知所有列节点刷新 OK 标记
        foreach (var file in FileTree)
            foreach (var col in file.Columns)
            {
                col.IsPlotted = PlottedColumns.Contains((col.ParentFileName, col.Name));
                col.NotifyPlottedChanged();
            }
    }

    /// <summary>检查某列是否在任意图表中显示</summary>
    public bool IsColumnPlotted(ColumnNode col) => PlottedColumns.Contains((col.ParentFileName, col.Name));

    [RelayCommand]
    private async Task ImportFileAsync()
    {
        if (IsImporting) return;

        var dialog = new OpenFileDialog
        {
            Filter = "CSV文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            Multiselect = true,
            Title = "选择数据文件"
        };

        if (dialog.ShowDialog() != true) return;

        IsImporting = true;
        IsProgressVisible = true;

        foreach (var filePath in dialog.FileNames)
        {
            var fileName = System.IO.Path.GetFileNameWithoutExtension(filePath);
            StatusText = $"正在导入: {fileName}...";
            ProgressValue = 0;
            ProgressText = "0%";

            try
            {
                var progress = new Progress<double>(p =>
                {
                    ProgressValue = p * 100;
                    ProgressText = $"{p * 100:F0}%";
                });

                var flight = await Task.Run(() => _importService.Import(filePath, progress, Settings.TimeFirstRowDiff));

                var fileNode = new FileNode { FileName = flight.Name, Data = flight };
                foreach (var colName in flight.Parameters.Keys)
                {
                    fileNode.Columns.Add(new ColumnNode
                    {
                        Name = colName,
                        ParentFileName = flight.Name,
                        Data = flight,
                        IsComputed = flight.ComputedColumnRcFormulas.ContainsKey(colName)
                    });
                }

                FileTree.Add(fileNode);
                StatusText = $"已加载 {flight.Name} - {flight.PointCount:N0} 行, {flight.Parameters.Count} 列";
            }
            catch (Exception ex)
            {
                StatusText = $"导入失败: {ex.Message}";
            }
        }

        IsProgressVisible = false;
        IsImporting = false;
    }

    /// <summary>
    /// 导入单个文件（供命令行参数和拖拽调用）
    /// </summary>
    public FlightData? ImportFile(string filePath)
    {
        var fileName = System.IO.Path.GetFileNameWithoutExtension(filePath);
        StatusText = $"正在导入: {fileName}...";

        var flight = _importService.Import(filePath, null, Settings.TimeFirstRowDiff);

        var fileNode = new FileNode { FileName = flight.Name, Data = flight };
        foreach (var colName in flight.Parameters.Keys)
        {
            fileNode.Columns.Add(new ColumnNode
            {
                Name = colName,
                ParentFileName = flight.Name,
                Data = flight,
                IsComputed = flight.ComputedColumnRcFormulas.ContainsKey(colName)
            });
        }

        FileTree.Add(fileNode);
        StatusText = $"已加载 {flight.Name} - {flight.PointCount:N0} 行, {flight.Parameters.Count} 列";
        return flight;
    }

    /// <summary>
    /// 导入单个文件（带进度回调，供异步拖拽调用，只返回数据不操作UI）
    /// </summary>
    public FlightData? ImportFileWithProgress(string filePath, IProgress<double>? progress = null)
    {
        return _importService.Import(filePath, progress, Settings.TimeFirstRowDiff);
    }

    /// <summary>
    /// 将已导入的飞行数据添加到数据树（需在UI线程调用）
    /// </summary>
    public void AddFlightToTree(FlightData flight)
    {
        var fileNode = new FileNode { FileName = flight.Name, Data = flight };
        foreach (var colName in flight.Parameters.Keys)
        {
            fileNode.Columns.Add(new ColumnNode
            {
                Name = colName,
                ParentFileName = flight.Name,
                Data = flight,
                IsComputed = flight.ComputedColumnRcFormulas.ContainsKey(colName)
            });
        }
        FileTree.Add(fileNode);
    }

    [RelayCommand]
    private void ClearAll()
    {
        foreach (var panel in ChartPanels) panel.ClearCurves();
        FileTree.Clear();
        PlottedColumns.Clear();
        StatusText = "已清空";
    }

    /// <summary>
    /// [PATCH-ANALYSIS-RENAME] 内存重命名文档（不写磁盘/不改 CSV，有效期至程序完全关闭）。
    /// 同步刷新：FileNode.FileName（树）/ ColumnNode.ParentFileName（拖拽与查找）/
    /// FlightData.Name / CurveItem.FileName+LegendText（自定义图例浮层）/ 各图表 scatter.LegendText /
    /// PlottedColumns 与 IsPlotted 标记 / 状态栏。空名、非法字符、重名均拒绝。
    /// </summary>
    public bool RenameFile(FileNode file, string newName)
    {
        newName = newName.Trim();
        if (string.IsNullOrEmpty(newName)) { StatusText = "重命名失败：名称不能为空"; return false; }
        if (newName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        { StatusText = "重命名失败：名称含非法字符"; return false; }
        if (FileTree.Any(f => f != file && string.Equals(f.FileName, newName, StringComparison.OrdinalIgnoreCase)))
        { StatusText = $"重命名失败：已存在同名文档 \"{newName}\""; return false; }

        string oldName = file.FileName;
        if (string.Equals(oldName, newName, StringComparison.Ordinal)) return true;

        file.FileName = newName;
        file.Data.Name = newName;
        file.NotifyFileNameChanged();

        foreach (var col in file.Columns)
        {
            col.ParentFileName = newName;
            col.NotifyParentFileNameChanged();
        }

        foreach (var panel in ChartPanels)
        {
            bool touched = false;
            foreach (var curve in panel.Curves)
            {
                if (curve.FileName != oldName) continue;
                touched = true;
                curve.FileName = newName;
                // 图例浮层显示的是 LegendText：保留已有的悬停后缀（": 12.3" / ": [--]" 等），只替换文件名前缀
                string prefix = oldName + " - ";
                string suffix = curve.LegendText.StartsWith(prefix, StringComparison.Ordinal)
                    ? curve.LegendText.Substring(prefix.Length)
                    : curve.Name + (curve.LegendText.Length > 0 && curve.LegendText.Contains(':')
                        ? curve.LegendText.Substring(curve.LegendText.IndexOf(':')) : "");
                curve.LegendText = newName + " - " + suffix;
            }
            if (touched)
            {
                // 重建 ScottPlot scatter 的 LegendText（Refresh 内部用 curve.FileName 生成）
                panel.Refresh();
                panel.RequestRender();
            }
        }

        UpdatePlottedColumns();
        // 状态栏若正显示旧文件名，同步替换为新名，避免残留旧名
        if (StatusText == $"当前:[{oldName}]")
            StatusText = $"当前:[{newName}]";
        else
            StatusText = $"已重命名：{oldName} → {newName}";
        return true;
    }

    /// <summary>
    /// 删除单个文件节点及其在所有图表中的曲线
    /// </summary>
    public void RemoveFile(FileNode file)
    {
        // 移除该文件在所有图表中的曲线
        foreach (var panel in ChartPanels)
        {
            var toRemove = panel.Curves.Where(c => c.FileName == file.FileName).ToList();
            foreach (var curve in toRemove)
                panel.RemoveCurve(curve);
        }

        FileTree.Remove(file);
        UpdatePlottedColumns();
        StatusText = $"已删除: {file.FileName}";
    }

    [RelayCommand]
    private void ClearAllCurves()
    {
        foreach (var panel in ChartPanels) panel.ClearCurves();
        PlottedColumns.Clear();
        StatusText = "已清空所有图表";
    }

    /// <summary>
    /// 添加计算列到指定文件节点
    /// </summary>
    public void AddComputedColumn(FileNode fileNode, string columnName, string formula)
    {
        var flight = fileNode.Data;

        // 构建列名→列索引映射
        var columnIndices = new Dictionary<string, int>();
        for (int i = 0; i < flight.ColumnOrder.Count; i++)
            columnIndices[flight.ColumnOrder[i]] = i;

        // 计算列的索引（追加到末尾）
        int computedColIndex = flight.ColumnOrder.Count;

        // 将 ${列名} 公式转换为 RC 格式
        string rcFormula = FormulaParser.ConvertToRcFormat(formula, columnIndices, computedColIndex);

        // 更新列顺序
        flight.ColumnOrder.Add(columnName);

        // 存储公式
        flight.ComputedColumnFormulas[columnName] = formula;
        flight.ComputedColumnRcFormulas[columnName] = rcFormula;

        // 构建插值上下文（用于RC引用越界时插值）
        var interpCtx = FormulaParser.BuildInterpolationContext(flight.Parameters);

        // 实时求值（带插值支持）
        double[] evaluated = FormulaParser.EvaluateColumn(rcFormula, computedColIndex, flight.Parameters, flight.ColumnOrder, interpCtx);
        flight.Parameters[columnName] = evaluated;
        MarkIfUnixTimeColumn(flight, columnName);

        // 添加到前端树
        var colNode = new ColumnNode
        {
            Name = columnName,
            ParentFileName = fileNode.FileName,
            Data = flight,
            IsComputed = true
        };
        fileNode.Columns.Add(colNode);

        // 追加到CSV文件（新格式：表头=${列名}[RC公式]，数据=计算值）
        AppendComputedColumnToCsv(flight.FilePath, columnName, rcFormula, evaluated);

        StatusText = $"已添加计算列: {columnName}，公式: {formula}";
    }

    /// <summary>
    /// 更新已有计算列的公式（支持重命名）
    /// </summary>
    public void UpdateComputedColumn(FileNode fileNode, ColumnNode colNode, string newColumnName, string newFormula)
    {
        var flight = fileNode.Data;
        string oldName = colNode.Name;

        // 构建列索引映射
        var columnIndices = new Dictionary<string, int>();
        for (int i = 0; i < flight.ColumnOrder.Count; i++)
            columnIndices[flight.ColumnOrder[i]] = i;

        int computedColIndex = flight.ColumnOrder.IndexOf(oldName);
        if (computedColIndex < 0) computedColIndex = flight.ColumnOrder.Count;

        // 转换公式为RC格式
        string rcFormula = FormulaParser.ConvertToRcFormat(newFormula, columnIndices, computedColIndex);

        // 更新列名（如果发生变更）
        if (oldName != newColumnName)
        {
            // 移除旧键
            flight.ComputedColumnFormulas.Remove(oldName);
            flight.ComputedColumnRcFormulas.Remove(oldName);
            flight.Parameters.Remove(oldName);
            flight.ColumnOrder.Remove(oldName);

            // 添加新键
            flight.ColumnOrder.Add(newColumnName);
            flight.ComputedColumnFormulas[newColumnName] = newFormula;
            flight.ComputedColumnRcFormulas[newColumnName] = rcFormula;

            // 更新ColumnNode名称并通知UI
            colNode.Name = newColumnName;
            colNode.NotifyNameChanged();
        }
        else
        {
            // 仅更新公式
            flight.ComputedColumnFormulas[oldName] = newFormula;
            flight.ComputedColumnRcFormulas[oldName] = rcFormula;
        }

        // 重新求值
        int newComputedColIndex = flight.ColumnOrder.IndexOf(newColumnName);
        var interpCtx = FormulaParser.BuildInterpolationContext(flight.Parameters);
        double[] evaluated = FormulaParser.EvaluateColumn(rcFormula, newComputedColIndex,
            flight.Parameters, flight.ColumnOrder, interpCtx);
        flight.Parameters[newColumnName] = evaluated;
        MarkIfUnixTimeColumn(flight, newColumnName);

        // 更新CSV文件中的公式（新格式：表头=${列名}[RC公式]，数据=计算值）
        UpdateComputedColumnInCsv(flight.FilePath, oldName, newColumnName, rcFormula, evaluated);

        // 刷新已绘制的曲线（数据已在Parameters中更新，触发重绘即可）
        foreach (var panel in ChartPanels)
        {
            var curve = panel.Curves.FirstOrDefault(c =>
                c.FileName == fileNode.FileName && c.Name == oldName);
            if (curve != null && oldName != newColumnName)
            {
                curve.Name = newColumnName;
            }
            // 强制刷新图表
            if (panel.Curves.Any(c => c.FileName == fileNode.FileName && c.Name == newColumnName))
                panel.Refresh();
        }

        UpdatePlottedColumns();
        StatusText = $"已更新计算列: {newColumnName}，公式: {newFormula}";
    }

    /// <summary>
    /// 删除计算列（从数据模型 + CSV文件 + UI 中移除）
    /// </summary>
    public void RemoveComputedColumn(FileNode fileNode, ColumnNode colNode)
    {
        var flight = fileNode.Data;
        string colName = colNode.Name;

        // 1. 从 FlightData 中移除
        flight.Parameters.Remove(colName);
        flight.ComputedColumnFormulas.Remove(colName);
        flight.ComputedColumnRcFormulas.Remove(colName);
        flight.ColumnOrder.Remove(colName);

        // 2. 从 FileNode.Columns 中移除
        fileNode.Columns.Remove(colNode);

        // 3. 从 CSV 文件中移除该列
        RemoveColumnFromCsv(flight.FilePath, colName);

        // 4. 从图表面板移除对应曲线并刷新
        foreach (var panel in ChartPanels)
        {
            var curve = panel.Curves.FirstOrDefault(c =>
                c.FileName == fileNode.FileName && c.Name == colName);
            if (curve != null)
            {
                panel.Curves.Remove(curve);
                panel.Refresh();
            }
        }

        UpdatePlottedColumns();
        StatusText = $"已删除计算列: {colName}";
    }

    /// <summary>
    /// 从CSV文件中移除指定列（表头+数据行）
    /// </summary>
    private static void RemoveColumnFromCsv(string filePath, string colName)
    {
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
            return;

        var encoding = Services.CsvFlightImportService.DetectEncodingStatic(filePath);

        string[] lines;
        bool trailingNewLine;
        string newLine;
        using (var sr = new System.IO.StreamReader(filePath, encoding))
        {
            var content = sr.ReadToEnd();
            trailingNewLine = content.EndsWith("\n", StringComparison.Ordinal);
            newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            lines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            // 结尾换行会多出一个空串，去掉以免写回时多一空行
            if (trailingNewLine && lines.Length > 0 && lines[^1].Length == 0)
                lines = lines[..^1];
        }

        if (lines.Length == 0) return;

        char delimiter = DetectDelimiterStatic(lines[0]);

        // 查找列在表头中的位置（支持编码格式 ${name}[formula] 和纯列名）
        var headers = lines[0].Split(delimiter);
        int colIdx = -1;
        for (int i = 0; i < headers.Length; i++)
        {
            var (parsedName, _, _) = FlightData.ParseComputedHeader(headers[i].Trim());
            if (parsedName == colName)
            {
                colIdx = i;
                break;
            }
        }

        if (colIdx < 0) return;

        string delim = delimiter.ToString();

        // 移除表头列
        var newHeaders = headers.Where((_, i) => i != colIdx).ToArray();
        lines[0] = string.Join(delim, newHeaders);

        // 移除每行数据
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var fields = lines[i].Split(delimiter);
            var newFields = fields.Where((_, j) => j != colIdx).ToArray();
            lines[i] = string.Join(delim, newFields);
        }

        WriteCsvLines(filePath, encoding, lines, trailingNewLine, newLine);
    }

    /// <summary>
    /// 更新CSV文件中计算列的公式（新格式：表头=${列名}[RC公式]，数据=计算值）
    /// </summary>
    private static void UpdateComputedColumnInCsv(string filePath, string oldName, string newName, string rcFormula, double[] values)
    {
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
            return;

        var encoding = Services.CsvFlightImportService.DetectEncodingStatic(filePath);

        string[] lines;
        bool trailingNewLine;
        string newLine;
        using (var sr = new System.IO.StreamReader(filePath, encoding))
        {
            var content = sr.ReadToEnd();
            trailingNewLine = content.EndsWith("\n", StringComparison.Ordinal);
            newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            lines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            // 结尾换行会多出一个空串，去掉以免写回时多一空行
            if (trailingNewLine && lines.Length > 0 && lines[^1].Length == 0)
                lines = lines[..^1];
        }

        if (lines.Length == 0) return;

        char delimiter = DetectDelimiterStatic(lines[0]);

        // 查找旧列名在表头中的位置（旧列名指去除了编码前缀的纯列名，或老格式纯列名；也匹配新编码格式）
        var headers = lines[0].Split(delimiter);
        int colIdx = -1;
        for (int i = 0; i < headers.Length; i++)
        {
            var (parsedName, _, _) = FlightData.ParseComputedHeader(headers[i].Trim());
            if (parsedName == oldName)
            {
                colIdx = i;
                break;
            }
        }

        if (colIdx < 0) return;

        // 更新表头为新编码格式
        headers[colIdx] = FlightData.EncodeComputedHeader(newName, rcFormula);
        lines[0] = string.Join(delimiter.ToString(), headers);

        // 更新数据行为计算值（按非空数据行计数，与导入时的行序一致）
        int dataIndex = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;

            var fields = lines[i].Split(delimiter);
            if (colIdx < fields.Length)
            {
                fields[colIdx] = dataIndex < values.Length
                    ? values[dataIndex].ToString(CultureInfo.InvariantCulture)
                    : "NaN";
            }
            lines[i] = string.Join(delimiter.ToString(), fields);
            dataIndex++;
        }

        WriteCsvLines(filePath, encoding, lines, trailingNewLine, newLine);
    }

    /// <summary>
    /// 将计算列追加到CSV文件（新格式：表头=${列名}[RC公式]，数据=计算值）
    /// </summary>
    private static void AppendComputedColumnToCsv(string filePath, string columnName, string rcFormula, double[] values)
    {
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
            return;

        var encoding = Services.CsvFlightImportService.DetectEncodingStatic(filePath);

        string[] lines;
        bool trailingNewLine;
        string newLine;
        using (var sr = new System.IO.StreamReader(filePath, encoding))
        {
            var content = sr.ReadToEnd();
            trailingNewLine = content.EndsWith("\n", StringComparison.Ordinal);
            newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            lines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            // 结尾换行会多出一个空串，去掉以免写回时多一空行
            if (trailingNewLine && lines.Length > 0 && lines[^1].Length == 0)
                lines = lines[..^1];
        }

        if (lines.Length == 0) return;

        char delimiter = DetectDelimiterStatic(lines[0]);
        string delim = delimiter.ToString();

        int columnCount = lines[0].Split(delimiter).Length;

        // 表头追加: ${列名}[RC公式]
        string encodedHeader = FlightData.EncodeComputedHeader(columnName, rcFormula);
        lines[0] = lines[0] + delim + encodedHeader;

        // 数据行追加计算值：按"非空数据行"计数（导入时空行被跳过），
        // 短行先补齐到表头列数再追加，否则值会落到错误的列上
        int dataIndex = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;

            var fields = new List<string>(lines[i].Split(delimiter));
            while (fields.Count < columnCount) fields.Add(string.Empty);

            fields.Add(dataIndex < values.Length
                ? values[dataIndex].ToString(CultureInfo.InvariantCulture)
                : "NaN");

            lines[i] = string.Join(delim, fields);
            dataIndex++;
        }

        WriteCsvLines(filePath, encoding, lines, trailingNewLine, newLine);
    }

    /// <summary>按原文件的换行风格与结尾换行写回CSV</summary>
    private static void WriteCsvLines(string filePath, System.Text.Encoding encoding, string[] lines,
        bool trailingNewLine = true, string newLine = "\n")
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append(newLine);
            sb.Append(lines[i]);
        }
        if (trailingNewLine) sb.Append(newLine);

        System.IO.File.WriteAllText(filePath, sb.ToString(), encoding);
    }

    /// <summary>
    /// 计算列若整体落在 Unix 秒区间（1e9~1e11）且单调不减，标记为绝对时间列，
    /// 坐标轴与图例会按 yyyy-MM-dd HH:mm:ss 显示。
    /// </summary>
    private static void MarkIfUnixTimeColumn(FlightData flight, string columnName)
    {
        if (!flight.Parameters.TryGetValue(columnName, out var values) || values.Length < 3) return;

        var sample = values.Take(Math.Min(100, values.Length)).ToArray();
        if (sample.Any(double.IsNaN)) return;

        double? scale = CsvFlightImportService.DetectUnixTimeScale(sample[0]);
        if (!scale.HasValue) return;

        for (int i = 1; i < sample.Length; i++)
        {
            if (sample[i] < sample[i - 1]) return;
        }

        flight.AbsoluteTimeColumns.Add(columnName);
        flight.AbsoluteTimeScales[columnName] = scale.Value;
        flight.TimeColumns.Add(columnName);
    }

    private static char DetectDelimiterStatic(string headerLine)
    {
        var candidates = new[] { ',', ';', '\t', '|' };
        return candidates.OrderByDescending(c => headerLine.Count(ch => ch == c)).First();
    }
}
