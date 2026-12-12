using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Animations;
using LiteDB;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tanovo.ExtensionMethods;
using Win115.Dtos;
using Win115.Entities;
using Win115.Helpers;
using Win115.Models;
using Win115.Properties;
using Win115.Services;
using Win115.ViewModels;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Foundation;
using WinRT.Interop;
using JsonSerializer = System.Text.Json.JsonSerializer;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Win115.Views
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class ViewMediasWindow : Window
    {
        private ViewMediasViewModel _viewModel;
        private UserInfoModel? _user;
        private readonly SystemInfoModel _system;
        private bool _isClosed;
        private double _speed=1;
        private bool _autoNext=true,_suppressPlaylistSelection,_controlsLocked,_gesturesEnabled=true;
        private bool _resumeAfterOpen=true;
        private TimeSpan? _loopA,_loopB;
        private List<OpenVideoPlayDTO.VideoUrlItemDTO> _qualities=new();
        private OriginalVideoStream? _originalStream;
        private bool _preferOriginal,_playingOriginal;
        private OpenVideoPlayDTO.VideoUrlItemDTO? _activeQuality;
        private static bool IsOriginal(OpenVideoPlayDTO.VideoUrlItemDTO q)=>(q.DefinitionN??q.Definition)==100;
        private static OpenVideoPlayDTO.VideoUrlItemDTO OriginalOption()=>new(){Definition=100,DefinitionN=100,Title="原画（原文件）"};
        private List<MyFileItemModel> _playlist=new();
        private readonly ObservableCollection<MyFileItemModel> _visiblePlaylist=new();
        private FilteredFileCollection? _playlistSource;
        private ScrollViewer? _playlistScroll;
        private bool _playlistLoading,_playlistShuffled;
        private string _playlistAccount="";
        private long _lastPlaylistLoad;
        private readonly DispatcherTimer _holdTimer=new(){Interval=TimeSpan.FromMilliseconds(450)};
        private bool _holding,_pointerDown,_dragged;
        private Point _gestureStart;
        private TimeSpan _gesturePosition;
        private double _gestureVolume;
        private uint _gesturePointer;
        private bool _qualityChanging;
        private int _selectionVersion;
        private double _gestureBrightness;
        private CancellationTokenSource? _loadCts;
        private double _volume = VideoSettings.DefaultVolumePercent / 100.0;
        private bool _suppressVolumeChange;
        private bool _volumeSettingDirty;
        private bool _suppressProgressChange;
        private bool _isUserSeeking;
        private bool _progressTrackingEnabled;
        private int _playbackSessionId;
        private long _pendingSeekSeconds;
        private long _lastProgressUiTick;
        private TimeSpan _duration = TimeSpan.Zero;
        private MediaPlayer? _hookedPlayer;
        private readonly AppWindow _appWindow;
        private AppWindowPresenterKind _restorePresenterKind = AppWindowPresenterKind.Overlapped;
        private bool _restoreMaximized;
        private readonly DispatcherTimer _controlsIdleTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
        private readonly DispatcherTimer _singleTapTimer=new(){Interval=TimeSpan.FromMilliseconds(320)};
        private bool _pointerOverControls,_minimalWindowControls;
        private int _openControlMenus;
        private bool UsesOverlayControls=>IsFullScreen||_appWindow.Presenter.Kind==AppWindowPresenterKind.CompactOverlay||_minimalWindowControls;

        /// <summary>
        /// 每 1 分钟上报一次当前视频的播放进度
        /// </summary>
        private readonly DispatcherTimer _progressReportTimer = new() { Interval = TimeSpan.FromSeconds(15) };

        /// <summary>
        /// 当前正在播放的视频提取码，用于上报播放进度
        /// </summary>
        private string? _currentPickCode;
        private string _progressAccount="";
        private long _lastCloudProgressTick;

        /// <summary>
        /// 上一次上报的播放位置，避免重复上报相同进度
        /// </summary>
        private long _lastReportedSeconds = -1;

        /// <summary>
        /// 当前视频是否已上报过“播放完毕”
        /// </summary>
        private bool _watchEndReported;

        /// <summary>
        /// 距离结尾不足该秒数的进度视为已播放完毕，再次打开时从头播放
        /// </summary>
        private const long ResumeFinishedThresholdSeconds = 5;

        /// <summary>
        /// 字幕抽屉中的可选项（包含“不使用字幕”）
        /// </summary>
        private readonly ObservableCollection<SubtitleOptionModel> _subtitleOptions = new()
        {
            SubtitleOptionModel.CreateNoneOption()
        };

        private static readonly HttpClient _subtitleHttpClient = CreateSubtitleHttpClient();

        private CancellationTokenSource? _subtitleCts;
        private SubtitleDocument? _subtitleDocument;
        private string? _currentSubtitleText;
        private int _subtitleSessionId;
        private bool _suppressSubtitleSelection;
        private bool _isAutoSelectingSubtitle;
        private bool _userSelectedSubtitle;
        private bool _isSubtitleListLoading;
        private bool _isSubtitleFileLoading;
        private bool _isSubtitleListPopulated;
        private bool _isSubtitleDrawerOpen;
        private bool _subtitleAtTop;
        private bool _hasVideoContentRect;
        private double _videoContentLeft;
        private double _videoContentTop;
        private double _videoContentWidth;
        private double _videoContentHeight;
        private DateTime _suppressControlsShowUntil;

        /// <summary>
        /// 是否正在从窗口模式切入全屏；用于忽略切换过程中杂散的 Presenter 变化事件
        /// </summary>
        private bool _enteringFullScreen;

        /// <summary>
        /// 当前窗口是否处于全屏演示模式
        /// </summary>
        private bool IsFullScreen => _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

        public ViewMediasWindow(ViewMediasViewModel viewModel)
        {
            _user = App.Resolve<UserInfoModel>();
            _system = App.Resolve<SystemInfoModel>();
            _viewModel = viewModel;
            ExtendsContentIntoTitleBar = true;

            // 初始化阶段滑块默认值可能触发 ValueChanged，先屏蔽，避免覆盖已保存的音量
            _suppressVolumeChange = true;
            try
            {
                InitializeComponent();
            }
            finally
            {
                _suppressVolumeChange = false;
            }

            lvSubtitles.ItemsSource = _subtitleOptions;
            _holdTimer.Tick+=HoldTimer_Tick;

            // 音量是应用级设置，打开任何视频都沿用上次调整的值
            _volume = Math.Clamp(
                _system.VideoVolume,
                VideoSettings.MinVolumePercent,
                VideoSettings.MaxVolumePercent) / 100.0;
            UpdateVolumeUi(_volume * 100);

            this.SetTitleBar(titleBar);
            Closed += ViewMediasWindow_Closed;
            rootGrid.Loaded += RootGrid_Loaded;
            rootGrid.SizeChanged += RootGrid_SizeChanged;
            sc.SizeChanged += Sc_SizeChanged;
            rootGrid.PointerMoved += RootGrid_PointerActivity;
            _singleTapTimer.Tick+=SingleTapTimer_Tick;
            playbackControls.SizeChanged+=PlaybackControls_SizeChanged;
            RegisterControlsMenu(qualityMenu);
            RegisterControlsMenu(speedButton.Flyout);
            RegisterControlsMenu(playerOptionsButton.Flyout);
            playbackControls.PointerEntered += PlaybackControls_PointerEntered;
            playbackControls.PointerExited += PlaybackControls_PointerExited;
            _controlsIdleTimer.Tick += ControlsIdleTimer_Tick;
            _progressReportTimer.Tick += ProgressReportTimer_Tick;
            sliderProgress.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(sliderProgress_PointerPressed), true);
            sliderProgress.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(sliderProgress_PointerReleased), true);
            sliderProgress.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(sliderProgress_PointerCaptureLost), true);

            var hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(true, false);
            }
            _appWindow.SetIcon("Assets/favicon.ico");
            _appWindow.Changed += AppWindow_Changed;
        }

        private async void lv_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if(_suppressPlaylistSelection||_isClosed||lv.SelectedItem is not MyFileItemModel item)return;
            if(ReferenceEquals(item,_viewModel.SelectedMediaItem)&&(_viewModel.IsMediaLoading||_currentPickCode!=null))return;
            await StartPlaybackAsync(item);
        }

        // Playback must not depend on ListView selection notifications or XAML load timing.
        private async Task StartPlaybackAsync(MyFileItemModel item)
        {
            if(_isClosed)return;
            var selectionVersion=++_selectionVersion;
            DiagnosticJournal.Record("player_select","player",code:string.IsNullOrWhiteSpace(item.PickCode)?0:1);
            try {
            FinishGesture();_loopA=null;_loopB=null;_qualities.Clear();qualityMenu.Items.Clear();qualityButton.Content="画质";
            _resumeAfterOpen=true;_playingOriginal=false;_activeQuality=null;
            // 切换视频前先记录上一个视频的播放进度
            ReportPlaybackProgress();
            StopProgressReportTimer();

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            StopAndReleasePlayback();
            ResetSubtitleState();
            int subtitleVersion = _subtitleSessionId;

            _viewModel.IsMediaLoading = true;
            _viewModel.SelectedMediaItem = item;

            _currentPickCode = null;
            _lastReportedSeconds = -1;
            _watchEndReported = false;

            if (item.PickCode.IsBlank())
            {
                DiagnosticJournal.Record("player_load_error","player","warning",code:1);
                App.DispatcherQueue?.TryEnqueue(async () =>
                {
                    await ShowMessageBar("数据异常！", "错误", InfoBarSeverity.Error);
                });
                _viewModel.IsMediaLoading = false;
                return;
            }

            _currentPickCode = item.PickCode;
            _progressAccount=_user?.UserId??"";
            _lastCloudProgressTick=0;
            item.RestoreWatchProgress(_progressAccount);

            // 字幕与播放地址并行加载，视频起播后字幕会立即生效
            _ = LoadSubtitleTracksAsync(item.PickCode!, subtitleVersion, token);

            string? videoUrl = null;
            _qualities.Add(OriginalOption());
            PopulateQualityMenu(null);

            // 播放进度与播放地址并行请求，避免读取进度拖慢起播
            Task<long> progressTask=PlaybackProgressStore.ResumeAsync(_progressAccount,item.PickCode!,item.PlayLong??0,token);

            // 获取播放地址
            RestResponse? resPlay = null;
            var reqPlay = new RestRequest(ApiResource.OpenVideoPlay);
            reqPlay.AddQueryParameter("pick_code", item.PickCode);
            DiagnosticJournal.Record("player_request","video");
            resPlay = await App.ProApiClient.GetAsync(reqPlay,token);
            if (IsPlaybackSessionInvalid(token))
            {
                return;
            }
            ProResponseDTO<OpenVideoPlayDTO>? dtoPlay=null;
            if(resPlay.IsSuccessful&&!resPlay.Content.IsBlank())
            {
                try{dtoPlay=JsonSerializer.Deserialize<ProResponseDTO<OpenVideoPlayDTO>>(resPlay.Content);}
                catch(Exception ex){DiagnosticJournal.Record("player_load_error","video","warning",exception:ex);}
            }
            else DiagnosticJournal.Record("player_load_error","video","warning",code:(int)resPlay.StatusCode);
            if(dtoPlay?.State!=true)DiagnosticJournal.Record("player_load_error","video","warning",code:dtoPlay?.Code);
            _qualities=new(){OriginalOption()};
            if(dtoPlay?.State==true&&dtoPlay.Data?.VideoUrl is not null)
                _qualities.AddRange(dtoPlay.Data.VideoUrl.Where(v=>!IsOriginal(v)&&!string.IsNullOrWhiteSpace(v.Url)).OrderByDescending(v=>v.DefinitionN??v.Definition??0));
            DiagnosticJournal.Record("player_sources","video",count:_qualities.Count-1);
            var video=_preferOriginal||_qualities.Count==1?_qualities[0]:_qualities[1];
            PopulateQualityMenu(video);
            DiagnosticJournal.Record("player_quality","player",code:video.DefinitionN??video.Definition);
            OriginalVideoStream? original=null;
            if(IsOriginal(video))
            {
                try{original=await OriginalVideoStream.OpenAsync(item.PickCode!,_progressAccount,GetVideoExtension(item),token);}
                catch(OperationCanceledException){return;}
                catch(Exception ex)
                {
                    DiagnosticJournal.Record("player_original_error","video","warning",exception:ex);
                    if(_qualities.Count>1)
                    {
                        video=_qualities[1];PopulateQualityMenu(video);
                        await ShowMessageBar("原画地址获取失败，已切换至可用转码画质。","播放",InfoBarSeverity.Warning);
                    }
                    else
                    {
                        await ShowMessageBar("原画地址获取失败，且暂无转码画质，请稍后重试。","播放",InfoBarSeverity.Error);
                        return;
                    }
                }
            }
            if(IsPlaybackSessionInvalid(token)){original?.Dispose();return;}
            _originalStream=original;
            _playingOriginal=original is not null;
            _activeQuality=video;
            videoUrl=original?.LocalUri.AbsoluteUri??video.Url;
            if(string.IsNullOrWhiteSpace(videoUrl))return;

            // 读取上次播放位置；读取失败时按 0 处理，不影响正常起播
            long playTimeSeconds=item.WatchProgress?.Completed==true?0:item.WatchProgress?.Seconds??0;
            try{playTimeSeconds=await progressTask.WaitAsync(TimeSpan.FromSeconds(2),token);}
            catch(TimeoutException){DiagnosticJournal.Record("player_history_timeout","video","warning");}
            catch(OperationCanceledException){return;}
            catch(Exception ex){DiagnosticJournal.Record("player_progress_error","video","warning",exception:ex);}
            if (IsPlaybackSessionInvalid(token))
            {
                return;
            }

            ResetProgressUi();

            long playLongSeconds = 0;
            if (double.TryParse(dtoPlay?.Data?.PlayLong, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedPlayLong) && parsedPlayLong > 0)
            {
                playLongSeconds = (long)parsedPlayLong;
                ApplyDuration(TimeSpan.FromSeconds(parsedPlayLong));
            }

            // 已播放到结尾的视频不再续播，否则打开后会立即结束
            if (playTimeSeconds > 0 && playLongSeconds > 0 && playTimeSeconds >= playLongSeconds - ResumeFinishedThresholdSeconds)
            {
                playTimeSeconds = 0;
            }

            item.RestoreWatchProgress(_progressAccount);
            _pendingSeekSeconds = playTimeSeconds;
            if (_pendingSeekSeconds > 0)
            {
                UpdateProgressUi(TimeSpan.FromSeconds(_pendingSeekSeconds), _duration);
                await ShowMessageBar(
                    $"已从上次播放位置 {FormatPlaybackTime(TimeSpan.FromSeconds(_pendingSeekSeconds), _duration)} 继续播放",
                    "播放进度",
                    InfoBarSeverity.Informational,
                    showClose: false,
                    autoClose: TimeSpan.FromSeconds(4));
            }
            if(IsPlaybackSessionInvalid(token))return;
            EnsurePlaybackEvents();
            sc.AutoPlay=true;
            DiagnosticJournal.Record("player_source_attach","player");
            sc.Source = MediaSource.CreateFromUri(new Uri(videoUrl));
            ApplyVolume();
            _viewModel.IsMediaLoading = false;
            _viewModel.UpdateUI(true);
            }catch(OperationCanceledException){}catch(Exception ex){DiagnosticJournal.Record("player_load_error","player","error",exception:ex);if(!_isClosed&&selectionVersion==_selectionVersion)await ShowMessageBar("视频加载失败，请重试。","播放",InfoBarSeverity.Error);}
            finally{if(!_isClosed&&selectionVersion==_selectionVersion)_viewModel.IsMediaLoading=false;}
        }

        internal async Task OpenVideoAsync(MyFileItemModel selectedItem)
        {
            if(_isClosed)return;
            // Resolve by stable file identity, never by object reference or a transient Items index.
            var item=_playlist.FirstOrDefault(f=>!string.IsNullOrEmpty(selectedItem.Id)&&f.Id==selectedItem.Id)??selectedItem;
            if(string.IsNullOrWhiteSpace(item.PickCode)&&!string.IsNullOrWhiteSpace(selectedItem.PickCode))item=selectedItem;
            _suppressPlaylistSelection=true;
            try
            {
                if(!lv.Items.Contains(item)){if(!_playlist.Contains(item))_playlist.Insert(0,item);_visiblePlaylist.Insert(0,item);}
                lv.SelectedItem=item;
                DiagnosticJournal.Record("player_initial_selection","player",code:lv.SelectedItem is null?0:1,count:lv.Items.Count);
                if(lv.SelectedItem!=null)lv.ScrollIntoView(item);
            }
            catch(Exception ex){DiagnosticJournal.Record("player_initial_selection","player","warning",exception:ex);}
            finally{_suppressPlaylistSelection=false;}
            await StartPlaybackAsync(item);
        }
        internal async void SetSelectedItem(MyFileItemModel? selectedItem)
        {
            if(selectedItem is null){_viewModel.IsMediaLoading=false;return;}
            await OpenVideoAsync(selectedItem);
        }

        private void RootGrid_Loaded(object sender, RoutedEventArgs e)
        {
            rootGrid.Focus(FocusState.Programmatic);
            ApplyControlsLayout();
            UpdateControlColumns(playerLayout.ActualWidth);
            ResetControlsIdleTimer();
            UpdateVideoContentRect();
        }

        private void btn_max_Click(object sender, RoutedEventArgs e)
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                if (presenter.State != OverlappedPresenterState.Maximized)
                {
                    presenter.Maximize();
                }
                else
                {
                    presenter.Restore();
                }
            }
        }

        private void btn_close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void ViewMediasWindow_Closed(object sender, WindowEventArgs args)
        {
            DiagnosticJournal.Record("player_close","player");
            // 关闭窗口时记录一次播放进度；必须在释放播放器之前读取当前位置
            ReportPlaybackProgress();
            StopProgressReportTimer();
            SaveVolumeSetting();

            _isClosed = true;
            _playlistSource?.Cancel();
            if(_playlistScroll is not null){_playlistScroll.ViewChanged-=PlaylistScroll_ViewChanged;_playlistScroll.RemoveHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(PlaylistScroll_Wheel));}
            _holdTimer.Stop();_holdTimer.Tick-=HoldTimer_Tick;
            _appWindow.Changed -= AppWindow_Changed;
            rootGrid.Loaded -= RootGrid_Loaded;
            rootGrid.SizeChanged -= RootGrid_SizeChanged;
            sc.SizeChanged -= Sc_SizeChanged;
            rootGrid.PointerMoved -= RootGrid_PointerActivity;
            _singleTapTimer.Stop();_singleTapTimer.Tick-=SingleTapTimer_Tick;
            playbackControls.SizeChanged-=PlaybackControls_SizeChanged;
            playbackControls.PointerEntered -= PlaybackControls_PointerEntered;
            playbackControls.PointerExited -= PlaybackControls_PointerExited;
            _controlsIdleTimer.Stop();
            _controlsIdleTimer.Tick -= ControlsIdleTimer_Tick;
            _progressReportTimer.Tick -= ProgressReportTimer_Tick;
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            _subtitleCts?.Cancel();
            _subtitleCts?.Dispose();
            _subtitleCts = null;
            StopAndReleasePlayback();
        }

        private bool IsPlaybackSessionInvalid(CancellationToken token)
        {
            return _isClosed || token.IsCancellationRequested;
        }

        private void StopAndReleasePlayback()
        {
            try
            {
                DetachPlaybackEvents();
                MediaPlayer? player = sc.MediaPlayer;
                if (player is not null)
                {
                    player.Pause();
                    player.Source = null;
                }
                sc.Source = null;
                sc.SetMediaPlayer(null);
                player?.Dispose();
            }
            catch
            {
            }
            _originalStream?.Dispose();_originalStream=null;_playingOriginal=false;
            _subtitleDocument = null;
            HideSubtitleText();
            ResetProgressUi();
            _currentPickCode = null;
            _lastReportedSeconds = -1;
            _watchEndReported = false;
            _viewModel.UpdateUI(false);
        }

        private void btn_list_Click(object sender, RoutedEventArgs e)
        {
            sv.IsPaneOpen = !sv.IsPaneOpen;
            if (sv.IsPaneOpen)
            {
                SetSubtitleDrawerOpen(false);
                DispatcherQueue.TryEnqueue(()=>{HookPlaylistScroll();UpdatePlaylistStatus();if(_playlistScroll is not null)_=TryPlaylistBottomAsync(_playlistScroll,false);});
            }
        }

        private void btn_subtitle_Click(object sender, RoutedEventArgs e)
        {
            SetSubtitleDrawerOpen(!_isSubtitleDrawerOpen);
        }

        private void btn_close_subtitles_Click(object sender, RoutedEventArgs e)
        {
            SetSubtitleDrawerOpen(false);
        }

        /// <summary>
        /// 显示/隐藏右侧字幕抽屉；打开时收起播放列表抽屉
        /// </summary>
        private void SetSubtitleDrawerOpen(bool open)
        {
            if (_isSubtitleDrawerOpen == open)
            {
                return;
            }

            _isSubtitleDrawerOpen = open;
            if (open)
            {
                if (sv.IsPaneOpen)
                {
                    sv.IsPaneOpen = false;
                }

                subtitleDrawer.Visibility = Visibility.Visible;
                ShowPlaybackControls();
                ResetControlsIdleTimer();
            }
            else
            {
                subtitleDrawer.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 获取当前视频的字幕列表，自动载入接口返回的默认字幕
        /// </summary>
        private async Task LoadSubtitleTracksAsync(string pickCode, int version, CancellationToken token)
        {
            DiagnosticJournal.Record("player_subtitle","subtitle",code:1);
            RunOnUiThread(() =>
            {
                if (version != _subtitleSessionId)
                {
                    return;
                }

                _isSubtitleListLoading = true;
                UpdateSubtitleBusyUi();
            });

            try
            {
                var req = new RestRequest(ApiResource.OpenVideoSubtitle);
                req.AddQueryParameter("pick_code", pickCode);
                var res = await App.ProApiClient.GetAsync(req);
                if (version != _subtitleSessionId || IsPlaybackSessionInvalid(token))
                {
                    return;
                }

                if (!res.IsSuccessful || string.IsNullOrWhiteSpace(res.Content))
                {
                    await LogHelper.Error($"获取视频字幕列表失败：{res.StatusCode} {res.ErrorMessage}");
                    return;
                }

                using JsonDocument document = JsonDocument.Parse(res.Content);
                JsonElement root = document.RootElement;
                bool state = root.TryGetProperty("state", out JsonElement stateElement)
                    && stateElement.ValueKind == JsonValueKind.True;
                if (!state)
                {
                    string code = root.TryGetProperty("code", out JsonElement codeElement) ? codeElement.ToString() : string.Empty;
                    string message = root.TryGetProperty("message", out JsonElement messageElement) ? messageElement.ToString() : string.Empty;
                    await LogHelper.Error($"获取视频字幕列表失败：{code} {message}");
                    return;
                }

                OpenVideoSubtitleDTO? data = null;
                if (root.TryGetProperty("data", out JsonElement dataElement) && dataElement.ValueKind == JsonValueKind.Object)
                {
                    data = dataElement.Deserialize<OpenVideoSubtitleDTO>();
                }

                RunOnUiThread(() => PopulateSubtitleOptions(data, version));
            }
            catch (Exception ex)
            {
                await LogHelper.Error(ex);
            }
            finally
            {
                RunOnUiThread(() =>
                {
                    if (version == _subtitleSessionId)
                    {
                        _isSubtitleListLoading = false;
                        if (!_isSubtitleListPopulated)
                        {
                            txtSubtitleHint.Text = "字幕列表获取失败，请稍后重试";
                            txtSubtitleHint.Visibility = Visibility.Visible;
                        }
                        UpdateSubtitleBusyUi();
                    }
                });
            }
        }

        /// <summary>
        /// 填充字幕抽屉；接口有默认字幕时自动选中并立即加载
        /// </summary>
        private void PopulateSubtitleOptions(OpenVideoSubtitleDTO? data, int version)
        {
            if (version != _subtitleSessionId || _isClosed)
            {
                return;
            }

            SubtitleOptionModel? autoOption = null;
            _isSubtitleListPopulated = true;
            _suppressSubtitleSelection = true;
            try
            {
                _subtitleOptions.Clear();
                _subtitleOptions.Add(SubtitleOptionModel.CreateNoneOption());

                HashSet<string> seen = new(StringComparer.Ordinal);
                foreach (OpenVideoSubtitleItemDTO track in data?.List ?? Enumerable.Empty<OpenVideoSubtitleItemDTO>())
                {
                    // 过滤没有地址、也没有任何名称/类型信息的占位项
                    if (track is null
                        || string.IsNullOrWhiteSpace(track.Url)
                        || (string.IsNullOrWhiteSpace(track.Title)
                            && string.IsNullOrWhiteSpace(track.FileName)
                            && string.IsNullOrWhiteSpace(track.Type)))
                    {
                        continue;
                    }

                    string key = !string.IsNullOrWhiteSpace(track.Sid) ? track.Sid! : track.Url!;
                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    _subtitleOptions.Add(SubtitleOptionModel.FromItem(track));
                }

                OpenVideoSubtitleItemDTO? autoload = data?.Autoload;
                if (autoload is not null && !string.IsNullOrWhiteSpace(autoload.Url))
                {
                    autoOption = _subtitleOptions.Skip(1).FirstOrDefault(o => IsSameSubtitle(o.Item, autoload));
                    if (autoOption is null)
                    {
                        autoOption = SubtitleOptionModel.FromItem(autoload);
                        _subtitleOptions.Insert(1, autoOption);
                    }
                }

                // 接口未给出默认字幕时，优先自动载入视频自带的内嵌/内置字幕
                autoOption ??= _subtitleOptions.Skip(1).FirstOrDefault(o =>
                    o.Item?.UserSub == 1
                    || o.Item?.IsCaptionMap == 1
                    || !string.IsNullOrWhiteSpace(o.Item?.Key));

                txtSubtitleHint.Text = "未检测到可用字幕，视频可能未附带字幕";
                txtSubtitleHint.Visibility = _subtitleOptions.Count <= 1 ? Visibility.Visible : Visibility.Collapsed;
                lvSubtitles.SelectedIndex = 0;
            }
            finally
            {
                _suppressSubtitleSelection = false;
            }

            if (autoOption is not null && !_userSelectedSubtitle)
            {
                _isAutoSelectingSubtitle = true;
                try
                {
                    lvSubtitles.SelectedItem = autoOption;
                }
                finally
                {
                    _isAutoSelectingSubtitle = false;
                }
            }
            else
            {
                MarkActiveSubtitle(_subtitleOptions.FirstOrDefault());
            }
        }

        private static bool IsSameSubtitle(OpenVideoSubtitleItemDTO? left, OpenVideoSubtitleItemDTO right)
        {
            if (left is null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(left.Sid) && !string.IsNullOrWhiteSpace(right.Sid))
            {
                return string.Equals(left.Sid, right.Sid, StringComparison.Ordinal);
            }

            if (!string.IsNullOrWhiteSpace(left.Url) && !string.IsNullOrWhiteSpace(right.Url))
            {
                return string.Equals(left.Url, right.Url, StringComparison.Ordinal);
            }

            return false;
        }

        private async void lvSubtitles_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSubtitleSelection)
            {
                return;
            }

            if (lvSubtitles.SelectedItem is not SubtitleOptionModel option)
            {
                return;
            }

            if (!_isAutoSelectingSubtitle)
            {
                _userSelectedSubtitle = true;
            }

            if (option.IsNone || option.Item is null || string.IsNullOrWhiteSpace(option.Item.Url))
            {
                DisableSubtitle(option);
                return;
            }

            await ApplySubtitleOptionAsync(option, _subtitleSessionId);
        }

        /// <summary>
        /// 下载并解析选中的字幕文件，完成后立即在当前播放位置显示
        /// </summary>
        private async Task ApplySubtitleOptionAsync(SubtitleOptionModel option, int version)
        {
            DiagnosticJournal.Record("player_subtitle","subtitle",code:2);
            OpenVideoSubtitleItemDTO? item = option.Item;
            if (item is null || string.IsNullOrWhiteSpace(item.Url))
            {
                return;
            }

            _subtitleCts?.Cancel();
            _subtitleCts?.Dispose();
            _subtitleCts = new CancellationTokenSource();
            CancellationTokenSource cts = _subtitleCts;
            CancellationToken token = cts.Token;

            _isSubtitleFileLoading = true;
            _subtitleDocument = null;
            HideSubtitleText();
            UpdateSubtitleBusyUi();

            try
            {
                byte[] bytes = await _subtitleHttpClient.GetByteArrayAsync(item.Url!, token);
                if (version != _subtitleSessionId || token.IsCancellationRequested)
                {
                    return;
                }

                SubtitleDocument document = await Task.Run(
                    () => SubtitleParser.Parse(bytes, item.Type, item.Url),
                    token);

                if (version != _subtitleSessionId || token.IsCancellationRequested)
                {
                    return;
                }

                RunOnUiThread(() =>
                {
                    if (version != _subtitleSessionId || token.IsCancellationRequested)
                    {
                        return;
                    }

                    _subtitleDocument = document;
                    _currentSubtitleText = null;
                    MarkActiveSubtitle(option);
                    ToolTipService.SetToolTip(btn_subtitle, $"字幕：{option.Title}");

                    if (sc.MediaPlayer is not null)
                    {
                        UpdateSubtitleForPosition(sc.MediaPlayer.PlaybackSession.Position);
                    }
                });

                if (document.Cues.Count == 0)
                {
                    await ShowMessageBar("字幕文件为空或格式无法识别", "字幕", InfoBarSeverity.Warning, autoClose: TimeSpan.FromSeconds(5));
                    RunOnUiThread(() =>
                    {
                        if (version == _subtitleSessionId)
                        {
                            SelectNoneSubtitle();
                        }
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                await LogHelper.Error(ex);
                if (version == _subtitleSessionId)
                {
                    await ShowMessageBar("字幕加载失败，请稍后重试", "字幕", InfoBarSeverity.Error, autoClose: TimeSpan.FromSeconds(5));
                    RunOnUiThread(() =>
                    {
                        if (version == _subtitleSessionId)
                        {
                            SelectNoneSubtitle();
                        }
                    });
                }
            }
            finally
            {
                RunOnUiThread(() =>
                {
                    if (version == _subtitleSessionId && ReferenceEquals(_subtitleCts, cts))
                    {
                        _isSubtitleFileLoading = false;
                        UpdateSubtitleBusyUi();
                    }
                });
            }
        }

        private void SelectNoneSubtitle()
        {
            if (_subtitleOptions.Count == 0)
            {
                return;
            }

            _suppressSubtitleSelection = true;
            try
            {
                lvSubtitles.SelectedIndex = 0;
            }
            finally
            {
                _suppressSubtitleSelection = false;
            }

            DisableSubtitle(_subtitleOptions[0]);
        }

        /// <summary>
        /// 关闭字幕显示，并清空当前正在渲染的字幕
        /// </summary>
        private void DisableSubtitle(SubtitleOptionModel option)
        {
            _subtitleCts?.Cancel();
            _subtitleCts?.Dispose();
            _subtitleCts = null;
            _subtitleDocument = null;
            _isSubtitleFileLoading = false;
            UpdateSubtitleBusyUi();
            HideSubtitleText();
            MarkActiveSubtitle(option);
            ToolTipService.SetToolTip(btn_subtitle, "字幕");
        }

        private void MarkActiveSubtitle(SubtitleOptionModel? active)
        {
            foreach (SubtitleOptionModel option in _subtitleOptions)
            {
                option.IsActive = ReferenceEquals(option, active);
            }
        }

        /// <summary>
        /// 切换视频时重置字幕状态，并取消上一个视频的字幕请求
        /// </summary>
        private void ResetSubtitleState()
        {
            _subtitleSessionId++;
            _subtitleCts?.Cancel();
            _subtitleCts?.Dispose();
            _subtitleCts = null;
            _subtitleDocument = null;
            _currentSubtitleText = null;
            _userSelectedSubtitle = false;
            _isAutoSelectingSubtitle = false;
            _isSubtitleListLoading = false;
            _isSubtitleFileLoading = false;
            _isSubtitleListPopulated = false;
            HideSubtitleText();

            _suppressSubtitleSelection = true;
            try
            {
                _subtitleOptions.Clear();
                _subtitleOptions.Add(SubtitleOptionModel.CreateNoneOption());
                lvSubtitles.SelectedIndex = 0;
            }
            finally
            {
                _suppressSubtitleSelection = false;
            }

            txtSubtitleHint.Visibility = Visibility.Collapsed;
            MarkActiveSubtitle(_subtitleOptions.Count > 0 ? _subtitleOptions[0] : null);
            UpdateSubtitleBusyUi();
            ToolTipService.SetToolTip(btn_subtitle, "字幕");
        }

        private void UpdateSubtitleBusyUi()
        {
            bool busy = _isSubtitleListLoading || _isSubtitleFileLoading;
            subtitleRing.IsActive = busy;
            subtitleRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 根据当前播放位置更新字幕覆盖层
        /// </summary>
        private void UpdateSubtitleForPosition(TimeSpan position)
        {
            if (_subtitleDocument is null || _subtitleDocument.Cues.Count == 0)
            {
                HideSubtitleText();
                return;
            }

            IReadOnlyList<SubtitleCue> active = _subtitleDocument.GetActiveCues(position);
            if (active.Count == 0)
            {
                HideSubtitleText();
                return;
            }

            string text = string.Join("\n", active.Select(cue => cue.Text));
            if (!string.Equals(_currentSubtitleText, text, StringComparison.Ordinal))
            {
                _currentSubtitleText = text;
                subtitleText.Text = text;
                subtitleShadowText.Text = text;
            }

            bool isTop = active.Any(cue => cue.IsTop);
            if (!_hasVideoContentRect)
            {
                UpdateVideoContentRect();
            }
            if (isTop != _subtitleAtTop)
            {
                ApplySubtitleOverlayLayout(isTop);
            }

            if (subtitleOverlay.Visibility != Visibility.Visible)
            {
                subtitleOverlay.Visibility = Visibility.Visible;
            }
        }

        private void HideSubtitleText()
        {
            _currentSubtitleText = null;
            if (subtitleOverlay.Visibility != Visibility.Collapsed)
            {
                subtitleOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void Sc_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateVideoContentRect();
        }

        /// <summary>
        /// 计算视频画面在 MediaPlayerElement 中的实际显示区域（扣除黑边），
        /// 字幕覆盖层只覆盖该区域。
        /// </summary>
        private void UpdateVideoContentRect()
        {
            double containerWidth = sc.ActualWidth;
            double containerHeight = sc.ActualHeight;
            if (containerWidth <= 0 || containerHeight <= 0)
            {
                _hasVideoContentRect = false;
                return;
            }

            double videoWidth = 0;
            double videoHeight = 0;
            MediaPlayer? player = sc.MediaPlayer;
            if (player is not null)
            {
                videoWidth = player.PlaybackSession.NaturalVideoWidth;
                videoHeight = player.PlaybackSession.NaturalVideoHeight;
            }

            if (videoWidth <= 0 || videoHeight <= 0)
            {
                // 视频尚未打开时先按整个播放区域布局，打开后会自动校正
                _videoContentLeft = 0;
                _videoContentTop = 0;
                _videoContentWidth = containerWidth;
                _videoContentHeight = containerHeight;
            }
            else
            {
                double scale = Math.Min(containerWidth / videoWidth, containerHeight / videoHeight);
                double contentWidth = videoWidth * scale;
                double contentHeight = videoHeight * scale;
                _videoContentLeft = (containerWidth - contentWidth) / 2;
                _videoContentTop = (containerHeight - contentHeight) / 2;
                _videoContentWidth = contentWidth;
                _videoContentHeight = contentHeight;
            }

            _hasVideoContentRect = true;
            ApplySubtitleOverlayLayout(_subtitleAtTop);
        }

        /// <summary>
        /// 将字幕覆盖层限制在视频可视画面内；字幕位置不再随控制栏显示/隐藏变化。
        /// </summary>
        private void ApplySubtitleOverlayLayout(bool isTop)
        {
            _subtitleAtTop = isTop;
            if (!_hasVideoContentRect)
            {
                return;
            }

            subtitleOverlay.HorizontalAlignment = HorizontalAlignment.Left;
            subtitleOverlay.VerticalAlignment = VerticalAlignment.Top;
            subtitleOverlay.Width = _videoContentWidth;
            subtitleOverlay.Height = _videoContentHeight;
            subtitleOverlay.Margin = new Thickness(_videoContentLeft, _videoContentTop, 0, 0);

            double fontSize = Math.Clamp(_videoContentHeight * 0.042, 18, 34);
            double lineHeight = Math.Round(fontSize * 1.35);
            double maxWidth = Math.Max(320, _videoContentWidth * 0.82);
            double offset = Math.Clamp(_videoContentHeight * 0.045, 16, 56);
            Thickness textMargin = isTop
                ? new Thickness(0, offset, 0, 0)
                : new Thickness(0, 0, 0, offset);
            VerticalAlignment verticalAlignment = isTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;

            subtitleText.FontSize = fontSize;
            subtitleText.LineHeight = lineHeight;
            subtitleText.MaxWidth = maxWidth;
            subtitleText.VerticalAlignment = verticalAlignment;
            subtitleText.Margin = textMargin;

            subtitleShadowText.FontSize = fontSize;
            subtitleShadowText.LineHeight = lineHeight;
            subtitleShadowText.MaxWidth = maxWidth;
            subtitleShadowText.VerticalAlignment = verticalAlignment;
            subtitleShadowText.Margin = textMargin;
        }

        private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateVideoContentRect();
        }

        private void RunOnUiThread(Action action)
        {
            if (_isClosed)
            {
                return;
            }

            if (DispatcherQueue.HasThreadAccess)
            {
                action();
            }
            else
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_isClosed)
                    {
                        action();
                    }
                });
            }
        }

        private static HttpClient CreateSubtitleHttpClient()
        {
            HttpClient client = new()
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0");
            client.DefaultRequestHeaders.Referrer = new Uri("https://115.com/");
            return client;
        }

        private void volumeFlyout_Opening(object sender, object e)
        {
            _suppressVolumeChange = true;
            try
            {
                double percent = Math.Clamp(_volume * 100, 0, 100);
                sliderVolume.Value = percent;
                UpdateVolumeUi(percent);
            }
            finally
            {
                _suppressVolumeChange = false;
            }
        }

        private void sliderVolume_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_suppressVolumeChange)
            {
                return;
            }

            double percent = Math.Clamp(e.NewValue, 0, 100);
            _volume = percent / 100.0;
            UpdateVolumeUi(percent);
            ApplyVolume();
            _volumeSettingDirty = true;
        }

        /// <summary>
        /// 音量浮层关闭时写入应用设置，避免拖动过程中频繁写数据库
        /// </summary>
        private void volumeFlyout_Closed(object sender, object e)
        {
            SaveVolumeSetting();
        }

        /// <summary>
        /// 把当前音量保存为应用级设置，下次打开任何视频都沿用
        /// </summary>
        private void SaveVolumeSetting()
        {
            if (!_volumeSettingDirty)
            {
                return;
            }

            _volumeSettingDirty = false;
            int percent = (int)Math.Round(Math.Clamp(_volume, 0, 1) * 100);
            _system.VideoVolume = percent;

            try
            {
                var db = App.Resolve<LiteDatabase>();
                var collection = db.GetCollection<SystemEntity>(CollectionResource.System);
                var setting = collection.Query().Where(item => item.Type == VideoSettings.VolumeKey).SingleOrDefault();
                if (setting is null)
                {
                    collection.Insert(new SystemEntity
                    {
                        Type = VideoSettings.VolumeKey,
                        Value = percent.ToString(),
                    });
                }
                else
                {
                    setting.Value = percent.ToString();
                    collection.Update(setting);
                }
            }
            catch (Exception ex)
            {
                _ = LogHelper.Error(ex);
            }
        }

        private void ApplyVolume()
        {
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null)
            {
                return;
            }

            player.Volume = _volume;
            player.IsMuted = _volume <= 0;
        }

        private void UpdateVolumeUi(double percent)
        {
            int display = (int)Math.Round(percent);
            if (txtVolume is not null)
            {
                txtVolume.Text = $"{display}%";
            }
            if (iconVolume is not null)
            {
                iconVolume.Glyph = percent <= 0
                    ? "\uE74F"
                    : percent < 34
                        ? "\uE993"
                        : percent < 67
                            ? "\uE994"
                            : "\uE995";
            }
            if (btn_volume is not null)
            {
                ToolTipService.SetToolTip(btn_volume, $"音量 {display}%");
            }
        }

        private bool CanSeekRelative() => !_isClosed && sc.MediaPlayer is not null && _duration > TimeSpan.Zero;

        /// <summary>
        /// 后退 15 秒；左右方向键与按钮共用此命令
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanSeekRelative))]
        private void Rewind15()
        {
            SeekRelative(TimeSpan.FromSeconds(-15));
            NotifyUserActivity();
        }

        /// <summary>
        /// 前进 15 秒；左右方向键与按钮共用此命令
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanSeekRelative))]
        private void Forward15()
        {
            SeekRelative(TimeSpan.FromSeconds(15));
            NotifyUserActivity();
        }

        /// <summary>
        /// 相对当前进度跳转，并限制在 [0, 时长] 范围内
        /// </summary>
        private void SeekRelative(TimeSpan offset)
        {
            DiagnosticJournal.Record("player_seek","player",code:(long)offset.TotalSeconds);
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null)
            {
                return;
            }

            TimeSpan duration = player.PlaybackSession.NaturalDuration;
            if (duration <= TimeSpan.Zero)
            {
                duration = _duration;
            }

            TimeSpan target = player.PlaybackSession.Position + offset;
            if (target < TimeSpan.Zero)
            {
                target = TimeSpan.Zero;
            }
            if (duration > TimeSpan.Zero && target > duration)
            {
                target = duration;
            }

            _pendingSeekSeconds = 0;
            player.PlaybackSession.Position = target;
            UpdateProgressUi(target, duration);
        }

        private void NotifySeekCommandStateChanged()
        {
            Rewind15Command.NotifyCanExecuteChanged();
            Forward15Command.NotifyCanExecuteChanged();
        }

        private bool CanEnterFullScreen() => !_isClosed && !IsFullScreen;

        private bool CanExitFullScreen() => !_isClosed && IsFullScreen;

        /// <summary>
        /// 进入全屏；Enter 键使用此命令
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanEnterFullScreen))]
        private void EnterFullScreen()
        {
            if (IsFullScreen)
            {
                return;
            }

            _restorePresenterKind = _appWindow.Presenter.Kind;
            _restoreMaximized = _appWindow.Presenter is OverlappedPresenter overlapped
                && overlapped.State == OverlappedPresenterState.Maximized;

            // 必须在切换 Presenter 之前收起自定义标题栏并关闭“内容延伸到标题栏”。
            // 全屏后已经没有标题栏可延伸，继续延伸会让 WinUI 在屏幕顶端保留 1px 白边。
            _enteringFullScreen = true;
            ApplyFullScreenChrome(true);

            _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }

        /// <summary>
        /// 退出全屏并恢复进入前的窗口尺寸；Esc 使用此命令
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanExitFullScreen))]
        private void ExitFullScreen()
        {
            if (!IsFullScreen)
            {
                return;
            }

            _enteringFullScreen = false;
            _appWindow.SetPresenter(_restorePresenterKind);

            // 立即恢复窗口模式的外观，避免 Changed 事件到达前闪出系统标题栏
            ApplyFullScreenChrome(false);

            if (_restoreMaximized && _appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }

        /// <summary>
        /// 切换全屏；全屏按钮与双击播放区域使用此命令
        /// </summary>
        [RelayCommand]
        private void ToggleFullScreen()
        {
            if (IsFullScreen)
            {
                ExitFullScreen();
            }
            else
            {
                EnterFullScreen();
            }
        }

        private void VideoArea_DoubleTapped(object sender,DoubleTappedRoutedEventArgs e)
        {
            _singleTapTimer.Stop();
            if(_controlsLocked){ShowPlaybackControls();ResetControlsIdleTimer();e.Handled=true;return;}
            if(!_gesturesEnabled){ToggleFullScreen();e.Handled=true;return;}
            if(_dragged||_holding)return;
            var fraction=e.GetPosition(videoHitArea).X/Math.Max(1,videoHitArea.ActualWidth);
            if(fraction<0.33)SeekRelative(TimeSpan.FromSeconds(-10));
            else if(fraction>0.67)SeekRelative(TimeSpan.FromSeconds(10));
            else TogglePlayback();
            e.Handled=true;
        }
        private void TogglePlayback(){var player=sc.MediaPlayer;if(player is null)return;if(player.PlaybackSession.PlaybackState==MediaPlaybackState.Playing)player.Pause();else player.Play();}
        private void HoldTimer_Tick(object? sender,object e){_holdTimer.Stop();if(!_pointerDown||_dragged||_controlsLocked||!_gesturesEnabled||sc.MediaPlayer is null)return;_holding=true;sc.MediaPlayer.PlaybackSession.PlaybackRate=2;gestureHint.Text="2×";gestureHint.Visibility=Visibility.Visible;}
        private void GesturePressed(object sender,PointerRoutedEventArgs e)
        {
            _singleTapTimer.Stop();_dragged=false;
            if(!_gesturesEnabled||_controlsLocked||sc.MediaPlayer is null)return;
            var point=e.GetCurrentPoint(videoHitArea);
            if(point.Properties.IsMiddleButtonPressed){ToggleFullScreen();e.Handled=true;return;}
            if(!point.Properties.IsLeftButtonPressed&&!point.IsInContact)return;
            _gesturePointer=e.Pointer.PointerId;_pointerDown=true;_dragged=false;_holding=false;_gestureStart=point.Position;
            _gesturePosition=sc.MediaPlayer.PlaybackSession.Position;_gestureVolume=_volume;_gestureBrightness=_brightness;_gestureTarget=null;_holdTimer.Start();
            videoHitArea.CapturePointer(e.Pointer);
        }
        private void GestureMoved(object sender,PointerRoutedEventArgs e)
        {
            if(!_pointerDown||e.Pointer.PointerId!=_gesturePointer||!_gesturesEnabled||sc.MediaPlayer is null)return;
            var pos=e.GetCurrentPoint(videoHitArea).Position;double dx=pos.X-_gestureStart.X,dy=pos.Y-_gestureStart.Y;
            if(!_dragged&&Math.Max(Math.Abs(dx),Math.Abs(dy))<12)return;
            _holdTimer.Stop();if(_holding){sc.MediaPlayer.PlaybackSession.PlaybackRate=_speed;_holding=false;}
            _dragged=true;gestureHint.Visibility=Visibility.Visible;
            if(Math.Abs(dx)>=Math.Abs(dy)&&_duration>TimeSpan.Zero)
            {
                var seconds=Math.Clamp(_gesturePosition.TotalSeconds+dx/Math.Max(1,videoHitArea.ActualWidth)*Math.Min(300,_duration.TotalSeconds),0,_duration.TotalSeconds);
                gestureHint.Text=FormatPlaybackTime(TimeSpan.FromSeconds(seconds),_duration);_gestureTarget=TimeSpan.FromSeconds(seconds);
            }
            else if(_gestureStart.X>videoHitArea.ActualWidth/2){SetGestureVolume(_gestureVolume-dy/Math.Max(1,videoHitArea.ActualHeight));gestureHint.Text=$"音量 {_volume*100:0}%";_gestureTarget=null;}
            else{_brightness=Math.Clamp(_gestureBrightness-dy/Math.Max(1,videoHitArea.ActualHeight),0.2,1);brightnessShade.Opacity=1-_brightness;gestureHint.Text=$"亮度 {_brightness*100:0}%";_gestureTarget=null;}
        }
        private TimeSpan? _gestureTarget;
        private double _brightness=1;
        private void GestureReleased(object sender,PointerRoutedEventArgs e)
        {
            if(!_pointerDown||e.Pointer.PointerId!=_gesturePointer)return;
            bool drag=_dragged,held=_holding;
            if(drag||held)DiagnosticJournal.Record("player_gesture","player",code:held?2:_gestureTarget.HasValue?1:3);
            if(drag&&_gestureTarget.HasValue&&sc.MediaPlayer is not null)sc.MediaPlayer.PlaybackSession.Position=_gestureTarget.Value;
            FinishGesture();videoHitArea.ReleasePointerCapture(e.Pointer);if(drag||held)e.Handled=true;
        }
        private void GestureCaptureLost(object sender,PointerRoutedEventArgs e)=>FinishGesture();
        private void FinishGesture(){_holdTimer.Stop();_pointerDown=false;if(_holding&&sc.MediaPlayer is not null)sc.MediaPlayer.PlaybackSession.PlaybackRate=_speed;_holding=false;_gestureTarget=null;gestureHint.Visibility=Visibility.Collapsed;SaveVolumeSetting();}
        private void GestureWheel(object sender,PointerRoutedEventArgs e){if(!_gesturesEnabled||_controlsLocked)return;SetGestureVolume(_volume+Math.Sign(e.GetCurrentPoint(videoHitArea).Properties.MouseWheelDelta)*0.05);SaveVolumeSetting();e.Handled=true;}
        private void SetGestureVolume(double value){_volume=Math.Clamp(value,0,1);_suppressVolumeChange=true;sliderVolume.Value=_volume*100;_suppressVolumeChange=false;UpdateVolumeUi(_volume*100);ApplyVolume();_volumeSettingDirty=true;}
        private void SetSpeed(double value){_speed=Math.Clamp(value,0.25,5);DiagnosticJournal.Record("player_speed","player",code:(long)(_speed*100));if(sc.MediaPlayer is not null)sc.MediaPlayer.PlaybackSession.PlaybackRate=_speed;speedButton.Content=$"{_speed:0.##}×";}
        private void Speed_Click(object sender,RoutedEventArgs e){if(sender is MenuFlyoutItem item&&double.TryParse(item.Tag?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var value))SetSpeed(value);}
        private async void CustomSpeed_Click(object sender,RoutedEventArgs e){var number=new NumberBox{Minimum=0.25,Maximum=5,Value=_speed,SmallChange=0.25};var d=new ContentDialog{XamlRoot=rootGrid.XamlRoot,Title="自定义倍速",Content=number,PrimaryButtonText="应用",CloseButtonText="取消"};if(await d.ShowAsync()==ContentDialogResult.Primary&&!double.IsNaN(number.Value))SetSpeed(number.Value);}
        private static string GetVideoExtension(MyFileItemModel item)
        {
            var ext=System.IO.Path.GetExtension(item.Name??"");
            return string.IsNullOrWhiteSpace(ext)?item.FileExtension??"":ext;
        }
        private void PopulateQualityMenu(OpenVideoPlayDTO.VideoUrlItemDTO? selected)
        {
            qualityMenu.Items.Clear();qualityButton.Content=selected is null?"画质":QualityName(selected);
            foreach(var q in _qualities){var item=new MenuFlyoutItem{Text=QualityName(q),Tag=q};item.Click+=Quality_Click;qualityMenu.Items.Add(item);}
        }
        private static string QualityName(OpenVideoPlayDTO.VideoUrlItemDTO q)=>IsOriginal(q)?"原画（原文件）":q.Title??((q.DefinitionN??q.Definition) switch{5=>"4K",4=>"1080P",3=>"超清",2=>"高清",1=>"标清",_=>"自动"});
        private async void Quality_Click(object sender,RoutedEventArgs e)
        {
            if(_qualityChanging||_isClosed||_viewModel.IsMediaLoading||sender is not MenuFlyoutItem{Tag:OpenVideoPlayDTO.VideoUrlItemDTO q})return;
            var item=_viewModel.SelectedMediaItem;
            if(item is null||string.IsNullOrWhiteSpace(item.PickCode))return;
            if(!IsOriginal(q)&&string.IsNullOrWhiteSpace(q.Url))return;
            if(ReferenceEquals(q,_activeQuality)&&_progressTrackingEnabled)return;
            _qualityChanging=true;
            var version=_selectionVersion;
            var token=_loadCts?.Token??CancellationToken.None;
            OriginalVideoStream? nextOriginal=null;
            try
            {
                if(IsOriginal(q))
                {
                    nextOriginal=await OriginalVideoStream.OpenAsync(item.PickCode,_progressAccount,GetVideoExtension(item),token);
                }
                if(_isClosed||version!=_selectionVersion||token.IsCancellationRequested)return;
                var old=sc.MediaPlayer;
                var position=old is not null&&_progressTrackingEnabled?old.PlaybackSession.Position:TimeSpan.FromSeconds(item.WatchProgress?.Completed==true?0:item.WatchProgress?.Seconds??0);
                _resumeAfterOpen=old is null||!_progressTrackingEnabled||old.PlaybackSession.PlaybackState==MediaPlaybackState.Playing;
                var url=nextOriginal?.LocalUri.AbsoluteUri??q.Url!;
                var source=MediaSource.CreateFromUri(new Uri(url));
                ReportPlaybackProgress();ResetProgressUi();DetachPlaybackEvents();
                if(old is not null){old.Pause();old.Source=null;sc.SetMediaPlayer(null);old.Dispose();}
                _originalStream?.Dispose();_originalStream=nextOriginal;nextOriginal=null;
                _playingOriginal=IsOriginal(q);_preferOriginal=_playingOriginal;_activeQuality=q;
                _currentPickCode=item.PickCode;
                DiagnosticJournal.Record("player_quality","player",code:q.DefinitionN??q.Definition);
                EnsurePlaybackEvents();var player=sc.MediaPlayer!;sc.AutoPlay=_resumeAfterOpen;player.AutoPlay=_resumeAfterOpen;
                _pendingSeekSeconds=(long)position.TotalSeconds;sc.Source=source;qualityButton.Content=QualityName(q);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                DiagnosticJournal.Record("player_original_error","video","warning",exception:ex);
                if(!_isClosed&&version==_selectionVersion)await ShowMessageBar(IsOriginal(q)?"原画无法打开，请检查115权限或尝试转码画质。":"画质切换失败，请重试。","播放",InfoBarSeverity.Warning);
            }
            finally{nextOriginal?.Dispose();_qualityChanging=false;}
        }
        internal void SetPlaylist(FilteredFileCollection source,MyFileItemModel current)
        {
            _playlistSource?.Cancel();
            _playlistSource=source.ForkForPlaylist();
            _playlistAccount=_user?.UserId??"";
            _playlistShuffled=false;
            _playlist=source.Where(f=>f.IsMedia&&!string.IsNullOrWhiteSpace(f.PickCode)).DistinctBy(f=>f.Id).ToList();
            int existing=_playlist.FindIndex(f=>!string.IsNullOrEmpty(current.Id)&&f.Id==current.Id);
            if(existing>=0)_playlist[existing]=current;else _playlist.Insert(0,current);
            foreach(var file in _playlist)file.RestoreWatchProgress(_playlistAccount);
            DiagnosticJournal.Record("player_playlist","player",count:_playlist.Count);
            lv.ItemsSource=_visiblePlaylist;
            RebuildVisiblePlaylist();
            UpdatePlaylistStatus();
        }
        private bool PlaylistMatches(MyFileItemModel file)
        {
            var text=playlistSearch.Text.Trim();
            return text.Length==0||(file.Name??"").Contains(text,StringComparison.OrdinalIgnoreCase);
        }
        private void RebuildVisiblePlaylist()
        {
            var current=_viewModel.SelectedMediaItem;
            _suppressPlaylistSelection=true;
            try
            {
                _visiblePlaylist.Clear();
                foreach(var file in _playlist.Where(PlaylistMatches))_visiblePlaylist.Add(file);
                if(current is not null&&!_visiblePlaylist.Contains(current))_visiblePlaylist.Insert(0,current);
                lv.SelectedItem=current;
            }
            finally{_suppressPlaylistSelection=false;}
        }
        private void PlaylistSearch_Changed(object sender,TextChangedEventArgs e)
        {
            if(_playlist.Count==0)return;
            RebuildVisiblePlaylist();UpdatePlaylistStatus();
        }
        private void UpdatePlaylistStatus()
        {
            if(playlistStatus is null||playlistLoadMore is null)return;
            var source=_playlistSource;
            playlistStatus.Text=$"视频 {_playlist.Count} 部 · "+(_playlistLoading?"正在加载…":source is null||source.IsComplete?"已加载完成":source.NeedsManualRetry?"可继续加载 / 重试":"滚动到底部加载更多");
            playlistLoadMore.IsEnabled=!_playlistLoading&&source?.CanLoadMore==true;
        }
        private async Task<bool> LoadPlaylistPageAsync(bool explicitRequest)
        {
            var source=_playlistSource;
            if(_isClosed||_playlistLoading||source is null||!source.CanLoadMore||_user?.IsLogin!=true||_user.UserId!=_playlistAccount)return false;
            if(!explicitRequest&&source.NeedsManualRetry)return false;
            _playlistLoading=true;UpdatePlaylistStatus();
            try
            {
                var before=_playlist.Count;
                for(int attempt=0;attempt<3&&source.CanLoadMore;attempt++)
                {
                    if(_isClosed||_user?.IsLogin!=true||_user.UserId!=_playlistAccount)break;
                    if(attempt==0&&explicitRequest&&source.NeedsManualRetry)await source.LoadManualAsync(1);
                    else if(source.CanAutoContinue)await source.LoadAutoAsync(1);
                    else break;
                    if(_isClosed||!ReferenceEquals(source,_playlistSource))return false;
                    var known=_playlist.Select(f=>f.Id).ToHashSet();
                    var fresh=source.Where(f=>f.IsMedia&&!string.IsNullOrWhiteSpace(f.PickCode)&&known.Add(f.Id)).ToList();
                    if(_playlistShuffled)fresh=fresh.OrderBy(_=>Random.Shared.Next()).ToList();
                    foreach(var file in fresh){file.RestoreWatchProgress(_playlistAccount);_playlist.Add(file);if(PlaylistMatches(file))_visiblePlaylist.Add(file);}
                    if(fresh.Any(PlaylistMatches)||source.NeedsManualRetry||source.IsComplete)break;
                }
                DiagnosticJournal.Record("player_playlist_page","player",count:_playlist.Count-before,offset:source.RawCount);
                return _playlist.Count>before;
            }
            finally{_playlistLoading=false;UpdatePlaylistStatus();}
        }
        private void Playlist_Loaded(object sender,RoutedEventArgs e)=>HookPlaylistScroll();
        private void HookPlaylistScroll()
        {
            if(_playlistScroll is not null)return;
            _playlistScroll=FindPlaylistScroll(lv);
            if(_playlistScroll is null)return;
            _playlistScroll.ViewChanged+=PlaylistScroll_ViewChanged;
            _playlistScroll.AddHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(PlaylistScroll_Wheel),true);
        }
        private static ScrollViewer? FindPlaylistScroll(DependencyObject node)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            {
                var child=VisualTreeHelper.GetChild(node,i);
                if(child is ScrollViewer scroll)return scroll;
                var nested=FindPlaylistScroll(child);if(nested is not null)return nested;
            }
            return null;
        }
        private async void PlaylistScroll_ViewChanged(object? sender,ScrollViewerViewChangedEventArgs e)
        {
            if(!e.IsIntermediate&&sender is ScrollViewer scroll)await TryPlaylistBottomAsync(scroll,false);
        }
        private async void PlaylistScroll_Wheel(object sender,PointerRoutedEventArgs e)
        {
            if(sender is ScrollViewer scroll&&e.GetCurrentPoint(scroll).Properties.MouseWheelDelta<0)await TryPlaylistBottomAsync(scroll,true);
        }
        private async Task TryPlaylistBottomAsync(ScrollViewer scroll,bool explicitRequest)
        {
            if(!sv.IsPaneOpen||scroll.ActualHeight<=0||scroll.ScrollableHeight-scroll.VerticalOffset>Math.Max(80,scroll.ViewportHeight*0.35))return;
            var now=Environment.TickCount64;if(now-_lastPlaylistLoad<600||_playlistLoading)return;
            _lastPlaylistLoad=now;
            await LoadPlaylistPageAsync(explicitRequest);
        }
        private async void PlaylistLoadMore_Click(object sender,RoutedEventArgs e)=>await LoadPlaylistPageAsync(true);
        private void Previous_Click(object sender,RoutedEventArgs e)=>NavigatePlaylist(-1);
        private void Next_Click(object sender,RoutedEventArgs e)=>NavigatePlaylist(1);
        private async void NavigatePlaylist(int direction)
        {
            if(_isClosed)return;
            var current=_viewModel.SelectedMediaItem;
            int version=_selectionVersion;
            int index=_visiblePlaylist.IndexOf(current!);
            if(index<0)return;
            int next=index+direction;
            if(direction>0&&next>=_visiblePlaylist.Count)
            {
                await LoadPlaylistPageAsync(true);
                if(_isClosed||version!=_selectionVersion)return;
                index=_visiblePlaylist.IndexOf(current!);next=index+direction;
            }
            if(index>=0&&next>=0&&next<_visiblePlaylist.Count)await OpenVideoAsync(_visiblePlaylist[next]);
        }
        private void Shuffle_Click(object sender,RoutedEventArgs e)
        {
            _playlistShuffled=true;_playlist=_playlist.OrderBy(_=>Random.Shared.Next()).ToList();
            RebuildVisiblePlaylist();
        }
        private void AutoNext_Click(object sender,RoutedEventArgs e){_autoNext=sender is ToggleMenuFlyoutItem t&&t.IsChecked;}
        private void GestureToggle_Click(object sender,RoutedEventArgs e){_gesturesEnabled=sender is ToggleMenuFlyoutItem t&&t.IsChecked;FinishGesture();}
        private void LoopA_Click(object sender,RoutedEventArgs e){_loopA=sc.MediaPlayer?.PlaybackSession.Position;_loopB=null;}
        private void LoopB_Click(object sender,RoutedEventArgs e){var pos=sc.MediaPlayer?.PlaybackSession.Position;if(_loopA.HasValue&&pos.HasValue&&pos>_loopA)_loopB=pos;}
        private void LoopClear_Click(object sender,RoutedEventArgs e){_loopA=null;_loopB=null;}
        private void Fit_Click(object sender,RoutedEventArgs e){if(sender is MenuFlyoutItem item)sc.Stretch=item.Tag?.ToString() switch{"fill"=>Stretch.Fill,"crop"=>Stretch.UniformToFill,_=>Stretch.Uniform};}
        private void Top_Click(object sender,RoutedEventArgs e){if(_appWindow.Presenter is OverlappedPresenter presenter&&sender is ToggleMenuFlyoutItem t)presenter.IsAlwaysOnTop=t.IsChecked;}
        private void Mini_Click(object sender,RoutedEventArgs e){try{_appWindow.SetPresenter(_appWindow.Presenter.Kind==AppWindowPresenterKind.CompactOverlay?AppWindowPresenterKind.Overlapped:AppWindowPresenterKind.CompactOverlay);}catch{_ = ShowMessageBar("当前系统不支持迷你窗口。","播放",InfoBarSeverity.Warning);}}
        private void Lock_Click(object sender,RoutedEventArgs e){_controlsLocked=sender is ToggleMenuFlyoutItem t&&t.IsChecked;FinishGesture();}
        private async void Info_Click(object sender,RoutedEventArgs e){var s=sc.MediaPlayer?.PlaybackSession;if(s is null)return;await ShowMessageBar($"{s.NaturalVideoWidth} × {s.NaturalVideoHeight} · {_speed:0.##}× · {FormatPlaybackTime(_duration,_duration)}","视频信息",InfoBarSeverity.Informational);}
        

        private void RewindAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Rewind15Command.CanExecute(null))
            {
                Rewind15Command.Execute(null);
                args.Handled = true;
            }
        }

        private void ForwardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Forward15Command.CanExecute(null))
            {
                Forward15Command.Execute(null);
                args.Handled = true;
            }
        }

        private void EnterFullScreenAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (EnterFullScreenCommand.CanExecute(null))
            {
                EnterFullScreenCommand.Execute(null);
                args.Handled = true;
            }
        }

        private void ExitFullScreenAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (_isSubtitleDrawerOpen)
            {
                SetSubtitleDrawerOpen(false);
                args.Handled = true;
                return;
            }

            if (ExitFullScreenCommand.CanExecute(null))
            {
                ExitFullScreenCommand.Execute(null);
                args.Handled = true;
            }
        }

        private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (!args.DidPresenterChange)
            {
                return;
            }

            // 进入全屏时先关闭“内容延伸到标题栏”，这一操作可能触发一次 Presenter
            // 仍是 Overlapped 的杂散事件；此时若按窗口模式恢复，白边会重新出现。
            if (!IsFullScreen && _enteringFullScreen)
            {
                return;
            }

            UpdateFullScreenUi();
            EnterFullScreenCommand.NotifyCanExecuteChanged();
            ExitFullScreenCommand.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// 按全屏状态更新标题栏、控制栏自动隐藏和按钮提示
        /// </summary>
        private void UpdateFullScreenUi()
        {
            bool isFullScreen = IsFullScreen;
            if (isFullScreen)
            {
                _enteringFullScreen = false;
            }

            ApplyFullScreenChrome(isFullScreen);

            btn_fullscreen.Icon = new SymbolIcon(isFullScreen ? Symbol.BackToWindow : Symbol.FullScreen);
            ToolTipService.SetToolTip(btn_fullscreen, isFullScreen ? "退出全屏" : "全屏");

            ApplyControlsLayout();
        }

        /// <summary>
        /// 切换全屏/窗口模式下的标题栏外观。
        /// 全屏下不把内容延伸进标题栏：此时已没有标题栏，继续延伸会让 WinUI
        /// 在屏幕顶端留下 1px 白边（浅色主题下尤其明显）。
        /// </summary>
        private void ApplyFullScreenChrome(bool isFullScreen)
        {
            titleBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
            titleBarRow.Height = isFullScreen ? new GridLength(0) : GridLength.Auto;

            if (isFullScreen)
            {
                // 注意：进入全屏时必须先关闭延伸再切换 Presenter，
                // 切换之后才关闭的话白边依然存在。
                ExtendsContentIntoTitleBar = false;
                if (AppWindowTitleBar.IsCustomizationSupported())
                {
                    _appWindow.TitleBar.ExtendsContentIntoTitleBar = false;
                }
                return;
            }

            // 恢复窗口模式：重新把内容延伸进标题栏，并恢复自定义标题栏的拖动区域
            ExtendsContentIntoTitleBar = true;
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                _appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                _appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
            }
            SetTitleBar(titleBar);
        }

        private void ApplyControlsLayout()
        {
            bool overlay=UsesOverlayControls;
            _controlsIdleTimer.Stop();
            _singleTapTimer.Stop();
            _pointerOverControls=false;
            Grid.SetRow(playbackControls,overlay?0:1);
            controlsRow.Height=overlay?new GridLength(0):GridLength.Auto;
            playbackControls.Background=new SolidColorBrush(overlay?Microsoft.UI.ColorHelper.FromArgb(190,0,0,0):Microsoft.UI.ColorHelper.FromArgb(255,21,21,21));
            if(playerLayout.ActualWidth>0)UpdateControlColumns(playerLayout.ActualWidth);
            if(overlay)HidePlaybackControls();else ShowPlaybackControls();
        }
        private void MinimalControls_Click(object sender,RoutedEventArgs e)
        {
            _minimalWindowControls=sender is ToggleMenuFlyoutItem t&&t.IsChecked;
            ApplyControlsLayout();
        }
        private bool? _wrappedControls;
        private void PlaybackControls_SizeChanged(object sender,SizeChangedEventArgs e)
        {
            if(e.NewSize.Width<=0)return;
            UpdateControlColumns(e.NewSize.Width);
        }
        private void UpdateControlColumns(double width)
        {
            // Give every button its natural height and reserve the actual width of
            // the settings group. Below the wide layout breakpoint, use a second
            // compact row, rather than clipping or hiding playback actions.
            bool wrap=width<700;
            // Horizontal ScrollViewer measures its content with infinite width;
            // explicitly match the viewport so star columns remain responsive.
            buttonLayout.Width=Math.Max(300,width-12);
            if(_wrappedControls==wrap)return;
            _wrappedControls=wrap;
            Grid.SetRow(volumeGroup,0);
            Grid.SetColumn(volumeGroup,0);
            Grid.SetRow(transportGroup,0);
            Grid.SetColumn(transportGroup,1);
            Grid.SetColumnSpan(transportGroup,wrap?2:1);
            Grid.SetRow(optionsGroup,wrap?1:0);
            Grid.SetColumn(optionsGroup,wrap?0:2);
            Grid.SetColumnSpan(optionsGroup,wrap?3:1);
            optionsGroup.HorizontalAlignment=wrap?HorizontalAlignment.Center:HorizontalAlignment.Right;
            // A horizontal scroll fallback is available for extremely narrow mini windows.
            buttonLayout.MinWidth=wrap?300:0;
        }
        private void RegisterControlsMenu(FlyoutBase? flyout)
        {
            if(flyout is null)return;
            flyout.Opening+=(_,_)=>{_openControlMenus++;_controlsIdleTimer.Stop();};
            flyout.Closed+=(_,_)=>{_openControlMenus=Math.Max(0,_openControlMenus-1);ResetControlsIdleTimer();};
        }
        private void RootGrid_PointerActivity(object sender,PointerRoutedEventArgs e)
        {
            if(!UsesOverlayControls||_pointerDown||_dragged&&e.GetCurrentPoint(videoHitArea).Properties.IsLeftButtonPressed)return;
            if(DateTime.UtcNow<_suppressControlsShowUntil)return;
            var point=e.GetCurrentPoint(videoSurface);
            if(point.Properties.IsLeftButtonPressed)return;
            var pos=point.Position;
            bool atEdge=pos.X>=0&&pos.X<=videoSurface.ActualWidth&&pos.Y>=Math.Max(0,videoSurface.ActualHeight-26)&&pos.Y<=videoSurface.ActualHeight;
            if(playbackControls.Visibility==Visibility.Visible)
            {
                if(_pointerOverControls||atEdge)ResetControlsIdleTimer();
                return;
            }
            if(atEdge){ShowPlaybackControls();ResetControlsIdleTimer();}
        }
        private void VideoArea_Tapped(object sender,TappedRoutedEventArgs e)
        {
            if(!UsesOverlayControls||_dragged||_holding)return;
            _singleTapTimer.Stop();_singleTapTimer.Start();
            e.Handled=true;
        }
        private void SingleTapTimer_Tick(object? sender,object args)
        {
            _singleTapTimer.Stop();
            ToggleControlsVisibility();
        }
        private void ControlsAccelerator_Invoked(KeyboardAccelerator sender,KeyboardAcceleratorInvokedEventArgs args)
        {
            if(playlistSearch.FocusState!=FocusState.Unfocused)return;
            if(!UsesOverlayControls)
            {
                _minimalWindowControls=true;
                minimalControlsMenu.IsChecked=true;
                ApplyControlsLayout();
            }
            else ToggleControlsVisibility();
            args.Handled=true;
        }
        private void ToggleControlsVisibility()
        {
            if(!UsesOverlayControls)return;
            if(playbackControls.Visibility==Visibility.Visible)
            {
                HidePlaybackControls();
                _controlsIdleTimer.Stop();
                _suppressControlsShowUntil=DateTime.UtcNow.AddMilliseconds(600);
            }
            else{ShowPlaybackControls();ResetControlsIdleTimer();}
        }

        private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
        {
            while (element is not null)
            {
                if (ReferenceEquals(element, ancestor))
                {
                    return true;
                }

                try
                {
                    element = VisualTreeHelper.GetParent(element);
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        private void PlaybackControls_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _pointerOverControls = true;
            NotifyUserActivity();
        }

        private void PlaybackControls_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _pointerOverControls = false;
            ResetControlsIdleTimer();
        }

        /// <summary>
        /// 用户有操作时重新显示控制栏，并重置 5 秒隐藏计时
        /// </summary>
        private void NotifyUserActivity()
        {
            // Keyboard seek and other playback actions should not summon the overlay.
            if(!UsesOverlayControls||playbackControls.Visibility==Visibility.Visible)ResetControlsIdleTimer();
        }

        private void ResetControlsIdleTimer()
        {
            _controlsIdleTimer.Stop();
            if (_isClosed||!UsesOverlayControls||playbackControls.Visibility!=Visibility.Visible)
            {
                return;
            }
            _controlsIdleTimer.Start();
        }

        private void ControlsIdleTimer_Tick(object? sender, object e)
        {
            _controlsIdleTimer.Stop();
            if (!UsesOverlayControls)return;
            if (_pointerOverControls || _isUserSeeking || _pointerDown || _openControlMenus>0 || volumeFlyout.IsOpen)
            {
                _controlsIdleTimer.Start();
                return;
            }
            HidePlaybackControls();
        }

        private void ShowPlaybackControls()
        {
            if (playbackControls.Visibility != Visibility.Visible)
            {
                playbackControls.Visibility = Visibility.Visible;
            }
        }

        private void HidePlaybackControls()
        {
            if (!UsesOverlayControls)return;
            if (playbackControls.Visibility != Visibility.Collapsed)
            {
                _pointerOverControls=false;
                playbackControls.Visibility = Visibility.Collapsed;
            }
        }

        private void btn_play_Click(object sender, RoutedEventArgs e)
        {
            ApplyVolume();
            sc.MediaPlayer.Play();
            _viewModel.UpdateUI(true);
        }

        private void btn_pause_Click(object sender, RoutedEventArgs e)
        {
            sc.MediaPlayer.Pause();
            RefreshProgressFromPlayer();
            _viewModel.UpdateUI(false);
        }

        private void EnsurePlaybackEvents()
        {
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null)
            {
                player = new MediaPlayer
                {
                    AutoPlay = true,
                    Volume = _volume,
                    IsMuted = _volume <= 0
                };
                sc.SetMediaPlayer(player);
            }

            if (ReferenceEquals(_hookedPlayer, player))
            {
                return;
            }

            DetachPlaybackEvents();
            _hookedPlayer = player;
            player.MediaOpened += MediaPlayer_MediaOpened;
            player.MediaFailed += MediaPlayer_MediaFailed;
            player.MediaEnded += MediaPlayer_MediaEnded;
            player.PlaybackSession.PositionChanged += PlaybackSession_PositionChanged;
            player.PlaybackSession.NaturalDurationChanged += PlaybackSession_NaturalDurationChanged;
            player.PlaybackSession.NaturalVideoSizeChanged += PlaybackSession_NaturalVideoSizeChanged;
            player.PlaybackSession.PlaybackStateChanged += PlaybackSession_PlaybackStateChanged;
            NotifySeekCommandStateChanged();
        }

        private void DetachPlaybackEvents()
        {
            if (_hookedPlayer is null)
            {
                return;
            }

            try
            {
                _hookedPlayer.MediaOpened -= MediaPlayer_MediaOpened;
                _hookedPlayer.MediaFailed -= MediaPlayer_MediaFailed;
                _hookedPlayer.MediaEnded -= MediaPlayer_MediaEnded;
                _hookedPlayer.PlaybackSession.PositionChanged -= PlaybackSession_PositionChanged;
                _hookedPlayer.PlaybackSession.NaturalDurationChanged -= PlaybackSession_NaturalDurationChanged;
                _hookedPlayer.PlaybackSession.NaturalVideoSizeChanged -= PlaybackSession_NaturalVideoSizeChanged;
                _hookedPlayer.PlaybackSession.PlaybackStateChanged -= PlaybackSession_PlaybackStateChanged;
            }
            catch
            {
            }

            _hookedPlayer = null;
        }

        private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
        {
            DiagnosticJournal.Record("player_open","player");
            int sessionId = _playbackSessionId;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || sessionId != _playbackSessionId)
                {
                    return;
                }

                if(!ReferenceEquals(sender,sc.MediaPlayer))return;
                ApplyVolume();
                sender.PlaybackSession.PlaybackRate=_speed;
                ApplyDuration(sender.PlaybackSession.NaturalDuration);
                TryApplyPendingSeek(sender);
                if(_resumeAfterOpen)sender.Play();else sender.Pause();
                _progressTrackingEnabled = true;
                UpdateVideoContentRect();
                RefreshProgressFromPlayer();
                UpdateSubtitleForPosition(sender.PlaybackSession.Position);
                StartProgressReportTimer();
            });
        }

        private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            DiagnosticJournal.Record("player_failed","player","error",code:(int)args.Error);
            int sessionId = _playbackSessionId;
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (_isClosed || sessionId != _playbackSessionId || !ReferenceEquals(sender,sc.MediaPlayer))
                {
                    return;
                }

                _viewModel.IsMediaLoading = false;
                _viewModel.UpdateUI(false);
                _progressTrackingEnabled = false;
                StopProgressReportTimer();
                _currentPickCode = null;
                sliderProgress.IsEnabled = false;
                if(_playingOriginal)
                {
                    DiagnosticJournal.Record("player_original_error","video","warning",code:(int)args.Error);
                    await ShowMessageBar("原画播放失败：可能是原文件编码、封装或网络不受支持，可手动切换1080P等转码画质。","播放",InfoBarSeverity.Error,autoClose:TimeSpan.FromSeconds(8));
                }
                else await ShowMessageBar(string.IsNullOrWhiteSpace(args.ErrorMessage) ? "视频播放失败" : args.ErrorMessage, "错误", InfoBarSeverity.Error, autoClose: TimeSpan.FromSeconds(5));
            });
        }

        private void MediaPlayer_MediaEnded(MediaPlayer sender, object args)
        {
            DiagnosticJournal.Record("player_end","player");
            int sessionId = _playbackSessionId;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || sessionId != _playbackSessionId || !ReferenceEquals(sender,sc.MediaPlayer))
                {
                    return;
                }

                _viewModel.UpdateUI(false);
                if (sliderProgress.Maximum > 0)
                {
                    UpdateProgressUi(TimeSpan.FromSeconds(sliderProgress.Maximum), _duration);
                }
                // 播放完毕立即上报，避免下次打开时又从结尾续播
                long endSeconds = (long)_duration.TotalSeconds;
                ReportPlaybackProgress(watchEnd: true, seconds: endSeconds > 0 ? endSeconds : null);
                StopProgressReportTimer();
                if(_autoNext)NavigatePlaylist(1);
            });
        }

        private void PlaybackSession_NaturalDurationChanged(MediaPlaybackSession sender, object args)
        {
            int sessionId = _playbackSessionId;
            TimeSpan duration = sender.NaturalDuration;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || sessionId != _playbackSessionId)
                {
                    return;
                }

                ApplyDuration(duration);
                if (_hookedPlayer is not null)
                {
                    TryApplyPendingSeek(_hookedPlayer);
                }
            });
        }

        private void PlaybackSession_NaturalVideoSizeChanged(MediaPlaybackSession sender, object args)
        {
            int sessionId = _playbackSessionId;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || sessionId != _playbackSessionId)
                {
                    return;
                }

                UpdateVideoContentRect();
            });
        }

        private void PlaybackSession_PlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
            int sessionId = _playbackSessionId;
            MediaPlaybackState state = sender.PlaybackState;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || sessionId != _playbackSessionId)
                {
                    return;
                }

                if(!ReferenceEquals(sender,sc.MediaPlayer?.PlaybackSession))return;
                if(state==MediaPlaybackState.Paused&&_progressTrackingEnabled&&!_isUserSeeking)ReportPlaybackProgress();
                bool playing = state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Opening;
                _viewModel.UpdateUI(playing);

                // 播放结束后重新播放时恢复进度记录
                if (state == MediaPlaybackState.Playing && !_progressReportTimer.IsEnabled)
                {
                    StartProgressReportTimer();
                }
            });
        }

        private void PlaybackSession_PositionChanged(MediaPlaybackSession sender, object args)
        {
            if (_isClosed || _isUserSeeking || !_progressTrackingEnabled)
            {
                return;
            }

            long now = Environment.TickCount64;
            if (now - _lastProgressUiTick < 250)
            {
                return;
            }
            _lastProgressUiTick = now;

            int sessionId = _playbackSessionId;
            TimeSpan position = sender.Position;
            TimeSpan duration = sender.NaturalDuration;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || _isUserSeeking || !_progressTrackingEnabled || sessionId != _playbackSessionId)
                {
                    return;
                }

                if(_loopA.HasValue&&_loopB.HasValue&&position>=_loopB.Value&&sc.MediaPlayer is not null){sc.MediaPlayer.PlaybackSession.Position=_loopA.Value;return;}
                // 播放完毕后从头重播时，重新开始记录进度
                if (_watchEndReported && position < TimeSpan.FromSeconds(1))
                {
                    _watchEndReported = false;
                    _lastReportedSeconds = -1;
                }

                UpdateProgressUi(position, duration);
            });
        }

        private void TryApplyPendingSeek(MediaPlayer player)
        {
            if (_pendingSeekSeconds <= 0)
            {
                return;
            }

            TimeSpan duration = player.PlaybackSession.NaturalDuration;
            TimeSpan target = TimeSpan.FromSeconds(_pendingSeekSeconds);
            if (duration > TimeSpan.Zero)
            {
                // 已播放到结尾的进度视为播放完毕，从头开始播放
                if (target >= duration - TimeSpan.FromSeconds(ResumeFinishedThresholdSeconds))
                {
                    target = TimeSpan.Zero;
                }
                if (target < TimeSpan.Zero)
                {
                    target = TimeSpan.Zero;
                }
                _pendingSeekSeconds = 0;
            }

            player.PlaybackSession.Position = target;
        }

        private void ResetProgressUi()
        {
            StopProgressReportTimer();
            _playbackSessionId++;
            _pendingSeekSeconds = 0;
            _duration = TimeSpan.Zero;
            _isUserSeeking = false;
            _progressTrackingEnabled = false;
            _suppressProgressChange = true;
            try
            {
                sliderProgress.Value = 0;
                sliderProgress.Maximum = 1;
                sliderProgress.IsEnabled = false;
                txtPosition.Text = "00:00";
                txtDuration.Text = "00:00";
            }
            finally
            {
                _suppressProgressChange = false;
            }
            NotifySeekCommandStateChanged();
        }

        private void ApplyDuration(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                return;
            }

            if (sliderProgress.IsEnabled && Math.Abs(_duration.TotalSeconds - duration.TotalSeconds) < 0.5)
            {
                return;
            }

            _duration = duration;
            double seconds = duration.TotalSeconds;
            _suppressProgressChange = true;
            try
            {
                double current = sliderProgress.Value;
                sliderProgress.Maximum = seconds;
                if (current > seconds)
                {
                    sliderProgress.Value = seconds;
                }
                sliderProgress.IsEnabled = true;
                txtDuration.Text = FormatPlaybackTime(duration, duration);
                txtPosition.Text = FormatPlaybackTime(TimeSpan.FromSeconds(sliderProgress.Value), duration);
            }
            finally
            {
                _suppressProgressChange = false;
            }
            NotifySeekCommandStateChanged();
        }

        private void RefreshProgressFromPlayer()
        {
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null)
            {
                return;
            }

            UpdateProgressUi(player.PlaybackSession.Position, player.PlaybackSession.NaturalDuration);
        }

        /// <summary>
        /// 上报当前视频的播放进度；watchEnd 表示视频已播放完毕。
        /// </summary>
        private void ReportPlaybackProgress(bool watchEnd = false, long? seconds = null,bool periodic=false)
        {
            string? pickCode = _currentPickCode;
            if (pickCode.IsBlank()||string.IsNullOrWhiteSpace(_progressAccount)||(!_progressTrackingEnabled&&!watchEnd))
            {
                return;
            }
            if(_user?.IsLogin!=true||_user.UserId!=_progressAccount)return;

            long progressSeconds = seconds ?? GetCurrentPlaybackSeconds();
            if (!watchEnd && progressSeconds <= 0)
            {
                return;
            }

            // 只有仍停留在结尾时才沿用“播放完毕”状态，避免重播后用旧状态覆盖进度
            long durationSeconds = (long)_duration.TotalSeconds;
            bool atEnd = durationSeconds > 0 && progressSeconds >= durationSeconds - ResumeFinishedThresholdSeconds;
            bool effectiveWatchEnd = watchEnd || (_watchEndReported && atEnd);
            long now=Environment.TickCount64;
            var item=_viewModel.SelectedMediaItem;
            var previous=PlaybackProgressStore.Read(_progressAccount,pickCode);
            bool changed=previous is null||previous.Seconds!=progressSeconds||previous.Completed!=effectiveWatchEnd||previous.Duration!=durationSeconds;
            if(changed)
            {
                previous=PlaybackProgressStore.SaveLocal(_progressAccount,pickCode!,progressSeconds,durationSeconds,effectiveWatchEnd);
            }
            if(item is not null&&item.PickCode==pickCode)item.WatchProgress=previous;
            _watchEndReported=effectiveWatchEnd;
            if(previous?.Pending==true&&(!periodic||now-_lastCloudProgressTick>=60000))
            {
                _lastCloudProgressTick=now;_lastReportedSeconds=progressSeconds;
                _=PlaybackProgressStore.SyncAsync(_progressAccount,pickCode!,previous);
            }
        }

        /// <summary>
        /// 当前播放位置（秒）；播放器尚未就绪时返回 0。
        /// </summary>
        private long GetCurrentPlaybackSeconds()
        {
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null)
            {
                return 0;
            }

            TimeSpan position = player.PlaybackSession.Position;
            return position > TimeSpan.Zero ? (long)position.TotalSeconds : 0;
        }

        private void StartProgressReportTimer()
        {
            if (_isClosed)
            {
                return;
            }

            _progressReportTimer.Stop();
            _progressReportTimer.Start();
        }

        private void StopProgressReportTimer()
        {
            _progressReportTimer.Stop();
        }

        private void ProgressReportTimer_Tick(object? sender, object e)
        {
            if (_isClosed)
            {
                StopProgressReportTimer();
                return;
            }

            ReportPlaybackProgress(periodic:true);
        }

        private void UpdateProgressUi(TimeSpan position, TimeSpan duration)
        {
            if (duration > TimeSpan.Zero)
            {
                ApplyDuration(duration);
            }

            _suppressProgressChange = true;
            try
            {
                if (_duration > TimeSpan.Zero)
                {
                    sliderProgress.Value = Math.Clamp(position.TotalSeconds, 0, _duration.TotalSeconds);
                }
                txtPosition.Text = FormatPlaybackTime(position, _duration);
            }
            finally
            {
                _suppressProgressChange = false;
            }

            UpdateSubtitleForPosition(position);
        }

        private void SeekToSliderValue()
        {
            MediaPlayer? player = sc.MediaPlayer;
            if (player is null || sliderProgress.Maximum <= 0)
            {
                return;
            }

            _pendingSeekSeconds = 0;
            player.PlaybackSession.Position = TimeSpan.FromSeconds(sliderProgress.Value);
        }

        private void sliderProgress_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_suppressProgressChange)
            {
                return;
            }

            txtPosition.Text = FormatPlaybackTime(TimeSpan.FromSeconds(e.NewValue), _duration);
            if (_subtitleDocument is not null)
            {
                UpdateSubtitleForPosition(TimeSpan.FromSeconds(e.NewValue));
            }

            if (!_isUserSeeking)
            {
                SeekToSliderValue();
            }
        }

        private void sliderProgress_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _isUserSeeking = true;
        }

        private void sliderProgress_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            FinishUserSeek();
        }

        private void sliderProgress_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            FinishUserSeek();
        }

        private void FinishUserSeek()
        {
            if (!_isUserSeeking)
            {
                return;
            }

            _isUserSeeking = false;
            SeekToSliderValue();
        }

        private static string FormatPlaybackTime(TimeSpan time, TimeSpan duration)
        {
            if (time < TimeSpan.Zero)
            {
                time = TimeSpan.Zero;
            }

            bool showHours = duration.TotalHours >= 1 || time.TotalHours >= 1;
            int hours = (int)time.TotalHours;
            return showHours
                ? $"{hours}:{time.Minutes:D2}:{time.Seconds:D2}"
                : $"{time.Minutes:D2}:{time.Seconds:D2}";
        }

        public async Task ShowMessageBar(string msg, string title, InfoBarSeverity severity = InfoBarSeverity.Informational, bool showClose = true, TimeSpan? autoClose = null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                msgBar.Message = msg;
                msgBar.Title = title;
                msgBar.Severity = severity;
                msgBar.IsClosable = showClose;
                msgBar.IsOpen = true;
                msgBar.Tag = null;
                if (autoClose is not null)
                {
                    msgBar.Tag = Guid.NewGuid();
                    DispatcherTimer timer = new DispatcherTimer();
                    timer.Interval = autoClose.Value;
                    timer.Tick += messageBar_Tick;
                    timer.Start();
                }
            });
        }

        private void messageBar_Tick(object? sender, object e)
        {
            if (sender is not DispatcherTimer timer || msgBar.Tag == null)
            {
                return;
            }
            msgBar.IsOpen = false;
            timer.Stop();
            GC.Collect();
        }
    }
}
