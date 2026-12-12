using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Win115.Helpers;
public static class DiagnosticDialog
{
    public static async Task ShowAsync(XamlRoot root,nint hwnd)
    {
        var panel=new StackPanel{Spacing=10,MinWidth=420};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
        var previous=new CheckBox{Content="包含历史会话",IsChecked=true};
        var level=new ComboBox{Header="日志级别",ItemsSource=new[]{"全部","仅警告","仅错误","仅信息"},SelectedIndex=0};
        var preview=new TextBox{Header="日志预览（最多500条）",IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=250};
        var result=new TextBlock{TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        var more=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        var confirm=new CheckBox{Content="确认清除全部诊断历史（不删除网盘文件）",IsChecked=false};
        string SelectedLevel()=>level.SelectedIndex switch{1=>"warning",2=>"error",3=>"info",_=>"all"};
        void Refresh(){var s=DiagnosticJournal.Status();status.Text=$"磁盘记录：{(s.DiskHealthy?"正常":"不可用，内存缓冲仍在工作")} · {s.Files} 个文件 · {s.BufferedEvents} 条内存事件\n{s.Directory??DiagnosticJournal.PreferredDirectory}";}
        bool busy=false;
        async Task Run(Func<Task> task){if(busy)return;busy=true;foreach(var row in new[]{actions,more})foreach(var child in row.Children)if(child is Button b)b.IsEnabled=false;try{await task();}catch(Exception ex){DiagnosticJournal.Record("legacy_error","diagnostic","error",exception:ex);result.Text="操作失败，请尝试打开诊断目录。";}finally{busy=false;foreach(var row in new[]{actions,more})foreach(var child in row.Children)if(child is Button b)b.IsEnabled=true;Refresh();}}
        void AddButton(StackPanel row,string label,Func<Task> action){var b=new Button{Content=label};b.Click+=async(_,_)=>await Run(action);row.Children.Add(b);}
        AddButton(actions,"另存为 JSON",async()=>{
            var picker=new FileSavePicker{SuggestedFileName=$"Win115-diagnostic-{DateTime.Now:yyyyMMdd-HHmmss}"};
            picker.FileTypeChoices.Add("JSON 诊断报告",new[]{".json"});
            WinRT.Interop.InitializeWithWindow.Initialize(picker,hwnd);
            var file=await picker.PickSaveFileAsync();if(file is null)return;
            var include=previous.IsChecked==true;var selected=SelectedLevel();
            var json=await Task.Run(()=>DiagnosticJournal.Export(include,selected));
            await Windows.Storage.FileIO.WriteTextAsync(file,json);
            DiagnosticJournal.Record("diagnostic_export","diagnostic");result.Text="已保存："+file.Path;
        });
        AddButton(actions,"预览",async()=>{var include=previous.IsChecked==true;var selected=SelectedLevel();preview.Text=await Task.Run(()=>DiagnosticJournal.Export(include,selected,500));result.Text="仅显示最近500条。";});
        AddButton(actions,"复制",async()=>{var include=previous.IsChecked==true;var selected=SelectedLevel();var json=await Task.Run(()=>DiagnosticJournal.Export(include,selected));var data=new DataPackage();data.SetText(json);Clipboard.SetContent(data);Clipboard.Flush();result.Text="已复制诊断报告。";});
        AddButton(actions,"直接保存日志",async()=>{
            var include=previous.IsChecked==true;var selected=SelectedLevel();
            var json=await Task.Run(()=>DiagnosticJournal.Export(include,selected));
            var folder=Path.Combine(DiagnosticJournal.Status().Directory??DiagnosticJournal.PreferredDirectory,"Exports");
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,$"Win115-diagnostic-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
            await File.WriteAllTextAsync(path,json);
            DiagnosticJournal.Record("diagnostic_export","diagnostic");
            result.Text="已保存："+path;
            Process.Start(new ProcessStartInfo{FileName="explorer.exe",Arguments="/select,\""+path+"\"",UseShellExecute=true});
        });
        AddButton(more,"打开诊断目录",()=>{var path=DiagnosticJournal.Status().Directory??DiagnosticJournal.PreferredDirectory;Directory.CreateDirectory(path);Process.Start(new ProcessStartInfo{FileName=path,UseShellExecute=true});return Task.CompletedTask;});
        AddButton(more,"清除日志",()=>{if(confirm.IsChecked!=true){result.Text="请先勾选清除确认。";return Task.CompletedTask;}DiagnosticJournal.Clear();preview.Text="";confirm.IsChecked=false;result.Text="已请求清除历史日志。";return Task.CompletedTask;});
        AddButton(more,"刷新状态",()=>{Refresh();return Task.CompletedTask;});
        AddButton(more,"旧版日志目录",()=>{var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Win115","Logs");if(!Directory.Exists(path)){result.Text="没有旧版日志。";return Task.CompletedTask;}Process.Start(new ProcessStartInfo{FileName=path,UseShellExecute=true});result.Text="旧版日志可能含隐私，请勿直接分享。";return Task.CompletedTask;});
        panel.Children.Add(status);panel.Children.Add(previous);panel.Children.Add(level);panel.Children.Add(actions);panel.Children.Add(preview);panel.Children.Add(more);panel.Children.Add(confirm);panel.Children.Add(result);
        panel.Children.Add(new TextBlock{Text="自动保留每个目录最近8个日志文件，每个约2MiB。导出不包含原始请求、文件名、账号或登录凭证。旧版原始日志不随报告导出。",TextWrapping=TextWrapping.Wrap});
        Refresh();
        var dialog=new ContentDialog{XamlRoot=root,Title="日志与诊断",Content=new ScrollViewer{MaxHeight=650,Content=panel},CloseButtonText="关闭"};
        await dialog.ShowAsync();
    }
}
