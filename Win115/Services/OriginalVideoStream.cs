using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RestSharp;
using Win115.Dtos;
using Win115.Helpers;
using Win115.Properties;

namespace Win115.Services;

// A private, per-source loopback HTTP bridge. The signed CDN URL is never
// exposed to Media Foundation, logged, persisted or accepted from clients.
public sealed class OriginalVideoStream : IDisposable
{
    private const string UserAgent="Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0";
    private static readonly HttpClient Http=new(new SocketsHttpHandler{UseCookies=false,AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(15),MaxConnectionsPerServer=8}){Timeout=Timeout.InfiniteTimeSpan};
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _lifetime=new();
    private readonly SemaphoreSlim _refreshGate=new(1,1);
    private readonly string _pickCode,_account,_path;
    private Uri _remote;
    private readonly string _contentType;
    private readonly long? _size;
    private int _disposed;
    public Uri LocalUri {get;}
    private OriginalVideoStream(string pickCode,string account,Uri remote,string extension,long? size)
    {
        _pickCode=pickCode;_account=account;_remote=remote;_size=size;
        extension=extension.TrimStart('.').ToLowerInvariant();
        if(extension.Length>8||extension.Any(c=>!char.IsAsciiLetterOrDigit(c)))extension="";
        _contentType=extension switch{"mp4" or "m4v"=>"video/mp4","mkv"=>"video/x-matroska","webm"=>"video/webm","mov"=>"video/quicktime","avi"=>"video/x-msvideo","ts" or "m2ts"=>"video/mp2t","wmv"=>"video/x-ms-wmv",_=>"application/octet-stream"};
        _path="/"+Guid.NewGuid().ToString("N")+"/video"+(extension.Length>0?"."+extension:"");
        _listener=new TcpListener(IPAddress.Loopback,0);
        _listener.Start(8);
        LocalUri=new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{_path}");
        _=AcceptAsync(_lifetime.Token);
    }
    private static bool AccountMatches(string account)
    {
        var user=App.Resolve<Win115.Models.UserInfoModel>();
        return user.IsLogin&&user.UserId==account;
    }
    private static async Task<(Uri Url,long? Size)> ResolveAsync(string pickCode,string account,CancellationToken token)
    {
        if(!AccountMatches(account))throw new InvalidOperationException("账号已切换");
        DiagnosticJournal.Record("player_original_request","video");
        var request=new RestRequest(ApiResource.OpenUfileDownurl,Method.Post);
        request.AddOrUpdateParameter("pick_code",pickCode);
        request.AlwaysMultipartFormData=true;
        var response=await App.ProApiClient.PostAsync(request,token);
        token.ThrowIfCancellationRequested();
        if(!AccountMatches(account))throw new InvalidOperationException("账号已切换");
        if(!response.IsSuccessful||string.IsNullOrWhiteSpace(response.Content))
        {
            DiagnosticJournal.Record("player_original_error","video","warning",code:(int)response.StatusCode);
            throw new InvalidOperationException("原文件地址请求失败");
        }
        var dto=JsonSerializer.Deserialize<ProResponseDTO<Dictionary<string,OpenUfileDownurlDTO?>?>>(response.Content);
        var file=dto?.State==true?dto.Data?.Values.FirstOrDefault(f=>f!=null&&(string.IsNullOrEmpty(f.PickCode)||f.PickCode==pickCode)):null;
        if(!Uri.TryCreate(file?.Url?.Url,UriKind.Absolute,out var uri)||(uri.Scheme!="https"&&uri.Scheme!="http"))
        {
            DiagnosticJournal.Record("player_original_error","video","warning",code:dto?.Code);
            throw new InvalidOperationException("115未提供原文件播放地址");
        }
        DiagnosticJournal.Record("player_original_ready","video",count:file?.FileSize);
        return (uri,file?.FileSize);
    }
    public static async Task<OriginalVideoStream> OpenAsync(string pickCode,string account,string extension,CancellationToken token)
    {
        var result=await ResolveAsync(pickCode,account,token);
        token.ThrowIfCancellationRequested();
        return new OriginalVideoStream(pickCode,account,result.Url,extension,result.Size);
    }
    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while(!token.IsCancellationRequested)
            {
                var client=await _listener.AcceptTcpClientAsync(token);
                _=ServeAsync(client,token);
            }
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        catch(SocketException)when(token.IsCancellationRequested){}
        catch(Exception ex){DiagnosticJournal.Record("player_original_error","video","warning",exception:ex);}
    }
    private async Task<HttpResponseMessage> FetchAsync(string method,string? range,CancellationToken token)
    {
        if(!AccountMatches(_account))throw new InvalidOperationException("账号已切换");
        var uri=_remote;
        async Task<HttpResponseMessage> Send(Uri url)
        {
            using var req=new HttpRequestMessage(method=="HEAD"?HttpMethod.Head:HttpMethod.Get,url);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            req.Headers.Referrer=new Uri("https://115.com/");
            if(range is not null)req.Headers.Range=RangeHeaderValue.Parse(range);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            return await Http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        }
        var response=await Send(uri);
        if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.Gone)
        {
            DiagnosticJournal.Record("player_original_refresh","video","warning",code:(int)response.StatusCode);
            response.Dispose();
            await _refreshGate.WaitAsync(token);
            try
            {
                if(_remote==uri)_remote=(await ResolveAsync(_pickCode,_account,token)).Url;
            }
            finally{_refreshGate.Release();}
            response=await Send(_remote);
        }
        return response;
    }
    private static async Task<string?> ReadLineAsync(NetworkStream stream,CancellationToken token)
    {
        var bytes=new List<byte>(128);
        var one=new byte[1];
        while(bytes.Count<8192)
        {
            if(await stream.ReadAsync(one.AsMemory(),token)==0)return bytes.Count==0?null:Encoding.ASCII.GetString(bytes.ToArray());
            if(one[0]==10)return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
            bytes.Add(one[0]);
        }
        throw new InvalidDataException("HTTP header too long");
    }
    private static Task WriteAsync(NetworkStream stream,string text,CancellationToken token)=>stream.WriteAsync(Encoding.ASCII.GetBytes(text).AsMemory(),token).AsTask();
    private async Task ServeAsync(TcpClient client,CancellationToken token)
    {
        using(client)
        {
            bool sent=false;
            try
            {
                using var stream=client.GetStream();
                using var headerTimeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                var first=await ReadLineAsync(stream,headerTimeout.Token);
                var parts=first?.Split(' ');
                if(parts is null||parts.Length!=3||parts[1]!=_path||(parts[0]!="GET"&&parts[0]!="HEAD"))
                {await WriteAsync(stream,"HTTP/1.1 404 Not Found\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",token);return;}
                string? range=null;
                for(int i=0;i<64;i++)
                {
                    var line=await ReadLineAsync(stream,headerTimeout.Token);
                    if(string.IsNullOrEmpty(line))break;
                    if(line.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))
                    {
                        if(!RangeHeaderValue.TryParse(line[6..].Trim(),out var parsed)||parsed.Unit!="bytes"||parsed.Ranges.Count!=1)
                        {await WriteAsync(stream,"HTTP/1.1 416 Range Not Satisfiable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",token);return;}
                        range=parsed.ToString();
                    }
                }
                // HEAD can be answered from the API size without a CDN request.
                if(parts[0]=="HEAD"&&_size>0&&range is null)
                {
                    await WriteAsync(stream,$"HTTP/1.1 200 OK\r\nConnection: close\r\nAccept-Ranges: bytes\r\nContent-Type: {_contentType}\r\nContent-Length: {_size.Value.ToString(CultureInfo.InvariantCulture)}\r\n\r\n",token);return;
                }
                using var response=await FetchAsync(parts[0],range,token);
                var status=(int)response.StatusCode;
                if(status!=200&&status!=206&&status!=416)
                {
                    DiagnosticJournal.Record("player_original_error","video","warning",code:status);
                    await WriteAsync(stream,"HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",token);return;
                }
                if(range is not null&&status==200)
                {
                    var parsed=RangeHeaderValue.Parse(range).Ranges.First();
                    if(parsed.From.GetValueOrDefault()!=0||parsed.To.HasValue||!parsed.From.HasValue)
                    {
                        DiagnosticJournal.Record("player_original_error","video","warning",code:416);
                        await WriteAsync(stream,"HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",token);return;
                    }
                }
                string reason=status==206?"Partial Content":status==416?"Range Not Satisfiable":"OK";
                var headers=new StringBuilder($"HTTP/1.1 {status} {reason}\r\nConnection: close\r\nAccept-Ranges: bytes\r\nContent-Type: {_contentType}\r\n");
                if(response.Content.Headers.ContentLength is long len)headers.Append($"Content-Length: {len.ToString(CultureInfo.InvariantCulture)}\r\n");
                if(response.Content.Headers.ContentRange is not null)headers.Append($"Content-Range: {response.Content.Headers.ContentRange}\r\n");
                headers.Append("\r\n");
                await WriteAsync(stream,headers.ToString(),token);sent=true;
                if(parts[0]=="GET"&&status!=416)
                {
                    using var body=await response.Content.ReadAsStreamAsync(token);
                    await body.CopyToAsync(stream,128*1024,token);
                }
            }
            catch(OperationCanceledException){}
            catch(IOException){} // A seek normally closes the previous request.
            catch(SocketException){}
            catch(Exception ex)
            {
                DiagnosticJournal.Record("player_original_error","video","warning",exception:ex);
                if(!sent&&!token.IsCancellationRequested)try{await WriteAsync(client.GetStream(),"HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",token);}catch{}
            }
        }
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref _disposed,1)!=0)return;
        _lifetime.Cancel();_listener.Stop();
    }
}
