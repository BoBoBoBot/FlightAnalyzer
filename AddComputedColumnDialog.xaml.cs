using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FlightAnalyzer.Services;

namespace FlightAnalyzer;

public partial class AddComputedColumnDialog : Window
{
    private readonly HashSet<string> _existingColumns;
    private readonly List<string> _allColumnNames;

    /// <summary>"插入列"下拉框的数据视图，用于按 ${ 后已输入的内容实时筛选</summary>
    private readonly ICollectionView _columnView;

    /// <summary>构造期间忽略下拉框的选中事件（避免初始化时往公式里插东西）</summary>
    private bool _initializing = true;

    /// <summary>上一次看到的 ${... 前缀，用于判断是否需要重新展开下拉框</summary>
    private string? _lastRefPrefix;

    public string NewColumnName { get; private set; } = string.Empty;
    public string Formula { get; private set; } = string.Empty;

    public AddComputedColumnDialog(
        IEnumerable<string> existingColumns,
        IEnumerable<string> allColumnNames,
        string? existingName = null,
        string? existingFormula = null)
    {
        InitializeComponent();
        _existingColumns = new HashSet<string>(existingColumns, StringComparer.OrdinalIgnoreCase);
        _allColumnNames = allColumnNames.ToList();

        // 填充下拉框（用视图包一层，方便按输入内容过滤）
        _columnView = new CollectionViewSource { Source = _allColumnNames }.View;
        ColumnPicker.ItemsSource = _columnView;
        // 关键：ItemsSource 是 CollectionView 时 ComboBox 默认与 CurrentItem 同步，
        // 过滤刷新后会自动"选中第一项"，用户再点同一项就不会触发 SelectionChanged
        ColumnPicker.IsSynchronizedWithCurrentItem = false;
        if (!string.IsNullOrEmpty(existingName))
        {
            ColumnPicker.SelectedItem = _allColumnNames.FirstOrDefault(
                n => string.Equals(n, existingName, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(existingName))
        {
            ColumnNameBox.Text = existingName;
            _existingColumns.Remove(existingName);
        }
        if (!string.IsNullOrEmpty(existingFormula))
        {
            FormulaBox.Text = existingFormula;
        }

        _initializing = false;
        ColumnPicker.DropDownClosed += (_, _) => _lastRefPrefix = null;
    }

    private void ColumnNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ValidateInputs();
    }

    private void FormulaBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SyncColumnPickerWithCaret(openDropDown: true);
        ValidateInputs();
    }

    /// <summary>
    /// 光标/选区变化：只更新过滤内容，不主动展开下拉框
    /// （鼠标框选公式文本时不该突然弹出列表）
    /// </summary>
    private void FormulaBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        SyncColumnPickerWithCaret(openDropDown: false, trackPrefix: false);
    }

    /// <summary>
    /// 公式框按键：Tab 主动唤出下拉框；下拉已展开时回车=填入第一条、Esc=收起
    /// </summary>
    private void FormulaBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            if (TryGetPendingRef(out _, out string tabPrefix))
            {
                ApplyColumnFilter(tabPrefix);
                _lastRefPrefix = tabPrefix;

                if (_columnView.Cast<object>().Any())
                {
                    ColumnPicker.IsDropDownOpen = true;
                    e.Handled = true;
                }
            }
            return;
        }

        if (!ColumnPicker.IsDropDownOpen) return;

        if (e.Key == Key.Escape)
        {
            ColumnPicker.IsDropDownOpen = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && TryGetPendingRef(out _, out _))
        {
            // 回车优先填入第一条筛选结果，而不是直接提交对话框
            if (_columnView.Cast<object>().FirstOrDefault() is string first)
            {
                InsertColumnRef(first);
                ColumnPicker.IsDropDownOpen = false;
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// 光标左侧若是未闭合的 "${prefix"，就用 prefix 过滤"插入列"列表并展开下拉框。
    /// 例如输入 "${电" 时只剩含"电"的列。
    /// </summary>
    private void SyncColumnPickerWithCaret(bool openDropDown, bool trackPrefix = true)
    {
        if (_columnView == null || _initializing) return;

        if (TryGetPendingRef(out _, out string prefix))
        {
            ApplyColumnFilter(prefix);
            if (!trackPrefix) return;

            bool prefixChanged = !string.Equals(prefix, _lastRefPrefix, StringComparison.Ordinal);
            _lastRefPrefix = prefix;

            if (openDropDown && prefixChanged && _columnView.Cast<object>().Any())
                ColumnPicker.IsDropDownOpen = true;
        }
        else
        {
            ApplyColumnFilter(string.Empty);
            if (!trackPrefix) return;

            if (_lastRefPrefix != null)
            {
                ColumnPicker.IsDropDownOpen = false;
                _lastRefPrefix = null;
            }
        }
    }

    private void ApplyColumnFilter(string prefix)
    {
        _columnView.Filter = string.IsNullOrEmpty(prefix)
            ? null
            : o => o is string name && name.Contains(prefix, StringComparison.OrdinalIgnoreCase);

        // 复位选中：否则"第一项已被自动选中"时，用户再点同一项不会触发 SelectionChanged
        if (ColumnPicker.SelectedIndex != -1)
            ColumnPicker.SelectedIndex = -1;
    }

    /// <summary>
    /// 检查光标左侧是否存在未闭合的 "${"。命中时 refStart = '$' 的位置，prefix = ${ 之后到光标的内容。
    /// </summary>
    private bool TryGetPendingRef(out int refStart, out string prefix)
    {
        refStart = -1;
        prefix = string.Empty;

        string text = FormulaBox.Text ?? string.Empty;
        int caret = Math.Clamp(FormulaBox.CaretIndex, 0, text.Length);
        if (caret < 2) return false;

        int idx = text.LastIndexOf("${", caret - 1, StringComparison.Ordinal);
        if (idx < 0) return false;

        // ${ 到光标之间不允许出现 } 或另一个 $，否则说明这个引用已闭合/不是当前引用
        for (int i = idx + 2; i < caret; i++)
        {
            if (text[i] is '}' or '$') return false;
        }

        refStart = idx;
        prefix = text[(idx + 2)..caret];
        return true;
    }

    /// <summary>下拉框选择列名时，将 ${列名} 插入公式栏光标位置</summary>
    private void ColumnPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;

        // 下拉选择即自动插入（更符合直觉）
        if (ColumnPicker.SelectedItem is string colName)
        {
            InsertColumnRef(colName);
            // 插入后取消选中，允许重复选同一项
            ColumnPicker.SelectedIndex = -1;
        }
    }

    /// <summary>
    /// 点击下拉列表项时直接把该列插入公式。
    /// 挂在项容器上而不是 ComboBox 上：popup 里的点击不会路由到 ComboBox；
    /// 也不能只靠 SelectionChanged —— 同一项被再次点击时选择没有"变化"，事件不会触发。
    /// </summary>
    private void ColumnItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBoxItem { DataContext: string colName }) return;

        // 已经插入过（此时 ${...} 已闭合，不再命中）就直接返回，避免重复插入
        if (!TryGetPendingRef(out _, out _)) return;

        InsertColumnRef(colName);
        ColumnPicker.IsDropDownOpen = false;
        ColumnPicker.SelectedIndex = -1;

        // 消耗掉这次按下，避免 ComboBox 再按"选中项"处理一遍
        e.Handled = true;
    }

    /// <summary>点击"插入"按钮，将下拉框选中列插入公式栏</summary>
    private void InsertColumnName_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnPicker.SelectedItem is string colName)
        {
            InsertColumnRef(colName);
        }
    }

    /// <summary>在公式栏插入 ${列名}：若光标正处在未闭合的 ${前缀 中，则整体替换该片段</summary>
    private void InsertColumnRef(string colName)
    {
        if (_initializing) return;

        string refStr = $"${{{colName}}}";

        if (TryGetPendingRef(out int refStart, out _))
        {
            string text = FormulaBox.Text ?? string.Empty;
            int caret = Math.Clamp(FormulaBox.CaretIndex, 0, text.Length);

            FormulaBox.Text = text[..refStart] + refStr + text[caret..];
            FormulaBox.CaretIndex = refStart + refStr.Length;
            FormulaBox.Focus();
            return;
        }

        InsertAtCaret(refStr);
    }

    /// <summary>在公式栏光标处插入文本</summary>
    private void InsertAtCaret(string text)
    {
        int caret = FormulaBox.CaretIndex;
        FormulaBox.Text = FormulaBox.Text.Insert(caret, text);
        FormulaBox.CaretIndex = caret + text.Length;
        FormulaBox.Focus();
    }

    /// <summary>"!"按钮：弹出可用公式与函数列表，选中后插入函数名</summary>
    private void ShowFormulaHelp_Click(object sender, RoutedEventArgs e)
    {
        var help = new FormulaHelpWindow { Owner = this };
        if (help.ShowDialog() == true && !string.IsNullOrEmpty(help.InsertText))
        {
            InsertAtCaret(help.InsertText);
        }
    }

    private void ValidateInputs()
    {
        string colName = ColumnNameBox.Text?.Trim() ?? "";
        string formula = FormulaBox.Text?.Trim() ?? "";

        if (string.IsNullOrEmpty(colName))
        {
            ErrorText.Text = "列名不能为空";
            OkButton.IsEnabled = false;
            return;
        }

        if (_existingColumns.Contains(colName))
        {
            ErrorText.Text = $"列名 \"{colName}\" 已存在";
            OkButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(formula))
        {
            ErrorText.Text = "公式不能为空";
            OkButton.IsEnabled = false;
            return;
        }

        // 验证公式语法
        var (isValid, error) = FormulaParser.ValidateFormula(formula, _existingColumns);
        if (!isValid)
        {
            ErrorText.Text = error;
            OkButton.IsEnabled = false;
            return;
        }

        ErrorText.Text = "";
        OkButton.IsEnabled = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ColumnNameBox.Text))
        {
            ErrorText.Text = "列名不能为空";
            return;
        }
        NewColumnName = ColumnNameBox.Text.Trim();
        Formula = FormulaBox.Text.Trim();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
