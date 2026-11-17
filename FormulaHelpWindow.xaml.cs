using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FlightAnalyzer.Services;

namespace FlightAnalyzer;

/// <summary>
/// 公式帮助窗口：按分类列出全部可用函数，选中后显示语法/说明/示例，
/// 可把函数名插入到公式编辑框（由调用方处理插入位置）。
/// </summary>
public partial class FormulaHelpWindow : Window
{
    /// <summary>用户选择插入的文本（如 "ROUND("），取消时为 null</summary>
    public string? InsertText { get; private set; }

    public FormulaHelpWindow()
    {
        InitializeComponent();

        var view = new ListCollectionView(FormulaFunctions.All.ToList())
        {
            GroupDescriptions = { new PropertyGroupDescription(nameof(FormulaFunctions.FunctionInfo.Category)) }
        };
        FuncList.ItemsSource = view;

        SyntaxHint.Text = BuildSyntaxHint();
    }

    private static string BuildSyntaxHint()
    {
        var lines = FormulaFunctions.Operators.Select(o => $"• {o.Op}：{o.Desc}   例：{o.Example}");
        return "变量用 ${列名} 引用（相当于 Excel 的单元格引用），函数名不区分大小写。\n" + string.Join("\n", lines);
    }

    private void FuncList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FuncList.SelectedItem is not FormulaFunctions.FunctionInfo info)
        {
            InsertButton.IsEnabled = false;
            DetailName.Text = string.Empty;
            DetailSyntax.Text = string.Empty;
            DetailCategory.Text = string.Empty;
            DetailDesc.Text = string.Empty;
            DetailExample.Text = string.Empty;
            return;
        }

        DetailName.Text = info.Name;
        DetailSyntax.Text = info.Syntax;
        DetailCategory.Text = "分类：" + info.Category + "　　参数个数：" +
            (info.MaxArgs == int.MaxValue ? $"{info.MinArgs} 个及以上" : $"{info.MinArgs}~{info.MaxArgs}");
        DetailDesc.Text = info.Description;
        DetailExample.Text = info.Example;
        InsertButton.IsEnabled = true;
    }

    private void FuncList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        InsertSelected();
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        InsertSelected();
    }

    private void InsertSelected()
    {
        if (FuncList.SelectedItem is not FormulaFunctions.FunctionInfo info) return;

        InsertText = FormulaFunctions.ToInsertText(info);
        DialogResult = true;
    }
}
