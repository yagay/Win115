using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Win115.Helpers;

/// <summary>Local, bounded, privacy-safe event journal. Never accepts request bodies, paths or exception messages.</summary>
public static class DiagnosticJournal
{
    private const long MaxBytes=2*1024*1024;
    private const int MaxFiles=8,MaxMemory=2000,MaxExport=15000;
    private static readonly object Gate=new();
    private static readonly string Session=DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")[..8];
    private static readonly Queue<Entry> Memory=new();
    private static readonly Queue<Entry> Pending=new();
    private static string? _directory;
    private static int _part;
    private static long _sequence;
    private static bool _healthy;
    private static bool _initialized;
    private static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    public sealed record Entry(DateTimeOffset Time,string Session,long Sequence,string Level,string Event,string Operation,long? Code,long? Count,long? Offset,long? ElapsedMs,string? ExceptionType,int? HResult,string? Site);
    public sealed record JournalStatus(string? Directory,bool DiskHealthy,int BufferedEvents,int Files);
    private static readonly HashSet<string> Events=new(StringComparer.Ordinal){
        "app_start","app_ready","app_exit","app_unhandled","task_unobserved","app_start_failed",
        "legacy_error","legacy_trace","api_request","api_response","api_error","api_cancel","api_retry","api_business_error","auth_refresh_start","auth_refresh_result","auth_refresh_error",
        "filter_apply","filter_local","filter_source","filter_page_start","filter_page","filter_result","filter_page_error","filter_auto_pause","filter_cancel","filter_complete",
        "player_select","player_initial_selection","player_request","player_sources","player_source_attach","player_history_timeout","player_progress_local","player_progress_sync","player_progress_error","player_open","player_failed","player_end","player_close","player_quality","player_original_request","player_original_ready","player_original_refresh","player_original_error","player_speed","player_seek","player_gesture","player_playlist","player_playlist_page","player_transcode","player_load_error","player_subtitle",
        "download_start","download_result","download_retry","download_error","upload_start","upload_result","upload_retry","upload_error","diagnostic_export","diagnostic_clear"
    };
    private static readonly HashSet<string> Operations=new(StringComparer.Ordinal){"app","directory","search","file","folder","recycle","cloud","auth","account","video","subtitle","download","upload","filter","player","diagnostic","other"};
    public static string PreferredDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Win115","Diagnostics");
    public static string FallbackDirectory=>Path.Combine(Path.GetTempPath(),"Win115-Diagnostics");
    public static void Initialize()
    {
        lock(Gate)
        {
            if(_initialized)return;_initialized=true;
            foreach(var path in new[]{PreferredDirectory,FallbackDirectory})
            {
                try{Directory.CreateDirectory(path);_directory=path;Trim(path);break;}catch{}
            }
        }
        Record("app_start","app");
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Record("app_exit","app");
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Record("app_unhandled","app","error",exception:e.ExceptionObject as Exception,critical:true);
        TaskScheduler.UnobservedTaskException+=(_,e)=>Record("task_unobserved","app","error",exception:e.Exception);
    }
    private static string? SafeIdentifier(string? value,int max=100)
    {
        if(string.IsNullOrEmpty(value)||value.Length>max||value.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'&&c!='.'&&c!='+'&&c!='<'&&c!='>'))return null;
        return value;
    }
    private static string? Site(Exception? ex,string member)
    {
        if(ex!=null)
        {
            try{var m=new StackTrace(ex,false).GetFrames()?.Select(f=>f.GetMethod()).FirstOrDefault(m=>m?.DeclaringType?.Assembly==typeof(DiagnosticJournal).Assembly);if(m!=null)return SafeIdentifier(m.DeclaringType?.Name+"."+m.Name,160);}catch{}
        }
        return SafeIdentifier(member);
    }
    public static void Record(string evt,string operation="other",string level="info",long? code=null,long? count=null,long? offset=null,long? elapsedMs=null,Exception? exception=null,bool critical=false,[CallerMemberName]string member="")
    {
        try
        {
            if(!Events.Contains(evt))evt="legacy_trace";
            if(!Operations.Contains(operation))operation="other";
            if(level!="error"&&level!="warning"&&level!="info")level="info";
            lock(Gate)
            {
                var entry=new Entry(DateTimeOffset.UtcNow,Session,++_sequence,level,evt,operation,code,count,offset,elapsedMs,SafeIdentifier(exception?.GetType().Name),exception?.HResult,Site(exception,member));
                Memory.Enqueue(entry);while(Memory.Count>MaxMemory)Memory.Dequeue();
                Pending.Enqueue(entry);while(Pending.Count>MaxMemory)Pending.Dequeue();
                while(Pending.Count>0){if(!Write(Pending.Peek(),critical)){_healthy=false;return;}Pending.Dequeue();}
                _healthy=true;
            }
        }catch{}
    }
    private static bool Write(Entry entry,bool critical)
    {
        foreach(var directory in new[]{_directory??PreferredDirectory,FallbackDirectory}.Distinct())
        {
            try
            {
                Directory.CreateDirectory(directory);
                if(_directory!=directory){_directory=directory;_part=0;}
                var line=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry,Json)+"\n");
                string path=Path.Combine(directory,$"diagnostic-{Session}-{_part:D4}.jsonl");
                if(File.Exists(path)&&new FileInfo(path).Length+line.Length>MaxBytes)path=Path.Combine(directory,$"diagnostic-{Session}-{++_part:D4}.jsonl");
                bool fresh=!File.Exists(path);
                using(var stream=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite)){stream.Write(line);stream.Flush(critical);}
                if(fresh)Trim(directory);
                return true;
            }catch{}
        }
        return false;
    }
    private static string[] Files(string path)
    {
        try{return Directory.GetFiles(path,"diagnostic-*.jsonl").OrderBy(x=>Path.GetFileName(x),StringComparer.Ordinal).ToArray();}catch{return Array.Empty<string>();}
    }
    private static void Trim(string path){foreach(var file in Files(path).Reverse().Skip(MaxFiles))try{File.Delete(file);}catch{}}
    public static JournalStatus Status(){lock(Gate)return new(_directory,_healthy,Memory.Count,new[]{PreferredDirectory,FallbackDirectory}.Distinct().Sum(p=>Files(p).Length));}
    private static bool Valid(Entry entry)=>Events.Contains(entry.Event)&&Operations.Contains(entry.Operation)&&entry.Session.Length<=80&&entry.Session.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&(entry.Level=="info"||entry.Level=="warning"||entry.Level=="error")&&(entry.Site is null||SafeIdentifier(entry.Site,160)!=null)&&(entry.ExceptionType is null||SafeIdentifier(entry.ExceptionType)!=null);
    public static string Export(bool previous=true,string level="all",int max=MaxExport)
    {
        lock(Gate)
        {
            var entries=new Dictionary<(string,long),Entry>();
            foreach(var path in new[]{PreferredDirectory,FallbackDirectory}.Distinct().SelectMany(Files).OrderBy(Path.GetFileName))
            {
                try
                {
                    using var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
                    while(reader.ReadLine() is string line)
                    {
                        if(line.Length>8192)continue;
                        try{var entry=JsonSerializer.Deserialize<Entry>(line,Json);if(entry!=null&&Valid(entry)&&(previous||entry.Session==Session))entries[(entry.Session,entry.Sequence)]=entry;}catch{}
                    }
                }catch{}
            }
            foreach(var entry in Memory)entries[(entry.Session,entry.Sequence)]=entry;
            var selected=entries.Values.Where(e=>level=="all"||level==e.Level).OrderBy(e=>e.Time).ThenBy(e=>e.Sequence).TakeLast(Math.Clamp(max,1,MaxExport)).ToArray();
            return JsonSerializer.Serialize(new{schema=1,app="Win115",version=typeof(DiagnosticJournal).Assembly.GetName().Version?.ToString(),platform="Windows",architecture=RuntimeInformation.ProcessArchitecture.ToString(),osVersion=Environment.OSVersion.Version.ToString(),generatedAt=DateTimeOffset.UtcNow,includesPreviousSessions=previous,diskHealthy=_healthy,eventCount=selected.Length,note="Only fixed event names, numeric metrics and code identifiers. No tokens, cookies, filenames, user IDs, paths, URLs or raw error messages.",events=selected},new JsonSerializerOptions(Json){WriteIndented=true});
        }
    }
    public static void Clear()
    {
        lock(Gate){foreach(var path in new[]{PreferredDirectory,FallbackDirectory}.Distinct().SelectMany(Files))try{File.Delete(path);}catch{}Memory.Clear();Pending.Clear();_part++;Record("diagnostic_clear","diagnostic");}
    }
    public static string ApiOperation(Uri? uri)
    {
        // Only return fixed categories, never the URI itself.
        var path=uri?.IsAbsoluteUri==true?uri.AbsolutePath.ToLowerInvariant():"";
        if(path.Contains("/ufile/files"))return "directory";
        if(path.Contains("/ufile/search"))return "search";
        if(path.Contains("/auth/")||path.Contains("token")||path.Contains("qrcode"))return "auth";
        if(path.Contains("/offline/"))return "cloud";
        if(path.Contains("subtitle"))return "subtitle";
        if(path.Contains("/video/"))return "video";
        if(path.Contains("/upload"))return "upload";
        if(path.Contains("downurl"))return "download";
        if(path.Contains("/rb/"))return "recycle";
        if(path.Contains("/folder/"))return "folder";
        if(path.Contains("/user/"))return "account";
        if(path.Contains("/ufile/"))return "file";
        return "other";
    }
}
