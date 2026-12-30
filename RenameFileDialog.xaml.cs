using System.Windows;
using System.Windows.Input;

namespace FlightAnalyzer;

/// <summary>
/// [PATCH-ANALYSIS-RENAME] 文档重命名对话框（纯内存命名，不写磁盘）。
/// </summary>
public partial class RenameFileDialog : Window
{
    private readonly HashSet<string> _otherNames;
    public string NewName { get; private set; } = string.Empty;

    public RenameFileDialog(string oldName, IEnumerable<string> otherNames)
    {
        InitializeComponent();
        _otherNames = new HashSet<string>(otherNames, StringComparer.OrdinalIgnoreCase);
        NameBox.Text = oldName;
        NameBox.SelectAll();
        NameBox.Focus();
    }

    /// <summary>输入变化时清掉上一次的错误提示，避免改了名字后仍显示"名称不能为空"</summary>
    private void NameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ErrorText.Text = string.Empty;
    }

    private void NameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            ErrorText.Text = "名称不能为空";
            return;
        }
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        {
            ErrorText.Text = "名称包含非法字符";
            return;
        }
        if (_otherNames.Contains(name))
        {
            ErrorText.Text = "已存在同名文档";
            return;
        }
        NewName = name;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
