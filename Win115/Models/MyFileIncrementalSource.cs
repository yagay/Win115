using Win115.Helpers;
using CommunityToolkit.WinUI.Collections;
using Microsoft.UI.Xaml.Controls;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tanovo.ExtensionMethods;
using Win115.Dtos;
using Win115.Properties;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Win115.Models
{
    public class MyFileIncrementalSource : IIncrementalSource<MyFileItemModel>
    {
        private long _pathId;
        private string _sortDirection;
        private string _sortField;
        private readonly FileFilterOptions _filter;
        public sealed record RawPage(List<MyFileItemModel> Items,long? Total,long? Offset);

        public MyFileIncrementalSource(long pathId, string sortDirection, string sortField,FileFilterOptions? filter=null)
        {
            _pathId = pathId;
            _sortDirection = sortDirection;
            _sortField = sortField;
            _filter=filter??new FileFilterOptions();
        }

        public async Task<IEnumerable<MyFileItemModel>> GetPagedItemsAsync(int pageIndex,int pageSize,CancellationToken cancellationToken=default) => (await ReadPageAsync((long)pageIndex*pageSize,pageSize,cancellationToken)).Items;

        public async Task<RawPage> ReadPageAsync(long offset,int pageSize,CancellationToken cancellationToken)
        {
            var user = App.Resolve<UserInfoModel>();
            if (user.IsLogin != true)
            {
                throw new InvalidOperationException("文件列表读取失败");
            }
            var req = new RestRequest(ApiResource.OpenUfileFiles);
            if (_pathId != -1)
            {
                req.AddQueryParameter("cid", _pathId);
            }
            req.AddQueryParameter("limit", pageSize);
            req.AddQueryParameter("offset", offset);
            req.AddQueryParameter("asc", _sortDirection);
            req.AddQueryParameter("o", _sortField);
            req.AddQueryParameter("custom_order", "1");
            req.AddQueryParameter("cur", _filter.Recursive?0:1);
            req.AddQueryParameter("show_dir", _filter.ShowFolders?1:0);
            if(_filter.NativeType>0)req.AddQueryParameter("type",_filter.NativeType);
            if(_filter.NativeSuffix.Length>0)req.AddQueryParameter("suffix",_filter.NativeSuffix);
            if(_filter.NativeFolders)req.AddQueryParameter("nf",1);
            if(_filter.NativeStar)req.AddQueryParameter("star",1);

            DiagnosticJournal.Record("filter_source","directory",code:_filter.NativeType,count:_filter.Recursive?1:0,offset:offset);
            var res = await App.ProApiClient.GetAsync(req,cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!res.IsSuccessful || res.Content.IsBlank())
            {
                throw new InvalidOperationException("文件列表读取失败");
            }
            var dto = JsonSerializer.Deserialize<OpenUfileFilesDTO>(res.Content);
            if (dto is null)
            {
                App.DispatcherQueue?.TryEnqueue(async() => 
                {
                    await App.ShowMessageBar("序列化失败！", "错误", InfoBarSeverity.Error);
                });
                throw new InvalidOperationException("文件列表读取失败");
            }
            if (dto.State != true)
            {
                DiagnosticJournal.Record("api_error","directory","warning",code:dto.Code,offset:offset);
                App.DispatcherQueue?.TryEnqueue(async () =>
                {
                    await App.ShowMessageBar(dto.Message ?? "未知错误", "错误", InfoBarSeverity.Error, autoClose: TimeSpan.FromSeconds(5));
                });
                throw new InvalidOperationException("文件列表读取失败");
            }
            if (dto.Data is null)
            {
                throw new InvalidOperationException("文件列表读取失败");
            }
            if(_filter.Recursive&&dto.Cur.HasValue&&dto.Cur!=0)throw new InvalidOperationException("服务器未接受子目录范围");
            var items=dto.Data.Select(f => new MyFileItemModel
            {
                ParentId = f.PId,
                Id = f.FId,
                Name = f.FN,
                FileType = f.FC,
                FileCover = f.FCO,
                FileExtension = f.ICO,
                FileState = f.FTA,
                Sha1 = f.Sha1,
                IsVideo = f.IsV,
                IsEncrypted = f.IsP,
                Size = f.FS,
                CreateTime = f.UppT?.TimeStampToDateTime(),
                UpdateTime = f.UpT?.TimeStampToDateTime(),
                PickCode = f.PC,
                FileDesc = f.FDesc,
                AudioLength = f.FATR,
                VideoResolution = f.Def,
                VideoResolution2 = f.Def2,
                PlayLong = f.PlayLong,
                VideoUrl = f.VImg,
                ThumbUrl = f.Thumb,
                OriginalUrl = f.UO,
                IsStarred = f.IsM=="1",
                LabelNames = f.FL?.Select(l=>l.Name??"").ToArray()??Array.Empty<string>()
            }).ToList();
            foreach(var item in items)if(item.IsMedia)item.RestoreWatchProgress(user.UserId);
            return new RawPage(items,dto.Count,dto.Offset);
        }
    }
}
