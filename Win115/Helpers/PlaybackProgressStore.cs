using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Win115.Models;

namespace Win115.Helpers;

public sealed record PlaybackCheckpoint(long Seconds,long Duration,bool Completed,DateTimeOffset UpdatedAt,bool Pending);

/// <summary>Per-account, per-video local checkpoints. No URLs, filenames or raw identifiers are stored.</summary>
public static class PlaybackProgressStore
{
    private const int MaxEntries=10000;
    private static readonly object Gate=new();
    private static readonly SemaphoreSlim SyncGate=new(1,1);
    private static readonly Dictionary<string,PlaybackCheckpoint> Records=new();
    private static bool _loaded;
    private static string FilePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Win115","Playback","progress.json");
    private static string? Key(string? account,string? pickCode)
    {
        if(string.IsNullOrWhiteSpace(account)||string.IsNullOrWhiteSpace(pickCode))return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account+"\n"+pickCode)));
    }
    private static void Load()
    {
        if(_loaded)return;
        _loaded=true;
        try
        {
            if(!File.Exists(FilePath))return;
            var data=JsonSerializer.Deserialize<Dictionary<string,PlaybackCheckpoint>>(File.ReadAllText(FilePath));
            if(data is not null)foreach(var entry in data.OrderByDescending(x=>x.Value.UpdatedAt).Take(MaxEntries))Records[entry.Key]=entry.Value;
        }
        catch(Exception ex){DiagnosticJournal.Record("player_progress_error","player","warning",exception:ex);}
    }
    private static void Persist()
    {
        try
        {
            if(Records.Count>MaxEntries)
                foreach(var key in Records.OrderByDescending(x=>x.Value.UpdatedAt).Skip(MaxEntries).Select(x=>x.Key).ToArray())Records.Remove(key);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp=FilePath+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(Records));
            File.Move(temp,FilePath,true);
        }
        catch(Exception ex){DiagnosticJournal.Record("player_progress_error","player","warning",exception:ex);}
    }
    public static PlaybackCheckpoint? Read(string? account,string? pickCode)
    {
        var key=Key(account,pickCode);if(key is null)return null;
        lock(Gate){Load();return Records.GetValueOrDefault(key);}
    }
    public static PlaybackCheckpoint SaveLocal(string account,string pickCode,long seconds,long duration,bool completed)
    {
        var point=new PlaybackCheckpoint(Math.Max(0,seconds),Math.Max(0,duration),completed,DateTimeOffset.UtcNow,true);
        var key=Key(account,pickCode);if(key is null)return point;
        lock(Gate){Load();Records[key]=point;Persist();}
        DiagnosticJournal.Record("player_progress_local","player",code:completed?1:0,count:point.Seconds);
        return point;
    }
    private static bool IsCurrentAccount(string account)
    {
        var user=App.Resolve<UserInfoModel>();
        return user.IsLogin&&user.UserId==account;
    }
    public static async Task<long> ResumeAsync(string account,string pickCode,long duration,CancellationToken token)
    {
        var initial=Read(account,pickCode);
        if(initial?.Pending==true)
        {
            // Retry unsent progress without blocking playback.
            _=SyncAsync(account,pickCode,initial);
            return initial.Completed?0:initial.Seconds;
        }
        if(!IsCurrentAccount(account))return initial?.Completed==true?0:initial?.Seconds??0;
        var remote=await VideoProgressHelper.ReadRemoteProgressAsync(pickCode,token);
        if(token.IsCancellationRequested||!IsCurrentAccount(account))return initial?.Completed==true?0:initial?.Seconds??0;
        var key=Key(account,pickCode);
        lock(Gate)
        {
            Load();
            var current=key is null?initial:Records.GetValueOrDefault(key);
            // Never overwrite a checkpoint saved while the request was in flight.
            if(current?.Pending==true||current!=initial||!remote.HasValue)return current?.Completed==true?0:current?.Seconds??0;
            var seconds=Math.Max(0,remote.Value);
            var total=duration>0?duration:current?.Duration??0;
            bool complete=total>5&&seconds>=total-5;
            var point=new PlaybackCheckpoint(seconds,total,complete,DateTimeOffset.UtcNow,false);
            if(key is not null&&(seconds>0||current is not null)){Records[key]=point;Persist();}
            return complete?0:seconds;
        }
    }
    public static async Task SyncAsync(string account,string pickCode,PlaybackCheckpoint point)
    {
        var key=Key(account,pickCode);if(key is null)return;
        await SyncGate.WaitAsync();
        try
        {
            if(!IsCurrentAccount(account))return;
            lock(Gate){Load();if(!Records.TryGetValue(key,out var latest)||latest!=point||!latest.Pending)return;}
            bool success=await VideoProgressHelper.SaveProgressAsync(pickCode,point.Seconds,point.Completed);
            DiagnosticJournal.Record("player_progress_sync","video",success?"info":"warning",code:success?1:0);
            if(!success)return;
            lock(Gate)
            {
                if(Records.TryGetValue(key,out var latest)&&latest==point)
                {Records[key]=point with{Pending=false};Persist();}
            }
        }
        catch(Exception ex){DiagnosticJournal.Record("player_progress_error","video","warning",exception:ex);}
        finally{SyncGate.Release();}
    }
}
