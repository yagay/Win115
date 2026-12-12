using Autofac;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Tanovo.ExtensionMethods;
using Win115.Models;
using Win115.ViewModels;
using WinUIEx;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Win115.Views
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MyFilesPage : Page
    {
        private MyFilesViewModel? viewModel;
        private UserInfoModel? _user;
        private bool _updatingFilter;
        private async void QuickType_Changed(object sender,SelectionChangedEventArgs e){if(_updatingFilter||viewModel is null||quickType.SelectedIndex<0)return;await viewModel.ApplyFiltersAsync(viewModel.Filters with {Type=quickType.SelectedIndex});}
        private async void ClearFilter_Click(object sender,RoutedEventArgs e){if(viewModel is null)return;_updatingFilter=true;quickType.SelectedIndex=0;_updatingFilter=false;await viewModel.ApplyFiltersAsync(new FileFilterOptions());}
        private async void LoadFilterPage_Click(object sender,RoutedEventArgs e){if(viewModel is not null)await viewModel.FileItems.LoadManualAsync();}
        private async void AdvancedFilter_Click(object sender,RoutedEventArgs e)
        {
            if(viewModel is null)return;
            var f=viewModel.Filters;
            var fields=new StackPanel{Spacing=8};
            NumberBox Number(string header,double? value){var c=new NumberBox{Header=header,Minimum=0,Value=value??double.NaN};fields.Children.Add(c);return c;}
            TextBox Text(string header,string value){var c=new TextBox{Header=header,Text=value};fields.Children.Add(c);return c;}
            CheckBox Check(string label,bool value){var c=new CheckBox{Content=label,IsChecked=value};fields.Children.Add(c);return c;}
            ComboBox Choice(string header,string[] items,int selected){var c=new ComboBox{Header=header,ItemsSource=items,SelectedIndex=selected,HorizontalAlignment=HorizontalAlignment.Stretch};fields.Children.Add(c);return c;}
            DatePicker Date(string header,DateTime? value){var c=new DatePicker{Header=header};if(value.HasValue)c.SelectedDate=new DateTimeOffset(value.Value);fields.Children.Add(c);return c;}
            var min=Number("最小大小 (MiB)",f.MinimumMiB);var max=Number("最大大小 (MiB)",f.MaximumMiB);
            var include=Text("名称包含",f.Include);var exclude=Text("名称排除",f.Exclude);var suffix=Text("后缀（空格分隔）",f.Suffix);
            int[] definitions={0,1,2,3,4,5,100};var quality=Choice("视频画质",new[]{"全部","标清","高清","超清","1080P","4K","原画"},Math.Max(0,Array.IndexOf(definitions,f.Quality)));
            var minTime=Number("最短时长（分钟）",f.MinimumMinutes);var maxTime=Number("最长时长（分钟）",f.MaximumMinutes);
            var star=Choice("星标",new[]{"全部","已星标","未星标"},f.Star);var label=Text("标签名称",f.Label);
            var from=Date("上传起始日期",f.CreatedFrom);var to=Date("上传结束日期",f.CreatedTo);var modifiedFrom=Date("修改起始日期",f.ModifiedFrom);var modifiedTo=Date("修改结束日期",f.ModifiedTo);
            var recursive=Check("包含子目录（官方递归接口）",f.Recursive);var keep=Check("仅大小筛选时保留文件夹",f.KeepFolders);var official=Check("优先使用官方类型、后缀和星标筛选",f.PreferOfficial);
            var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="高级筛选",PrimaryButtonText="应用",CloseButtonText="取消",Content=new ScrollViewer{MaxHeight=580,Content=fields}};
            double? Value(NumberBox n)=>double.IsNaN(n.Value)?null:n.Value;
            dialog.PrimaryButtonClick+=(s,args)=>{if(min.Value>max.Value||minTime.Value>maxTime.Value||(from.SelectedDate.HasValue&&to.SelectedDate.HasValue&&from.SelectedDate>to.SelectedDate)||(modifiedFrom.SelectedDate.HasValue&&modifiedTo.SelectedDate.HasValue&&modifiedFrom.SelectedDate>modifiedTo.SelectedDate)){args.Cancel=true;dialog.Title="筛选范围无效，请检查最小值和最大值";}};
            if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
            await viewModel.ApplyFiltersAsync(f with {MinimumMiB=Value(min),MaximumMiB=Value(max),Include=include.Text.Trim(),Exclude=exclude.Text.Trim(),Suffix=suffix.Text.Trim(),Quality=definitions[Math.Max(0,quality.SelectedIndex)],MinimumMinutes=Value(minTime),MaximumMinutes=Value(maxTime),Star=Math.Max(0,star.SelectedIndex),Label=label.Text.Trim(),CreatedFrom=from.SelectedDate?.DateTime,CreatedTo=to.SelectedDate?.DateTime,ModifiedFrom=modifiedFrom.SelectedDate?.DateTime,ModifiedTo=modifiedTo.SelectedDate?.DateTime,Recursive=recursive.IsChecked==true,KeepFolders=keep.IsChecked==true,PreferOfficial=official.IsChecked==true});
        }

        /// <summary>
        /// 已挂过 ViewChanged 的滚动容器，避免重复订阅
        /// </summary>
        private readonly HashSet<ScrollViewer> _hookedScrollViewers = new();

        private DateTime _lastVisibleImageCheck;
        private bool _scrollLoading;
        private long _lastScrollLoad;
        private FilteredFileCollection? _scrollSource;
        private int _lastScrollRaw=-1;

        private static readonly TimeSpan VisibleImageCheckInterval = TimeSpan.FromMilliseconds(120);

        public MyFilesPage()
        {
            InitializeComponent();
            Loaded += MyFilesPage_Loaded;
            iv.Loaded+=FilesList_Loaded;lv.Loaded+=FilesList_Loaded;
        }

        private void MyFilesPage_Loaded(object sender, RoutedEventArgs e)
        {
            HookFilesScrollViewer(iv);
            HookFilesScrollViewer(lv);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            viewModel = App.Resolve<MyFilesViewModel>();
            _user = App.Resolve<UserInfoModel>();
            _updatingFilter=true;quickType.SelectedIndex=viewModel.Filters.Type;_updatingFilter=false;
            App.UpdatePathBar();
        }

        private async void menu_open_Click(object sender, RoutedEventArgs e)
        {
            await OpenAsync(sender, e);
        }

        private async void item_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            await OpenAsync(sender, e);
        }

        private async Task OpenAsync(object sender, RoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            MyFileItemModel? item = null;
            if (e.OriginalSource is FrameworkElement element)
            {
                if (element.DataContext is MyFileItemModel)
                {
                    item = (MyFileItemModel)element.DataContext;
                }
                else if (sender is ItemContainer ic && ic.Tag is string id)
                {
                    item = viewModel.FileItems.FirstOrDefault(x => x.Id == id);
                }
            }
            if (item == null && e.OriginalSource is MenuFlyoutItem menu)
            {
                if (menu.CommandParameter is MyFileItemModel)
                {
                    item = (MyFileItemModel)menu.CommandParameter;
                }
            }

            if (item is not null)
            {
                // 文件夹，执行进入文件夹命令
                if (item.FileType == "0")
                {
                    await viewModel.EnterFolderCommand.ExecuteAsync(item);
                }
                else if (item.FileType == "1")
                {
                    if (item.IsImage)
                    {
                        MyFileItemModel? selectedItem = null;
                        using var scope = App.CreateScope();
                        var vm = scope.Resolve<ViewImagesViewModel>();
                        ViewImagesWindow vw = new ViewImagesWindow(vm);
                        for (; vm.ImageFileItems.HasMoreItems;)
                        {
                            await vm.ImageFileItems.LoadMoreItemsAsync(100);
                            selectedItem = vm.SelectedImageItem = vm.ImageFileItems.FirstOrDefault(x => x.Id == item.Id);
                            if (selectedItem is not null)
                            {
                                break;
                            }
                        }
                        if (selectedItem is null)
                        {
                            selectedItem = vm.ImageFileItems.FirstOrDefault(x => x.Id == item.Id);
                        }
                        // 兜底：确保 ViewModel 的选中项与视图一致，否则上一张/下一张命令不可用
                        vm.SelectedImageItem = selectedItem;
                        vw.Show();
                        vw.SetSelectedItem(selectedItem);
                    }
                    else if (item.IsMedia)
                    {
                        using var scope=App.CreateScope();
                        var vm=scope.Resolve<ViewMediasViewModel>();
                        var vw=new ViewMediasWindow(vm);
                        vw.SetPlaylist(viewModel.FileItems,item);
                        vw.Show();
                        await vw.OpenVideoAsync(item);
                    }
                }
            }
        }

        private void chk_all_Checked(object sender, RoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            if (viewModel.ListVisibility == Visibility.Visible)
            {
                lv.SelectAll();
            }
            else
            {
                iv.SelectAll();
            }
        }

        private void chk_all_Unchecked(object sender, RoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            lv.SelectedItems.Clear();
            iv.SelectedItems.Clear();
        }

        private void chk_viewAll_Checked(object sender, RoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            viewModel.ListVisibility = Visibility.Collapsed;
            viewModel.ViewAllVisibility = Visibility.Visible;
            iv.SelectionChanged -= iv_SelectionChanged;
            iv.SelectedItems.Clear();
            foreach (var item in viewModel.SelectedFileItems)
            {
                iv.SelectedItems.Add(item);
            }
            iv.SelectionChanged += iv_SelectionChanged;
        }

        private void chk_list_Checked(object sender, RoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            viewModel.ViewAllVisibility = Visibility.Collapsed;
            viewModel.ListVisibility = Visibility.Visible;
            lv.SelectionChanged -= lv_SelectionChanged;
            lv.SelectedItems.Clear();
            foreach (var item in viewModel.SelectedFileItems)
            {
                lv.SelectedItems.Add(item);
            }
            lv.SelectionChanged += lv_SelectionChanged;
        }

        private void iv_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not GridView || viewModel is null|| viewModel.FileItems.Count == 0 || _user is null)
            {
                return;
            }
            Debug.WriteLine($"===>iv_SelectionChanged");
            if (e.RemovedItems is not null && e.RemovedItems.Count > 0)
            {
                foreach (var f in e.RemovedItems)
                {
                    try
                    {
                        viewModel.SelectedFileItems.Remove((MyFileItemModel)f);
                    }
                    catch { }
                }
            }
            if (e.AddedItems is not null && e.AddedItems.Count > 0)
            {
                foreach (var f in e.AddedItems)
                {
                    var _f = (MyFileItemModel)f;
                    try
                    {
                        if (viewModel.SelectedFileItems.Any(x => x.Id == _f.Id))
                        {
                            continue;
                        }
                        viewModel.SelectedFileItems.Add(_f);
                    }
                    catch { }
                }
            }
            viewModel.HasSelectedItems = viewModel.SelectedFileItems.Count > 0 && _user.IsLogin;
            if (viewModel.SelectedFileItems.Count == viewModel.FileItems.Count)
            {
                viewModel.IsCheckAll = viewModel.SelectedFileItems.Count == viewModel.FileItems.Count;
            }
            else if (viewModel.HasSelectedItems)
            {
                viewModel.IsCheckAll = null;
            }
            else
            {
                viewModel.IsCheckAll = false;
            }
        }

        private void lv_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ListView || viewModel is null|| viewModel.FileItems.Count == 0 || _user is null)
            {
                return;
            }
            Debug.WriteLine($"===>lv_SelectionChanged");
            if (e.RemovedItems is not null && e.RemovedItems.Count > 0)
            {
                foreach (var f in e.RemovedItems)
                {
                    try
                    {
                        viewModel.SelectedFileItems.Remove((MyFileItemModel)f);
                    }
                    catch { }
                }
            }
            if (e.AddedItems is not null && e.AddedItems.Count > 0)
            {
                foreach (var f in e.AddedItems)
                {
                    var _f = (MyFileItemModel)f;
                    try
                    {
                        if (viewModel.SelectedFileItems.Any(x => x.Id == _f.Id))
                        {
                            continue;
                        }
                        viewModel.SelectedFileItems.Add(_f);
                    }
                    catch { }
                }
            }
            viewModel.HasSelectedItems = viewModel.SelectedFileItems.Count > 0 && _user.IsLogin;
            if (viewModel.SelectedFileItems.Count == viewModel.FileItems.Count)
            {
                viewModel.IsCheckAll = viewModel.SelectedFileItems.Count == viewModel.FileItems.Count;
            }
            else if (viewModel.HasSelectedItems)
            {
                viewModel.IsCheckAll = null;
            }
            else
            {
                viewModel.IsCheckAll = false;
            }
        }

        private async void path_Click(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs e)
        {
            if (viewModel is null || viewModel.PathItems.Count == 1)
            {
                return;
            }
            if (e.Item is not SelectOptionItem item)
            {
                return;
            }
            if (item.Id == viewModel.PathItems.Last().Id)
            {
                return;
            }
            Debug.WriteLine($"===>Index:{e.Index}  Name:{item.DisplayName}");
            var count = viewModel.PathItems.Count;
            var rmCount = viewModel.PathItems.Count - 1 - e.Index;
            while (rmCount > 0)
            {
                viewModel.PathItems.Remove(viewModel.PathItems.Last());
                rmCount--;
            }
            await viewModel.RefreshFilesCommand.ExecuteAsync(null);
        }

        private void sort_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is not UIElement ui)
            {
                return;
            }
            var type = typeof(UIElement);
            var cursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
            type.InvokeMember("ProtectedCursor", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.SetProperty | BindingFlags.Instance, null, ui, new object[] { cursor });
        }

        private async void sort_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (viewModel is null)
            {
                return;
            }
            if (sender is not FrameworkElement grid)
            {
                return;
            }
            var type = grid.Tag as string;
            if (type.IsBlank())
            {
                return;
            }
            viewModel.SortNameUpVisibility = Visibility.Collapsed;
            viewModel.SortNameDownVisibility = Visibility.Collapsed;
            viewModel.SortSizeUpVisibility = Visibility.Collapsed;
            viewModel.SortSizeDownVisibility = Visibility.Collapsed;
            viewModel.SortFileTypeUpVisibility = Visibility.Collapsed;
            viewModel.SortFileTypeDownVisibility = Visibility.Collapsed;
            viewModel.SortCreateTimeUpVisibility = Visibility.Collapsed;
            viewModel.SortCreateTimeDownVisibility = Visibility.Collapsed;
            viewModel.SortUpdateTimeUpVisibility = Visibility.Collapsed;
            viewModel.SortUpdateTimeDownVisibility = Visibility.Collapsed;
            // 1：升序   0：降序
            switch (type)
            {
                case "name":
                    if (viewModel.SortField == "file_name")
                    {
                        if (viewModel.SortDirection == "1")
                        {
                            viewModel.SortDirection = "0";
                            viewModel.SortNameDownVisibility = Visibility.Visible;
                        }
                        else
                        {
                            viewModel.SortDirection = "1";
                            viewModel.SortNameUpVisibility = Visibility.Visible;
                        }
                    }
                    else
                    {
                        viewModel.SortDirection = "1";
                        viewModel.SortField = "file_name";
                        viewModel.SortNameUpVisibility = Visibility.Visible;
                    }
                    break;
                case "size":
                    if (viewModel.SortField == "file_size")
                    {
                        if (viewModel.SortDirection == "1")
                        {
                            viewModel.SortDirection = "0";
                            viewModel.SortSizeDownVisibility = Visibility.Visible;
                        }
                        else
                        {
                            viewModel.SortDirection = "1";
                            viewModel.SortSizeUpVisibility = Visibility.Visible;
                        }
                    }
                    else
                    {
                        viewModel.SortDirection = "1";
                        viewModel.SortField = "file_size";
                        viewModel.SortSizeUpVisibility = Visibility.Visible;
                    }
                    break;
                case "fileType":
                    if (viewModel.SortField == "file_type")
                    {
                        if (viewModel.SortDirection == "1")
                        {
                            viewModel.SortDirection = "0";
                            viewModel.SortFileTypeDownVisibility = Visibility.Visible;
                        }
                        else
                        {
                            viewModel.SortDirection = "1";
                            viewModel.SortFileTypeUpVisibility = Visibility.Visible;
                        }
                    }
                    else
                    {
                        viewModel.SortDirection = "1";
                        viewModel.SortField = "file_type";
                        viewModel.SortFileTypeUpVisibility = Visibility.Visible;
                    }
                    break;
                case "updateTime":
                    if (viewModel.SortField == "user_utime")
                    {
                        if (viewModel.SortDirection == "1")
                        {
                            viewModel.SortDirection = "0";
                            viewModel.SortUpdateTimeDownVisibility = Visibility.Visible;
                        }
                        else
                        {
                            viewModel.SortDirection = "1";
                            viewModel.SortUpdateTimeUpVisibility = Visibility.Visible;
                        }
                    }
                    else
                    {
                        viewModel.SortDirection = "1";
                        viewModel.SortField = "user_utime";
                        viewModel.SortUpdateTimeUpVisibility = Visibility.Visible;
                    }
                    break;
            }
            await viewModel.RefreshFilesCommand.ExecuteAsync(null);
        }

        private void item_menu_Opening(object sender, object e)
        {
            MenuFlyout? flyout = null;
            ContentControl? element = null;
            MyFileItemModel? file = null;
            if (sender is MenuFlyout)
            {
                flyout = sender as MenuFlyout;
            }
            if (flyout is not null && flyout.Target is ContentControl)
            {
                element = flyout?.Target as ContentControl;
            }
            if (flyout is null || element is null)
            {
                return;
            }
            if (element is not null && element.Content is MyFileItemModel)
            {
                file = element.Content as MyFileItemModel;
                if (lv.SelectedItems.Count <= 1)
                {
                    lv.SelectedItems.Clear();
                    lv.SelectedItems.Add(element.Content);
                }
                if (iv.SelectedItems.Count <= 1)
                {
                    iv.SelectedItems.Clear();
                    iv.SelectedItems.Add(element.Content);
                }
            }
            if (file is null)
            {
                return;
            }
            foreach (var menu in flyout.Items)
            {
                if (menu is MenuFlyoutItem item)
                {
                    item.Visibility = Visibility.Visible;
                    if (viewModel?.IsListView == true && lv.SelectedItems.Count > 1)
                    {
                        if ((item.Tag as string) == "detail")
                        {
                            item.Visibility = Visibility.Collapsed;
                        }
                    }
                    if (viewModel?.IsViewAllView == true && iv.SelectedItems.Count > 1)
                    {
                        if ((item.Tag as string) == "detail")
                        {
                            item.Visibility = Visibility.Collapsed;
                        }
                    }
                    if (file.FileType == "1")
                    {
                        if ((item.Tag as string) == "open")
                        {
                            if (!file.IsImage)
                            {
                                item.Visibility = Visibility.Collapsed;
                            }
                        }
                    }
                    item.CommandParameter = element?.Content;
                }
            }
        }

        internal void UpdatePathBar(List<SelectOptionItem> paths)
        {
            path_bar.ItemsSource = paths;
        }

        internal void SelectedItemAndScrollIntoView(int index, MyFileItemModel item)
        {
            if (index < 0 || item is null || viewModel is null)
            {
                return;
            }
            if (viewModel.ListVisibility == Visibility.Visible)
            {
                lv.SelectedItem = item;
                lv.ScrollIntoView(item);
            }
            else if (viewModel.ViewAllVisibility == Visibility.Visible)
            {
                iv.SelectedItem = item;
                iv.ScrollIntoView(item);
            }
        }

        /// <summary>
        /// 当前视图里实际选中的最后一项（多选时取最后加入选区的那一项），供全局 F2 使用；
        /// 视图没有选中项时返回 null，避免使用切换页面后 ViewModel 中的残留选中状态。
        /// </summary>
        internal MyFileItemModel? GetLastSelectedItem()
        {
            if (viewModel is null || viewModel.SelectedFileItems.Count == 0)
            {
                return null;
            }
            var item = viewModel.SelectedFileItems[^1];
            var view = viewModel.ListVisibility == Visibility.Visible ? (ListViewBase)lv : iv;
            return view.SelectedItems.Contains(item) ? item : null;
        }

        private async void lv_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint((UIElement)sender);
            if (viewModel is null)
            {
                return;
            }
            if (point.Properties.IsXButton1Pressed)
            {
                await viewModel.ParentDirectoryCommand.ExecuteAsync(null);
            }
        }

        private void FilesGrid_DragOver(object sender, DragEventArgs e)
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "上传文件或文件夹";
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
            }
        }

        private void FilesGrid_DragEnter(object sender, DragEventArgs e)
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                dragDropOverlay.Visibility = Visibility.Visible;
            }
        }

        private void FilesGrid_DragLeave(object sender, DragEventArgs e)
        {
            dragDropOverlay.Visibility = Visibility.Collapsed;
        }

        private async void FilesGrid_Drop(object sender, DragEventArgs e)
        {
            dragDropOverlay.Visibility = Visibility.Collapsed;
            if (viewModel is null || !e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            var items = await e.DataView.GetStorageItemsAsync();
            var filePaths = items.OfType<StorageFile>().Select(file => file.Path).ToList();
            var folderPaths = items.OfType<StorageFolder>().Select(folder => folder.Path).ToList();
            if (filePaths.Count > 0 || folderPaths.Count > 0)
            {
                await viewModel.UploadLocalItems(filePaths, folderPaths);
            }
        }

        /// <summary>
        /// 缩略图/视频封面：容器被实现（或复用）时检查是否在可视区，只有进入可视区才加载网络图片；
        /// 图标（FontIcon）不参与这里
        /// </summary>
        private void ThumbImage_Loaded(object sender, RoutedEventArgs e)
        {
            ScheduleImageLoad(sender as FrameworkElement);
        }

        private void ThumbImage_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            LoadImageIfVisible(sender);
        }

        private void ThumbImage_EffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
        {
            LoadImageIfVisible(sender);
        }

        private static void ScheduleImageLoad(FrameworkElement? element)
        {
            if (element is null)
            {
                return;
            }
            // Loaded 时布局可能还没完成，延后一轮再判断可视区
            App.DispatcherQueue?.TryEnqueue(() => LoadImageIfVisible(element));
        }

        /// <summary>
        /// 只有缩略图/视频封面与所在滚动视口相交时才设置网络图片源；图标（FontIcon）不参与这里
        /// </summary>
        private static void LoadImageIfVisible(FrameworkElement element)
        {
            if (element is not Image image || element.Visibility != Visibility.Visible)
            {
                return;
            }
            // XAML 里用 AutomationId 区分图片缩略图和视频封面
            bool isVideo = AutomationProperties.GetAutomationId(element) == "video";
            if ((element.DataContext as MyFileItemModel ?? image.Tag as MyFileItemModel) is not { } item)
            {
                return;
            }
            var source = isVideo ? item.VideoImg : item.ThumbImg;
            if (source is null || ReferenceEquals(image.Source, source))
            {
                return;
            }
            if (!IsInScrollViewport(image))
            {
                return;
            }
            image.Source = source;
        }

        /// <summary>
        /// 判断元素是否与所在 ScrollViewer 的视口相交；找不到 ScrollViewer 时按可见处理，避免一直空白
        /// </summary>
        private static bool IsInScrollViewport(FrameworkElement element)
        {
            var scrollViewer = FindParentScrollViewer(element);
            if (scrollViewer is null)
            {
                return true;
            }
            var origin = element.TransformToVisual(scrollViewer).TransformPoint(new Windows.Foundation.Point(0, 0));
            double width = element.ActualWidth;
            double height = element.ActualHeight;
            return origin.X + width > 0
                && origin.X < scrollViewer.ViewportWidth
                && origin.Y + height > 0
                && origin.Y < scrollViewer.ViewportHeight;
        }

        private static ScrollViewer? FindParentScrollViewer(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is ScrollViewer scrollViewer)
                {
                    return scrollViewer;
                }
                element = VisualTreeHelper.GetParent(element);
            }
            return null;
        }

        /// <summary>
        /// 滚动时统一补检查一次：布局延迟会让一部分可见缩略图在 Loaded/EffectiveViewportChanged 时被判定为不可见，
        /// 这里在滚动过程中按实际位置把它们补上，避免可见区域一直空白
        /// </summary>
        private async void FilesScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if(!e.IsIntermediate&&sender is ScrollViewer scroll)await TryLoadAtBottomAsync(scroll,false);
            var now = DateTime.UtcNow;
            if (now - _lastVisibleImageCheck < VisibleImageCheckInterval)
            {
                return;
            }
            _lastVisibleImageCheck = now;
            LoadVisibleImages(iv);
            LoadVisibleImages(lv);
        }

        private static void LoadVisibleImages(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Image image)
                {
                    LoadImageIfVisible(image);
                    continue;
                }
                LoadVisibleImages(child);
            }
        }

        private void HookFilesScrollViewer(DependencyObject root)
        {
            var scrollViewer = FindDescendantScrollViewer(root);
            if (scrollViewer is null || !_hookedScrollViewers.Add(scrollViewer))
            {
                return;
            }
            scrollViewer.ViewChanged += FilesScrollViewer_ViewChanged;
            scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(FilesScrollViewer_Wheel),true);
        }

        private void FilesList_Loaded(object sender,RoutedEventArgs e){if(sender is DependencyObject root)HookFilesScrollViewer(root);}
        private async void FilesScrollViewer_Wheel(object sender,PointerRoutedEventArgs e)
        {
            if(sender is ScrollViewer scroll&&e.GetCurrentPoint(scroll).Properties.MouseWheelDelta<0)await TryLoadAtBottomAsync(scroll,true);
        }
        private async Task TryLoadAtBottomAsync(ScrollViewer scroll,bool explicitScroll)
        {
            if(viewModel is null||_user?.IsLogin!=true||_scrollLoading||scroll.ActualHeight<=0)return;
            var active=viewModel.IsListView?(DependencyObject)lv:iv;
            if(!ReferenceEquals(scroll,FindDescendantScrollViewer(active)))return;
            if(scroll.ScrollableHeight-scroll.VerticalOffset>Math.Max(100,scroll.ViewportHeight*0.35))return;
            var source=viewModel.FileItems;
            if(!source.CanLoadMore||source.NeedsManualRetry&&!explicitScroll)return;
            var now=Environment.TickCount64;
            if(ReferenceEquals(source,_scrollSource)&&(_lastScrollRaw==source.RawCount&&!explicitScroll||now-_lastScrollLoad<450))return;
            _scrollSource=source;_lastScrollRaw=source.RawCount;_lastScrollLoad=now;_scrollLoading=true;
            try{if(source.NeedsManualRetry)await source.LoadManualAsync();else await source.LoadAutoAsync();}
            finally{_scrollLoading=false;}
        }
        private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer scrollViewer)
                {
                    return scrollViewer;
                }
                var found = FindDescendantScrollViewer(child);
                if (found is not null)
                {
                    return found;
                }
            }
            return null;
        }

    }
}
