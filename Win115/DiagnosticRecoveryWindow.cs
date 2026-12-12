using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Win115.Helpers;
namespace Win115;
public sealed class DiagnosticRecoveryWindow:Window
{
    public DiagnosticRecoveryWindow()
    {
        Title="Win115 启动失败";
        var root=new StackPanel{Padding=new Thickness(20),Spacing=12};
        root.Children.Add(new TextBlock{Text="Win115 启动失败。请导出诊断报告后重启。",TextWrapping=TextWrapping.Wrap});
        var button=new Button{Content="日志与诊断"};
        button.Click+=async(_,_)=>await DiagnosticDialog.ShowAsync(root.XamlRoot,WinRT.Interop.WindowNative.GetWindowHandle(this));
        root.Children.Add(button);
        var folder=new TextBlock{Text=DiagnosticJournal.Status().Directory??DiagnosticJournal.PreferredDirectory,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
        root.Children.Add(folder);Content=root;
    }
}
