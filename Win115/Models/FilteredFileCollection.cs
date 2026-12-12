using Microsoft.UI.Xaml.Data;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices.WindowsRuntime;
using Win115.Helpers;
using System.Threading.Tasks;
using Windows.Foundation;

namespace Win115.Models;

// Separate the physical server cursor, raw cache and visible projection.
// Empty filtered pages are not interpreted as the end of the server source.
public sealed class FilteredFileCollection : ObservableCollection<MyFileItemModel>, ISupportIncrementalLoading
{
    private readonly MyFileIncrementalSource _source;
    private readonly Dictionary<string,MyFileItemModel> _raw=new();
    private readonly CancellationTokenSource _lifetime=new();
    private long _offset;
    private long? _total;
    private bool _end,_busy,_failed;
    private bool _manualOnly;
    private int _emptyPages;
    private string _account="";
    public bool IsComplete=>_end;
    public bool NeedsManualRetry=>_failed||_manualOnly;
    public bool CanAutoContinue=>HasMoreItems&&!_busy;
    private FileFilterOptions _filter;
    public FilteredFileCollection(long cid,string asc,string order,FileFilterOptions filter)
    { DirectoryId=cid;SortDirection=asc;SortField=order;_filter=filter;_source=new(cid,asc,order,filter); }
    public long DirectoryId {get;}
    public string SortDirection {get;}
    public string SortField {get;}
    public bool IsLoading=>_busy;
    public bool HasMoreItems=>!_end&&!_failed&&!_manualOnly&&!_lifetime.IsCancellationRequested;
    public bool CanLoadMore=>!_end&&!_busy&&!_lifetime.IsCancellationRequested;
    public int RawCount=>_raw.Count;
    public string Status=>_busy?$"正在读取一页 · 已读取 {_raw.Count}":_failed?$"读取失败 · 保留 {_raw.Count} 项，可手动重试":$"匹配 {Count} / 已读取 {_raw.Count}"+(_end?" · 已完成":$" · 尚有未加载数据{(_total.HasValue?$"（服务器 {_total} 项）":"")}"+(_manualOnly?" · 连续空页，滚动或点击继续":""));
    public bool SameSource(long cid,string asc,string order,FileFilterOptions f)=>cid==DirectoryId&&asc==SortDirection&&order==SortField&&f.SourceKey==_filter.SourceKey&&!_lifetime.IsCancellationRequested;
    public void ApplyLocal(FileFilterOptions f){_manualOnly=false;_emptyPages=0;_filter=f;Clear();foreach(var item in _raw.Values)if(f.Matches(item))Add(item);DiagnosticJournal.Record("filter_local","filter",count:Count,offset:_raw.Count);Notify();}
    public FilteredFileCollection ForkForPlaylist()
    {
        var fork=new FilteredFileCollection(DirectoryId,SortDirection,SortField,_filter);
        foreach(var entry in _raw)fork._raw[entry.Key]=entry.Value;
        foreach(var item in this)fork.Add(item);
        fork._offset=_offset;fork._total=_total;fork._end=_end;fork._account=_account;
        return fork;
    }
    public void Cancel(){_lifetime.Cancel();DiagnosticJournal.Record("filter_cancel","filter",count:Count,offset:_offset);Notify();}
    private void Notify(){foreach(var p in new[]{nameof(IsLoading),nameof(HasMoreItems),nameof(CanLoadMore),nameof(Status),nameof(RawCount),nameof(IsComplete),nameof(NeedsManualRetry),nameof(CanAutoContinue)})OnPropertyChanged(new PropertyChangedEventArgs(p));}
    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)=>LoadAsync().AsAsyncOperation();
    public Task<LoadMoreItemsResult> LoadManualAsync(int maxPages=3){if(_busy)return Task.FromResult(new LoadMoreItemsResult());_failed=false;_manualOnly=false;_emptyPages=0;return LoadAsync(maxPages);}
    public Task<LoadMoreItemsResult> LoadAutoAsync(int maxPages=3)=>CanAutoContinue?LoadAsync(maxPages):Task.FromResult(new LoadMoreItemsResult());
    private async Task<LoadMoreItemsResult> LoadAsync(int maxPages=3)
    {
        if(_busy||_end||_failed||_manualOnly||_lifetime.IsCancellationRequested)return new LoadMoreItemsResult{Count=0};
        var user=App.Resolve<UserInfoModel>();
        if(!user.IsLogin||(!string.IsNullOrEmpty(_account)&&user.UserId!=_account))return new LoadMoreItemsResult{Count=0};
        if(string.IsNullOrEmpty(_account))_account=user.UserId;
        _busy=true;Notify();uint added=0;
        var timer=System.Diagnostics.Stopwatch.StartNew();DiagnosticJournal.Record("filter_page_start","filter",offset:_offset);
        try
        {
            // One bounded demand batch: skip up to three empty projected pages.
            for(int attempt=0;attempt<Math.Clamp(maxPages,1,3)&&!_end&&added==0;attempt++)
            {
            if(!user.IsLogin||(!string.IsNullOrEmpty(_account)&&user.UserId!=_account))break;
            var page=await _source.ReadPageAsync(_offset,200,_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if(!user.IsLogin||(!string.IsNullOrEmpty(_account)&&user.UserId!=_account)){_lifetime.Cancel();return new LoadMoreItemsResult();}
            if(page.Offset.HasValue&&page.Offset!=_offset)throw new InvalidOperationException("分页游标异常");
            var incoming=page.Items.Where(x=>!string.IsNullOrEmpty(x.Id)&&!_raw.ContainsKey(x.Id!)).DistinctBy(x=>x.Id).ToArray();
            if(page.Items.Count>0&&incoming.Length==0)throw new InvalidOperationException("重复分页");
            if(page.Items.Count==0&&page.Total.HasValue&&_offset<page.Total)throw new InvalidOperationException("分页提前结束");
            _offset+=page.Items.Count;_total=page.Total;
            DiagnosticJournal.Record("filter_page","filter",count:page.Items.Count,offset:_offset,elapsedMs:timer.ElapsedMilliseconds);
            foreach(var item in incoming){_raw[item.Id!]=item;if(_filter.Matches(item)){Add(item);added++;}}
            _end=page.Total.HasValue?_offset>=page.Total.Value:page.Items.Count<200;
            _emptyPages=added==0?_emptyPages+1:0;
            if(_end||added>0)break;
            }
            // Empty matches do not mean end. Cap consecutive automatic requests.
            _manualOnly=_emptyPages>=3&&!_end;
            if(_manualOnly)DiagnosticJournal.Record("filter_auto_pause","filter",count:_emptyPages,offset:_offset);
            DiagnosticJournal.Record(_end?"filter_complete":"filter_result","filter",count:Count,offset:_raw.Count);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){_failed=true;DiagnosticJournal.Record("filter_page_error","filter","error",offset:_offset,elapsedMs:timer.ElapsedMilliseconds,exception:ex);}
        finally{_busy=false;Notify();}
        return new LoadMoreItemsResult{Count=added};
    }
}
