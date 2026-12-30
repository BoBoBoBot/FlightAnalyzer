using System.Drawing;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FlightAnalyzer.Models;
using FlightAnalyzer.Services;
using FlightAnalyzer.ViewModels;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace FlightAnalyzer;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private System.Windows.Point _dragStartPoint;
    private bool _isDragging;
    private static bool _fontInitialized = false;

    public MainWindow()
    {
        InitializeComponent();
        _vm = DataContext as MainViewModel;

        DataTreeView.PreviewMouseLeftButtonDown += TreeView_PreviewMouseDown;
        DataTreeView.PreviewMouseMove += TreeView_PreviewMouseMove;
        DataTreeView.PreviewMouseLeftButtonUp += TreeView_PreviewMouseUp;

        // 启动时应用保存的主题
        if (_vm != null)
            ApplyAppTheme(_vm.ThemeMode);

        // 面板数量变化后重新联动 X 轴（延迟到所有新面板加载完成）
        if (_vm != null)
            _vm.PanelsChanged += () => Dispatcher.BeginInvoke(() => LinkAllAxes(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 从命令行参数或拖拽加载 CSV 文件
    /// </summary>
    public async void LoadFilesFromArgs(string[] filePaths)
    {
        if (_vm == null) return;

        _vm.IsProgressVisible = true;

        foreach (var filePath in filePaths)
        {
            if (!System.IO.File.Exists(filePath))
            {
                _vm.StatusText = $"文件不存在: {filePath}";
                continue;
            }

            try
            {
                var fileName = System.IO.Path.GetFileNameWithoutExtension(filePath);
                _vm.StatusText = $"正在导入: {fileName}...";
                _vm.ProgressValue = 0;
                _vm.ProgressText = "0%";

                var progress = new Progress<double>(p =>
                {
                    _vm.ProgressValue = p * 100;
                    _vm.ProgressText = $"{p * 100:F0}%";
                });

                var flight = await Task.Run(() => _vm.ImportFileWithProgress(filePath, progress));
                if (flight != null)
                {
                    _vm.AddFlightToTree(flight);
                    _vm.StatusText = $"已加载 {flight.Name} - {flight.PointCount:N0} 行, {flight.Parameters.Count} 列";
                }
            }
            catch (Exception ex)
            {
                _vm.StatusText = $"导入失败: {ex.Message}";
            }
        }

        _vm.IsProgressVisible = false;
    }

    #region 设置面板

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;

        var win = new SettingsWindow(_vm, this)
        {
            Owner = this
        };
        win.ShowDialog();
    }

    #endregion

    #region 图表初始化

    /// <summary>
    /// 用 ScottPlot Axes.Link 同步所有图表的 X 轴（只在需要时调用一次）
    /// </summary>
    public void LinkAllAxes()
    {
        if (_vm == null) return;

        var plots = _vm.ChartPanels.Where(p => p.Plot != null).Select(p => p.Plot!).ToList();
        if (plots.Count < 2) return;

        // 先全部断开
        foreach (var p in plots)
            p.Axes.UnlinkAll();

        // 两两 Link
        if (_vm.SyncZoom)
        {
            for (int i = 0; i < plots.Count; i++)
                for (int j = 0; j < plots.Count; j++)
                    if (i != j)
                        plots[i].Axes.Link(plots[j], x: true, y: false);
        }

        // 刷新显示
        foreach (var wp in FindVisualChildren<ScottPlot.WPF.WpfPlot>(this))
            wp.Refresh();
    }

    private void Chart_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ScottPlot.WPF.WpfPlot wpfPlot) return;

        var panel = wpfPlot.DataContext as ChartPanel;
        if (panel == null) return;

        panel.Plot = wpfPlot.Plot;


        //初始化缩放比
        var dpiScale = VisualTreeHelper.GetDpi(this); // 或传入任何视觉元素
        panel.Plot.ScaleFactor = (float)dpiScale.DpiScaleX; // 假设X和Y轴缩放一致


        //调整Y轴显示区域宽度
        PixelPadding padding = new(left: 60, right: 10, bottom: 50, top: 10);
        foreach (var plot in wpfPlot.Multiplot.GetPlots())
            plot.Layout.Fixed(padding);



        // 设置中文字体（全局一次）
        if (!_fontInitialized)
        {
            _fontInitialized = true;
            try
            {
                var typeface = ScottPlot.Fonts.GetTypeface("Microsoft YaHei", false, false);
                if (typeface != null)
                    ScottPlot.Fonts.Default = "Microsoft YaHei";
            }
            catch { }
        }

        panel.Plot.Title("");
        panel.Plot.XLabel("");
        panel.Plot.Font.Automatic();
 

        // 透明背景
        //panel.Plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
        //panel.Plot.DataBackground.Color = ScottPlot.Colors.Transparent;

        // 刻度字体放大
        panel.Plot.Axes.Bottom.TickLabelStyle.FontSize = 12;
        panel.Plot.Axes.Left.TickLabelStyle.FontSize = 12;
        panel.Plot.Axes.Bottom.Label.FontSize = 12;
        panel.Plot.Axes.Left.Label.FontSize = 12;

        // 先订阅 RefreshRequested，再 Refresh，确保颜色能触发重绘
        panel.RefreshRequested += () => wpfPlot.Refresh();

        // 应用主题颜色并渲染
        if (_vm != null)
        {
            bool isDark = _vm.ThemeMode == "Dark" || (_vm.ThemeMode == "System" && IsSystemDark());
            panel.IsDark = isDark;
            panel.Refresh();
        }

        // 鼠标十字线跟踪（遍历所有曲线找最近的数据点）
        wpfPlot.MouseMove += (_, e) =>
        {
            if (panel.VerticalLine == null || panel.Curves.Count == 0) return;

            var pos = e.GetPosition(wpfPlot);
            float scale = wpfPlot.DisplayScale;
            var pixel = new ScottPlot.Pixel((float)pos.X * scale, (float)pos.Y * scale);
            var coord = panel.Plot.GetCoordinates(pixel, panel.Plot.Axes.Bottom, panel.Plot.Axes.Left);
            double mouseX = coord.X;

            // 获取实际绘制的曲线列表（跳过被用作X轴的曲线）
            var plottedCurves = panel.Curves.Where(c =>
                !(panel.XAxisMode == XAxisMode.ColumnBased
                  && !string.IsNullOrEmpty(panel.XAxisColumnName)
                  && c.Column.Name == panel.XAxisColumnName)).ToList();

            // 如果启用了捕捉横坐标，找到最近的有原始数据的X位置
            if (_vm != null && _vm.Settings.SnapToDataRow && plottedCurves.Count > 0)
            {
                double? snapX = FindNearestDataRowX(panel, plottedCurves, mouseX);
                if (snapX.HasValue)
                {
                    mouseX = snapX.Value;
                    coord = new ScottPlot.Coordinates(mouseX, coord.Y);
                }
            }

            //更新垂直线位置
            panel.VerticalLine.X = mouseX;
            panel.VerticalLine.IsVisible = true;

            int i = 0;

            //遍历所有 scatter，更新图例文字
            foreach (var scatter in panel.Plot.GetPlottables<ScottPlot.Plottables.Scatter>())
            {
                if (i >= plottedCurves.Count) break;

                var curve = plottedCurves[i];
                var point = scatter.Data.GetNearestX(coord, panel.Plot.LastRender);
                if (point.IsReal)
                {
                    // 原始数据：使用G格式保留原始精度，去除末尾多余的零，不加括号
                    string yStr = FormatYText(panel, curve, point.Y, false);
                    scatter.LegendText = $"{curve.FileName} - {curve.Name}: {yStr}";
                    curve.LegendText = $"{curve.FileName} - {curve.Name}: {yStr}";
                }
                else
                {
                    // 点不存在，尝试插值
                    double? interpolatedY = InterpolateAtX(scatter, mouseX);
                    if (interpolatedY.HasValue)
                    {
                        // 插值数据：固定显示3位小数（时间轴则按时间格式），加括号
                        string yStr = FormatYText(panel, curve, interpolatedY.Value, true);
                        scatter.LegendText = $"{curve.FileName} - {curve.Name}: [{yStr}]";
                        curve.LegendText = $"{curve.FileName} - {curve.Name}: [{yStr}]";
                    }
                    else
                    {
                        scatter.LegendText = $"{curve.FileName} - {curve.Name}: --";
                        curve.LegendText = $"{curve.FileName} - {curve.Name}: --";
                    }
                }

                // 根据X轴模式格式化标签（只设置一次）
                if (i == 0)
                    panel.VerticalLine.LabelText = FormatXAxisHoverText(panel, coord.X);
                i++;
            }

            // 同步更新被用作X轴的曲线的标签
            if (panel.IsXAxisTime && panel.XAxisColumnName != null)
            {
                var xAxisCurve = panel.Curves.FirstOrDefault(c => c.Column.Name == panel.XAxisColumnName);
                if (xAxisCurve != null)
                {
                    string xStr = FormatXAxisHoverText(panel, mouseX);
                    xAxisCurve.LegendText = $"{xAxisCurve.FileName} - {xAxisCurve.Name}: {xStr}";
                }
            }

            // SyncZoom 开启时，同步所有图表的垂直线 + 图例Y值
            if (_vm != null && _vm.SyncZoom)
            {
                foreach (var otherPanel in _vm.ChartPanels)
                {
                    if (otherPanel == panel || otherPanel.VerticalLine == null) continue;
                    otherPanel.VerticalLine.X = mouseX;
                    otherPanel.VerticalLine.IsVisible = true;
                    otherPanel.VerticalLine.LabelText = panel.VerticalLine.LabelText;

                    // 获取实际绘制的曲线列表（跳过被用作X轴的曲线）
                    var otherPlottedCurves = otherPanel.Curves.Where(c =>
                        !(otherPanel.XAxisMode == XAxisMode.ColumnBased
                          && !string.IsNullOrEmpty(otherPanel.XAxisColumnName)
                          && c.Column.Name == otherPanel.XAxisColumnName)).ToList();

                    // 同步更新其他图表的图例Y值
                    int j = 0;
                    foreach (var scatter in otherPanel.Plot.GetPlottables<ScottPlot.Plottables.Scatter>())
                    {
                        if (j >= otherPlottedCurves.Count) break;

                        var curve = otherPlottedCurves[j];
                        var point = scatter.Data.GetNearestX(coord, otherPanel.Plot.LastRender);
                        if (point.IsReal)
                        {
                            string yStr = FormatYText(otherPanel, curve, point.Y, false);
                            scatter.LegendText = $"{curve.FileName} - {curve.Name}: {yStr}";
                            curve.LegendText = scatter.LegendText;
                        }
                        else
                        {
                            double? interpolatedY = InterpolateAtX(scatter, mouseX);
                            if (interpolatedY.HasValue)
                            {
                                string yStr = FormatYText(otherPanel, curve, interpolatedY.Value, true);
                                scatter.LegendText = $"{curve.FileName} - {curve.Name}: [{yStr}]";
                                curve.LegendText = scatter.LegendText;
                            }
                            else
                            {
                                scatter.LegendText = $"{curve.FileName} - {curve.Name}: --";
                                curve.LegendText = scatter.LegendText;
                            }
                        }
                        j++;
                    }

                    otherPanel.RequestRender();
                }
            }

            wpfPlot.Refresh();
            //if (panel.Crosshair == null || panel.MyHighlightText == null) return;
            //if (panel.Curves.Count == 0) return;

            //var pos = e.GetPosition(wpfPlot);
            //float scale = wpfPlot.DisplayScale;
            //var pixel = new ScottPlot.Pixel((float)pos.X * scale, (float)pos.Y * scale);
            //var coord = panel.Plot.GetCoordinates(pixel, panel.Plot.Axes.Bottom, panel.Plot.Axes.Left);

            //// 遍历所有曲线，找全局最近的数据点
            //DataPoint nearest = default(DataPoint);
            //double minPixelDist = double.MaxValue;
            //ScottPlot.Color nearestColor = ScottPlot.Color.FromHex("#0078D4");

            //foreach (var plottable in panel.Plot.GetPlottables<ScottPlot.Plottables.Scatter>())
            //{
            //    var scatter = plottable;
            //    // 从 Scatter 的数据源找最近点
            //    var data = scatter.Data;
            //    DataPoint candidate = data.GetNearest(coord, panel.Plot.LastRender);
            //    if (!candidate.IsReal) continue;

            //    Pixel candidatePixel = panel.Plot.GetPixel(candidate.Coordinates);
            //    double dist = Math.Sqrt(
            //        Math.Pow(candidatePixel.X - pixel.X, 2) +
            //        Math.Pow(candidatePixel.Y - pixel.Y, 2));

            //    if (dist < minPixelDist)
            //    {
            //        minPixelDist = dist;
            //        nearest = candidate;
            //        nearestColor = scatter.Color;
            //    }
            //}

            //if (nearest.IsReal && minPixelDist < 50)
            //{
            //    // 定位到最近的数据点
            //    var snapped = new Coordinates(nearest.X, nearest.Y);
            //    panel.Crosshair.Position = snapped;
            //    panel.Crosshair.FontSize = 13;
            //    panel.Crosshair.FontBold = true;
            //    panel.Crosshair.VerticalLine.Text = $"{nearest.X:N2}";
            //    panel.Crosshair.HorizontalLine.Text = $"{nearest.Y:N2}";
            //    panel.Crosshair.HorizontalLine.Color = nearestColor;
            //    panel.Crosshair.VerticalLine.Color = nearestColor;
            //    panel.Crosshair.TextBackgroundColor = nearestColor;
            //    panel.Crosshair.IsVisible = true;

            //    panel.MyHighlightText.IsVisible = true;
            //    panel.MyHighlightText.Location = snapped;
            //    panel.MyHighlightText.LabelFontSize = 20;
            //    panel.MyHighlightText.LabelText = $"{nearest.Y:0.##}";
            //    panel.MyHighlightText.LabelFontColor = nearestColor;
            //}
            //else
            //{
            //    // 50px 内没有数据点，隐藏
            //    panel.Crosshair.IsVisible = false;
            //    panel.MyHighlightText.IsVisible = false;
            //}

            //wpfPlot.Refresh();
        };

        wpfPlot.MouseLeave += (_, _) =>
        {
            if (panel.Crosshair == null) return;
            if (panel.MyHighlightText == null) return;
            if (panel.VerticalLine == null) return;
            panel.Crosshair.IsVisible = false;
            panel.MyHighlightText.IsVisible = false;
            panel.VerticalLine.IsVisible= false;

            // SyncZoom 开启时，隐藏所有图表的垂直线
            if (_vm != null && _vm.SyncZoom)
            {
                foreach (var otherPanel in _vm.ChartPanels)
                {
                    if (otherPanel == panel || otherPanel.VerticalLine == null) continue;
                    otherPanel.VerticalLine.IsVisible = false;
                    otherPanel.RequestRender();
                }
            }

            wpfPlot.Refresh();
        };

        // ★ 修复：禁用 ScottPlot 默认的 Alt+左键 框选缩放辅助触发
        // 切屏(Alt+Tab)后 Alt 键状态可能残留，导致左键/右键点击误触发中键(框选缩放)行为
        foreach (var response in wpfPlot.UserInputProcessor.UserActionResponses)
        {
            if (response is ScottPlot.Interactivity.UserActionResponses.MouseDragZoomRectangle zoomRect)
            {
                // 将辅助触发键改为不可能按到的组合（Middle+Unknown），彻底禁用 Alt+Left 触发
                zoomRect.SecondaryMouseButton = ScottPlot.Interactivity.StandardMouseButtons.Middle;
                zoomRect.SecondaryKey = ScottPlot.Interactivity.StandardKeys.Unknown;
            }
        }

        // ★ 修复：窗口获焦时重置 ScottPlot 键盘状态，防止 Alt 等修饰键状态残留
        wpfPlot.GotKeyboardFocus += (_, _) =>
        {
            wpfPlot.UserInputProcessor.KeyState.Reset();
        };

        // 手动处理右键：区分「右键拖拽=框选缩放」和「右键点击=弹出菜单」
        // ScottPlot 内部会自行处理右键拖拽框选缩放，我们只需在右键释放且未拖拽时弹出自定义菜单
        bool rightDragDetected = false;
        System.Windows.Point rightMouseDownPos = default;

        wpfPlot.PreviewMouseRightButtonDown += (_, e) =>
        {
            rightDragDetected = false;
            rightMouseDownPos = e.GetPosition(wpfPlot);
        };

        wpfPlot.PreviewMouseRightButtonUp += (sender, e) =>
        {
            if (rightDragDetected) return; // 拖拽过，ScottPlot 已处理框选缩放

            // 未拖拽：弹出自定义右键菜单
            var cm = BuildChartContextMenu(panel);
            wpfPlot.ContextMenu = cm;
            cm.IsOpen = true;
        };

        wpfPlot.PreviewMouseMove += (_, e) =>
        {
            if (e.RightButton == MouseButtonState.Pressed)
            {
                var pos = e.GetPosition(wpfPlot);
                double dx = Math.Abs(pos.X - rightMouseDownPos.X);
                double dy = Math.Abs(pos.Y - rightMouseDownPos.Y);
                if (dx > SystemParameters.MinimumHorizontalDragDistance ||
                    dy > SystemParameters.MinimumVerticalDragDistance)
                {
                    rightDragDetected = true;
                }
            }
        };

        // 所有面板加载完后链接一次
        Dispatcher.BeginInvoke(() => LinkAllAxes(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    #endregion

    #region 拖拽

    private void TreeView_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _isDragging = false;
    }

    private void TreeView_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(null);
        var diff = pos - _dragStartPoint;

        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        if (_isDragging) return;

        var tvi = FindParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (tvi == null) return;
        if (tvi.DataContext is not ColumnNode col) return;

        _isDragging = true;

        var data = new DataObject();
        data.SetData("ColumnFile", col.ParentFileName);
        data.SetData("ColumnName", col.Name);

        DragDrop.DoDragDrop(tvi, data, DragDropEffects.Copy);
        _isDragging = false;
    }

    private void TreeView_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isDragging = false;
    }

    private void DataTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_vm == null) return;
        if (e.NewValue is not FileNode fileNode) return;

        _vm.SelectedFileNode = fileNode;

        _vm.StatusText = $"当前:[{fileNode.FileName}]";
    }

    #endregion

    #region 数据列表接收文件拖拽

    private void DataArea_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (sender is Border b)
            {
                b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.DodgerBlue);
                b.BorderThickness = new Thickness(2);
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void DataArea_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void DataArea_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border b)
        {
            try { b.BorderBrush = (System.Windows.Media.Brush)FindResource("ControlElevationBorderBrush"); }
            catch { b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.Gray); }
            b.BorderThickness = new Thickness(1);
        }
    }

    private void DataArea_Drop(object sender, DragEventArgs e)
    {
        if (sender is Border b)
        {
            try { b.BorderBrush = (System.Windows.Media.Brush)FindResource("ControlElevationBorderBrush"); }
            catch { b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.Gray); }
            b.BorderThickness = new Thickness(1);
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files == null) return;

        var csvFiles = files.Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (csvFiles.Length == 0)
        {
            if (_vm != null) _vm.StatusText = "只支持 CSV 文件";
            return;
        }

        LoadFilesFromArgs(csvFiles);
    }

    #endregion

    #region 图表接收拖拽

    private void ChartArea_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("ColumnName"))
        {
            e.Effects = DragDropEffects.Copy;
            if (sender is Border b)
            {
                b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.DodgerBlue);
                b.BorderThickness = new Thickness(2);
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void ChartArea_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("ColumnName")
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ChartArea_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border b)
        {
            try { b.BorderBrush = (System.Windows.Media.Brush)FindResource("ControlElevationBorderBrush"); }
            catch { b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.Gray); }
            b.BorderThickness = new Thickness(1);
        }
    }

    private void ChartArea_Drop(object sender, DragEventArgs e)
    {
        if (sender is Border b)
        {
            try { b.BorderBrush = (System.Windows.Media.Brush)FindResource("ControlElevationBorderBrush"); }
            catch { b.BorderBrush = new SolidColorBrush(System.Windows.Media.Colors.Gray); }
            b.BorderThickness = new Thickness(1);
        }

        if (_vm == null) return;

        var fileName = e.Data.GetData("ColumnFile") as string;
        var colName = e.Data.GetData("ColumnName") as string;
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(colName)) return;

        var fileNode = _vm.FileTree.FirstOrDefault(f => f.FileName == fileName);
        if (fileNode == null) return;
        var column = fileNode.Columns.FirstOrDefault(c => c.Name == colName);
        if (column == null) return;

        var panel = (sender as FrameworkElement)?.DataContext as ChartPanel;
        if (panel == null) return;

        panel.AddCurve(column);
        _vm.StatusText = $"已添加: {colName} → {panel.Title}";
    }

    #endregion

    #region 曲线删除

    // 图例右键按下时命中到的目标，等抬起再弹菜单
    private CurveItem? _pendingLegendCurve;
    private ChartPanel? _pendingLegendPanel;

    /// <summary>
    /// 图例区域右键按下：只记录命中的曲线/面板并吃掉事件。
    /// 图例浮层是 WpfPlot 的兄弟元素（浮在上面），事件不会冒到 WpfPlot，
    /// 这里 Handled 是为了不让 WpfPlot 把这次右键当成框选缩放的起点。
    /// </summary>
    private void LegendArea_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not ChartPanel panel) return;

        _pendingLegendPanel = panel;
        _pendingLegendCurve = FindCurveItemAt(e.OriginalSource as DependencyObject);

        e.Handled = true;
    }

    /// <summary>
    /// 图例区域右键抬起：命中标签 → 曲线菜单（含"作为横坐标"），空白处 → 图表菜单。
    /// 放在抬起而不是按下，避免菜单刚打开就被同一次鼠标抬起当成点击直接执行。
    /// </summary>
    private void LegendArea_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;

        var panel = _pendingLegendPanel ?? fe.DataContext as ChartPanel;
        var curve = _pendingLegendCurve ?? FindCurveItemAt(e.OriginalSource as DependencyObject);

        _pendingLegendPanel = null;
        _pendingLegendCurve = null;

        if (panel == null) return;

        var cm = curve != null
            ? BuildCurveContextMenu(panel, curve)
            : BuildChartContextMenu(panel);

        cm.PlacementTarget = fe;
        cm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        cm.IsOpen = true;

        e.Handled = true;
    }

    /// <summary>从命中的元素向上找，看是否落在某条曲线的图例标签上</summary>
    private static CurveItem? FindCurveItemAt(DependencyObject? hit)
    {
        while (hit != null)
        {
            if (hit is FrameworkElement elem && elem.DataContext is CurveItem curve)
                return curve;

            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    /// <summary>
    /// 曲线标签右键菜单：作为横坐标 / 按索引排列 / 时间显示模式 / 移除曲线
    /// </summary>
    private ContextMenu BuildCurveContextMenu(ChartPanel panel, CurveItem curve)
    {
        var cm = new ContextMenu();

        var miAsX = new MenuItem { Header = $"作为横坐标（{curve.Name}）", FontSize = 13 };
        miAsX.Click += (_, _) =>
        {
            if (panel.SetXAxisColumn(curve.Column.Name))
            {
                if (_vm != null)
                    _vm.StatusText = $"{panel.Title}: 横坐标已设为 [{curve.Column.Name}]";
            }
            else if (_vm != null)
            {
                _vm.StatusText = $"{panel.Title}: 无法把 [{curve.Column.Name}] 设为横坐标";
            }
        };
        cm.Items.Add(miAsX);

        var miIndex = new MenuItem { Header = "按索引排列（取消）", FontSize = 13 };
        miIndex.Click += (_, _) => XAxisMode_IndexBased_Click_ForPanel(panel);
        cm.Items.Add(miIndex);

        cm.Items.Add(new Separator());

        // 时间显示模式：s/ms/μs 表示该列原始数据的单位类型，
        // 切换后图例标签与十字线标签按该单位的最高精度显示时间
        var currentMode = curve.Column.Data.GetTimeDisplayMode(curve.Column.Name);
        var miTime = new MenuItem { Header = "时间显示", FontSize = 13 };
        foreach (var (mode, header) in new[]
        {
            (TimeDisplayMode.Raw, "原始数值"),
            (TimeDisplayMode.StringTime, "字符串时间格式（原样）"),
            (TimeDisplayMode.Seconds, "秒（s，秒精度）"),
            (TimeDisplayMode.Milliseconds, "毫秒（ms，毫秒精度）"),
            (TimeDisplayMode.Microseconds, "微秒（μs，微秒精度）")
        })
        {
            var item = new MenuItem
            {
                Header = header,
                FontSize = 13,
                IsCheckable = true,
                IsChecked = currentMode == mode
            };
            item.Click += (_, _) =>
            {
                curve.Column.Data.TimeDisplayModes[curve.Column.Name] = mode;
                // 该曲线若是第一条，Refresh 会重建 Y 轴刻度生成器并重算坐标范围；
                // 若被用作 X 轴，X 轴刻度也在这里同步重建。
                panel.Refresh();
                if (_vm != null)
                    _vm.StatusText = $"{curve.Name}: 显示模式已切换为 {header}";
            };
            miTime.Items.Add(item);
        }
        cm.Items.Add(miTime);

        cm.Items.Add(new Separator());

        var miRemove = new MenuItem { Header = "移除该曲线", FontSize = 13 };
        miRemove.Click += (_, _) =>
        {
            panel.RemoveCurve(curve);
            if (_vm != null)
                _vm.StatusText = $"已移除: {curve.Name}";
        };
        cm.Items.Add(miRemove);

        return cm;
    }

    /// <summary>
    /// 构建图表右键菜单：按索引排列
    /// </summary>
    private ContextMenu BuildChartContextMenu(ChartPanel panel)
    {
        var cm = new ContextMenu();

        /* [PATCH-ANALYSIS-CHARTMENU] 图表空白区右键: 自动缩放 / 清除本图表 */
        var miAutoScale = new MenuItem { Header = "自动缩放", FontSize = 13 };
        miAutoScale.Click += (_, _) =>
        {
            panel.Refresh();   /* suppressAutoScale=false ⇒ 重算所有曲线包围盒并 SetLimits */
            if (_vm != null) _vm.StatusText = $"{panel.Title}: 已自动缩放";
        };
        cm.Items.Add(miAutoScale);

        var miClear = new MenuItem { Header = "清除本图表", FontSize = 13 };
        miClear.Click += (_, _) =>
        {
            panel.ClearCurves();
            if (_vm != null) _vm.StatusText = $"{panel.Title}: 已清除本图表曲线";
        };
        cm.Items.Add(miClear);
        cm.Items.Add(new Separator());

        // 按索引排列
        var miIndex = new MenuItem { Header = "按索引排列", FontSize = 13 };
        miIndex.Click += (_, _) => XAxisMode_IndexBased_Click_ForPanel(panel);
        cm.Items.Add(miIndex);

        // 提示如何设置横坐标（不可点击）
        cm.Items.Add(new Separator());
        cm.Items.Add(new MenuItem
        {
            Header = "设置横坐标：右键某条曲线的图例标签",
            FontSize = 12,
            IsEnabled = false
        });

        return cm;
    }

    private void CurveRemove_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBlock tb) return;
        if (tb.DataContext is not CurveItem curve) return;

        var panel = FindParentDataContext<ChartPanel>(tb);
        panel?.RemoveCurve(curve);

        if (_vm != null)
            _vm.StatusText = $"已移除: {curve.Name}";
    }

    #endregion

    #region X轴设置

    /// <summary>
    /// 从MenuItem的DataContext获取ChartPanel
    /// </summary>
    private ChartPanel? GetChartPanelFromMenuItem(MenuItem menuItem)
    {
        return menuItem.DataContext as ChartPanel;
    }

    /// <summary>
    /// 直接对指定面板切换为索引模式（供右键菜单调用）
    /// </summary>
    private void XAxisMode_IndexBased_Click_ForPanel(ChartPanel panel)
    {
        panel.XAxisMode = XAxisMode.IndexBased;
        panel.XAxisColumnName = null;
        if (_vm != null)
            _vm.StatusText = $"{panel.Title}: X轴已切换为按照索引排列";
    }

    /// <summary>
    /// 窗口右键菜单：所有面板切换为索引模式
    /// </summary>
    private void AllWindows_IndexBased_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;

        foreach (var panel in _vm.ChartPanels)
        {
            panel.XAxisMode = XAxisMode.IndexBased;
            panel.XAxisColumnName = null;
        }

        _vm.StatusText = "所有图表已切换为按照索引排列";
    }

    private void XAxisMode_IndexBased_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem) return;
        var panel = GetChartPanelFromMenuItem(menuItem);
        if (panel == null) return;

        panel.XAxisMode = XAxisMode.IndexBased;
        panel.XAxisColumnName = null;
        if (_vm != null)
            _vm.StatusText = $"{panel.Title}: X轴已切换为按照索引排列";
    }

    private void XAxisMode_ColumnBased_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem) return;
        var panel = GetChartPanelFromMenuItem(menuItem);
        if (panel == null) return;

        panel.XAxisMode = XAxisMode.ColumnBased;

        // 如果还没有选择X轴列，尝试使用第一个可用列
        if (string.IsNullOrEmpty(panel.XAxisColumnName) && panel.AvailableXAxisColumns.Count > 0)
        {
            panel.XAxisColumnName = panel.AvailableXAxisColumns[0];
        }

        if (_vm != null)
            _vm.StatusText = $"{panel.Title}: X轴已切换为按照该列排列 (当前列: {panel.XAxisColumnName ?? "未选择"})";
    }

    #endregion

    #region 搜索过滤

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var keyword = SearchBox.Text?.Trim() ?? "";
        if (_vm == null) return;

        bool isSearching = !string.IsNullOrEmpty(keyword);

        foreach (FileNode fileNode in _vm.FileTree)
        {
            if (!isSearching)
            {
                // 清空搜索：折叠文件，显示所有列
                fileNode.IsExpanded = false;
                foreach (var col in fileNode.Columns)
                    col.IsVisible = true;
                continue;
            }

            bool fileHasMatch = false;
            foreach (var col in fileNode.Columns)
            {
                bool match = col.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase);
                col.IsVisible = match;
                if (match) fileHasMatch = true;
            }

            fileNode.IsExpanded = fileHasMatch;
        }
    }

    private void DeleteFileNode_Click(object sender, RoutedEventArgs e)
    {
        // 保留旧签名兼容，旧 XAML ContextMenu 已移除，此方法不再被调用
    }

    /// <summary>
    /// 删除文件节点（带确认对话框）
    /// </summary>
    private void DeleteFileNode(FileNode fileNode)
    {
        if (_vm == null) return;

        var result = MessageBox.Show(
            $"确定要删除文件 \"{fileNode.FileName}\" 吗？此操作将同时移除所有关联数据。",
            "删除文件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
            _vm.RemoveFile(fileNode);
    }

    private void AddComputedColumn_Click(object sender, RoutedEventArgs e)
    {
        // 保留旧签名兼容，旧 XAML ContextMenu 已移除，此方法不再被调用
    }

    /// <summary>
    /// 弹出添加计算列对话框
    /// </summary>
    private void ShowAddComputedColumnDialog(FileNode fileNode)
    {
        if (_vm == null) return;

        var existingNames = fileNode.Columns.Select(c => c.Name).ToList();
        var allColumnNames = fileNode.Columns.Select(c => c.Name).ToList();

        var dialog = new AddComputedColumnDialog(existingNames, allColumnNames)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                _vm.AddComputedColumn(fileNode, dialog.NewColumnName, dialog.Formula);
            }
            catch (Exception ex)
            {
                _vm.StatusText = $"添加计算列失败: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// 右键计算列 → 重新编辑公式（仅在 IsComputed=true 时弹出）
    /// </summary>
    private void EditComputedColumn(ColumnNode colNode)
    {
        if (_vm == null) return;

        // 找到父 FileNode
        var fileNode = _vm.FileTree.FirstOrDefault(f => f.FileName == colNode.ParentFileName);
        if (fileNode == null) return;

        // 从表头/字典获取已有RC公式
        var flight = fileNode.Data;

        // 优先取 ${列名} 格式（人类可读），若无则从RC反向转换
        string existingFormula;
        if (flight.ComputedColumnFormulas.TryGetValue(colNode.Name, out var colFormat))
        {
            existingFormula = colFormat;
        }
        else if (flight.ComputedColumnRcFormulas.TryGetValue(colNode.Name, out var rcFormula))
        {
            int idx = flight.ColumnOrder.IndexOf(colNode.Name);
            existingFormula = FormulaParser.ConvertRcToColumnFormat(rcFormula, flight.ColumnOrder, idx);
        }
        else
        {
            existingFormula = "";
        }

        // 收集已有列名（排除当前列，允许保留原名）
        var existingNames = fileNode.Columns
            .Where(c => c.Name != colNode.Name)
            .Select(c => c.Name)
            .ToList();

        // 下拉框列名：所有列（包括当前列，用于完整引用显示）
        var allColumnNames = fileNode.Columns.Select(c => c.Name).ToList();

        var dialog = new AddComputedColumnDialog(existingNames, allColumnNames, colNode.Name, existingFormula)
        {
            Owner = this,
            Title = "编辑计算列公式"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                _vm.UpdateComputedColumn(fileNode, colNode, dialog.NewColumnName, dialog.Formula);
            }
            catch (Exception ex)
            {
                _vm.StatusText = $"更新计算列失败: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// 右键计算列 → 删除该列
    /// </summary>
    private void DeleteComputedColumn(ColumnNode colNode)
    {
        if (_vm == null) return;

        var fileNode = _vm.FileTree.FirstOrDefault(f => f.FileName == colNode.ParentFileName);
        if (fileNode == null) return;

        var result = MessageBox.Show(
            $"确定要删除计算列 \"{colNode.Name}\" 吗？此操作不可撤销。",
            "删除计算列",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
        {
            try
            {
                _vm.RemoveComputedColumn(fileNode, colNode);
            }
            catch (Exception ex)
            {
                _vm.StatusText = $"删除计算列失败: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// TreeView右键弹出处理
    /// - FileNode: "添加公式列" / "删除此文件"
    /// - ColumnNode (IsComputed): "编辑公式" / "删除列" / "添加公式列"
    /// - ColumnNode (普通): "添加公式列"
    /// </summary>
    /// <summary>[PATCH-ANALYSIS-RENAME] 文件节点重命名（仅内存，有效期至程序关闭）</summary>
    private void ShowRenameFileDialog(FileNode fileNode)
    {
        if (_vm == null) return;
        var others = _vm.FileTree.Where(f => f != fileNode).Select(f => f.FileName);
        var dialog = new RenameFileDialog(fileNode.FileName, others) { Owner = this };
        if (dialog.ShowDialog() == true)
            _vm.RenameFile(fileNode, dialog.NewName);
    }

    private void DataTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var treeViewItem = FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (treeViewItem == null) return;

        if (treeViewItem.DataContext is FileNode fileNode)
        {
            treeViewItem.IsSelected = true;
            e.Handled = true;

            var cm = new ContextMenu();
            AddMenuItem(cm, "添加公式列", "\uE948", () => ShowAddComputedColumnDialog(fileNode));
            AddMenuItem(cm, "重命名", "\uE8AC", () => ShowRenameFileDialog(fileNode));
            cm.Items.Add(new Separator());
            AddMenuItem(cm, "删除此文件", "\uE74D", () => DeleteFileNode(fileNode));
            cm.IsOpen = true;
        }
        else if (treeViewItem.DataContext is ColumnNode colNode && colNode.IsComputed)
        {
            treeViewItem.IsSelected = true;
            e.Handled = true;

            var parentFileNode = _vm?.FileTree.FirstOrDefault(f => f.FileName == colNode.ParentFileName);

            var cm = new ContextMenu();
            AddMenuItem(cm, "编辑公式", "\uE948", () => EditComputedColumn(colNode));
            cm.Items.Add(new Separator());
            AddMenuItem(cm, "删除列", "\uE74D", () => DeleteComputedColumn(colNode));
            cm.Items.Add(new Separator());
            if (parentFileNode != null)
                AddMenuItem(cm, "添加公式列", "\uE710", () => ShowAddComputedColumnDialog(parentFileNode));
            cm.IsOpen = true;
        }
        else if (treeViewItem.DataContext is ColumnNode colNodeNonComputed)
        {
            treeViewItem.IsSelected = true;
            e.Handled = true;

            var parentFileNode = _vm?.FileTree.FirstOrDefault(f => f.FileName == colNodeNonComputed.ParentFileName);

            var cm = new ContextMenu();
            if (parentFileNode != null)
                AddMenuItem(cm, "添加公式列", "\uE710", () => ShowAddComputedColumnDialog(parentFileNode));
            cm.IsOpen = true;
        }
    }

    /// <summary>快捷创建带图标的MenuItem</summary>
    private void AddMenuItem(ContextMenu cm, string header, string glyph, Action onClick)
    {
        var mi = new MenuItem
        {
            Header = header,
            Icon = new TextBlock
            {
                FontFamily = (System.Windows.Media.FontFamily)FindResource("SymbolThemeFontFamily"),
                Text = glyph
            }
        };
        mi.Click += (s, args) => onClick();
        cm.Items.Add(mi);
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T parent)
                return parent;
            child = System.Windows.Media.VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    #endregion

    #region 辅助

    private static T? FindParent<T>(DependencyObject? obj) where T : DependencyObject
    {
        while (obj != null)
        {
            if (obj is T match) return match;
            try { obj = VisualTreeHelper.GetParent(obj); }
            catch { return null; }
        }
        return null;
    }

    private static T? FindParentDataContext<T>(DependencyObject obj) where T : class
    {
        var current = obj as DependencyObject;
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.DataContext is T match)
                return match;
            try { current = VisualTreeHelper.GetParent(current); }
            catch { return null; }
        }
        return null;
    }

    /// <summary>
    /// 在散点数据中对指定X值进行线性插值
    /// </summary>
    /// <summary>X 轴悬停文本：字符串时间列显示原值，数值时间戳从 00:00:00 起累加</summary>
    private static string FormatXAxisHoverText(ChartPanel panel, double value)
    {
        if (!panel.IsXAxisTime || panel.XAxisColumnName == null)
            return value.ToString("F1");

        return TimeAxisFormatter.FormatTimeValue(value, panel.CurrentXSpan,
            panel.XAxisUnixScale, panel.XAxisUnixOffset, panel.GetDisplayDecimals(panel.XAxisColumnName));
    }

    /// <summary>
    /// Y 值显示文本：字符串时间列显示原值、数值时间戳从 00:00:00 起累加（均按所选单位最高精度）；
    /// 其余按原始值/插值分别用 G / F3
    /// </summary>
    private static string FormatYText(ChartPanel panel, CurveItem curve, double value, bool interpolated)
    {
        var data = curve.Column.Data;
        var mode = data.GetTimeDisplayMode(curve.Column.Name);
        if (mode != TimeDisplayMode.Raw)
        {
            return TimeAxisFormatter.FormatTimeValue(value, panel.CurrentYSpan,
                data.GetTimeDisplayScale(curve.Column.Name),
                data.GetTimeDisplayOffsetSeconds(curve.Column.Name),
                panel.GetDisplayDecimals(curve.Column.Name));
        }

        return interpolated ? value.ToString("F3") : value.ToString("G");
    }

    private static double? InterpolateAtX(ScottPlot.Plottables.Scatter scatter, double targetX)
    {
        var points = scatter.Data.GetScatterPoints();
        if (points.Count < 2) return null;

        // 找到targetX两侧最近的两个点
        double? leftX = null, leftY = null;
        double? rightX = null, rightY = null;

        for (int idx = 0; idx < points.Count; idx++)
        {
            double px = points[idx].X;
            double py = points[idx].Y;
            if (double.IsNaN(px) || double.IsNaN(py)) continue;

            if (px <= targetX)
            {
                leftX = px;
                leftY = py;
            }
            else if (rightX == null)
            {
                rightX = px;
                rightY = py;
                break;
            }
        }

        // 两侧都有点才插值
        if (leftX.HasValue && leftY.HasValue && rightX.HasValue && rightY.HasValue)
        {
            double t = (targetX - leftX.Value) / (rightX.Value - leftX.Value);
            return leftY.Value + t * (rightY.Value - leftY.Value);
        }

        // 只有一侧有点，返回最近的点
        if (leftY.HasValue) return leftY.Value;
        if (rightY.HasValue) return rightY.Value;

        return null;
    }

    /// <summary>
    /// 找到最近的有原始数据的X位置（至少有一个曲线在该位置有非NaN值）
    /// </summary>
    private static double? FindNearestDataRowX(ChartPanel panel, List<CurveItem> curves, double targetX)
    {
        const double sampleInterval = 1;

        // 收集所有曲线的X值（唯一值）
        var allXValues = new HashSet<double>();
        foreach (var curve in curves)
        {
            if (!curve.Column.Data.Parameters.TryGetValue(curve.Column.Name, out var yValues))
                continue;

            // 根据当前面板的X轴模式获取X值
            double[] xValues;
            if (panel.XAxisMode == XAxisMode.ColumnBased
                && !string.IsNullOrEmpty(panel.XAxisColumnName)
                && curve.Column.Data.Parameters.TryGetValue(panel.XAxisColumnName, out var rawXValues)
                && rawXValues.Length == yValues.Length)
            {
                // 使用指定的X轴列
                xValues = rawXValues;
            }
            else
            {
                // 索引模式：使用 索引 * 间隔时间
                xValues = Enumerable.Range(0, yValues.Length).Select(i => (double)i * sampleInterval).ToArray();
            }

            for (int i = 0; i < xValues.Length; i++)
            {
                if (!double.IsNaN(xValues[i]) && !double.IsNaN(yValues[i]))
                {
                    allXValues.Add(xValues[i]);
                }
            }
        }

        if (allXValues.Count == 0) return null;

        // 找到最近的X值
        double bestX = allXValues.First();
        double bestDist = double.MaxValue;
        foreach (var x in allXValues)
        {
            double dist = Math.Abs(x - targetX);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestX = x;
            }
        }

        return bestX;
    }

    #endregion

    #region 主题切换

    private void ThemeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;
        if (sender is not ComboBox cb || cb.SelectedItem is not string mode) return;

        ApplyAppTheme(mode);
    }

    public void ApplyAppTheme(string mode)
    {
#pragma warning disable WPF0001 // ThemeMode 是实验性 API
        try
        {
            Application.Current.ThemeMode = mode switch
            {
                "Dark" => ThemeMode.Dark,
                "Light" => ThemeMode.Light,
                _ => ThemeMode.System
            };
        }
        catch { }
#pragma warning restore WPF0001

        bool isDark = mode == "Dark" || (mode == "System" && IsSystemDark());
        ApplyScottPlotTheme(isDark);
        LinkAllAxes();

        if (_vm != null) _vm.StatusText = $"主题已切换: {mode}";
    }

    private void ApplyScottPlotTheme(bool dark)
    {
        if (_vm == null) return;

        foreach (var panel in _vm.ChartPanels)
        {
            if (panel.Plot == null) continue;
            panel.IsDark = dark;
            panel.Refresh();
        }

        // 强制所有图表控件重绘
        foreach (var child in FindVisualChildren<ScottPlot.WPF.WpfPlot>(this))
        {
            child.Refresh();
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
    {
        if (depObj == null) yield break;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(depObj); i++)
        {
            var child = VisualTreeHelper.GetChild(depObj, i);
            if (child is T t) yield return t;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    private static bool IsSystemDark()
    {
        try
        {
            var val = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return val is int v && v == 0;
        }
        catch { return false; }
    }

    #endregion
}

public class ScottColorToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is ScottPlot.Color sc)
            return System.Drawing.Color.FromArgb(255, (byte)(sc.R * 255), (byte)(sc.G * 255), (byte)(sc.B * 255));
        return System.Windows.Media.Colors.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
