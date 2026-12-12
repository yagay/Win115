using System;
using System.Collections.Generic;
using System.Linq;

namespace Win115.Models;

public sealed record FileFilterOptions
{
    public int Type { get; init; } // 0 all, 1-7 native types, 8 folder, 9 other
    public bool Recursive { get; init; }
    public bool KeepFolders { get; init; } = true;
    public bool PreferOfficial { get; init; } = true;
    public double? MinimumMiB { get; init; }
    public double? MaximumMiB { get; init; }
    public string Include { get; init; } = "";
    public string Exclude { get; init; } = "";
    public string Suffix { get; init; } = "";
    public int Quality { get; init; }
    public double? MinimumMinutes { get; init; }
    public double? MaximumMinutes { get; init; }
    public int Star { get; init; } // 0 all, 1 starred, 2 unstarred
    public string Label { get; init; } = "";
    public DateTime? CreatedFrom { get; init; }
    public DateTime? CreatedTo { get; init; }
    public DateTime? ModifiedFrom { get; init; }
    public DateTime? ModifiedTo { get; init; }

    private static string[] Words(string value) => value.Split(new[]{' ', ',', '，', ';', '；', '\t'}, StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    public string[] Extensions => Words(Suffix).Select(x=>x.TrimStart('.').ToLowerInvariant()).Where(x=>x.Length>0).Distinct().ToArray();
    public bool HasSize => MinimumMiB.HasValue||MaximumMiB.HasValue;
    public bool Active => Type!=0||Recursive||HasSize||!string.IsNullOrWhiteSpace(Include+Exclude+Suffix+Label)||Quality!=0||MinimumMinutes.HasValue||MaximumMinutes.HasValue||Star!=0||CreatedFrom.HasValue||CreatedTo.HasValue||ModifiedFrom.HasValue||ModifiedTo.HasValue;
    // Only predicates actually transmitted determine the raw source identity.
    public int NativeType => PreferOfficial&&Type is >=1 and <=7&&Extensions.Length!=1?Type:0;
    public string NativeSuffix => PreferOfficial&&Type!=8&&Extensions.Length==1?Extensions[0]:"";
    public bool NativeFolders => PreferOfficial&&Type==8;
    public bool NativeStar => PreferOfficial&&Star==1;
    public bool ShowFolders => Type==8||(!Recursive&&NativeType==0&&NativeSuffix.Length==0&&!NativeStar);
    public string SourceKey => $"{Recursive}|{NativeType}|{NativeSuffix}|{NativeFolders}|{NativeStar}|{ShowFolders}";
    public static int Kind(MyFileItemModel f)
    {
        if(f.FileType=="0")return 8;
        if(f.IsVideo==1)return 4;
        string ext=(System.IO.Path.GetExtension(f.Name??"").TrimStart('.'));
        if(ext.Length==0)ext=f.FileExtension??"";
        return ext.ToLowerInvariant() switch {
            "mp4" or "mkv" or "avi" or "mov" or "wmv" or "flv" or "webm" or "m4v" or "ts" or "rmvb" or "mpeg" or "mpg" or "m2ts" or "vob" or "3gp"=>4,
            "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "heic" or "avif" or "svg"=>2,
            "mp3" or "flac" or "wav" or "aac" or "m4a" or "ogg" or "opus" or "ape" or "wma"=>3,
            "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" or "csv" or "md"=>1,
            "zip" or "rar" or "7z" or "tar" or "gz" or "iso"=>5,
            "exe" or "msi" or "apk" or "dmg" or "ipa"=>6,
            "epub" or "mobi" or "azw" or "azw3"=>7, _=>9};
    }
    private static bool Range(double? v,double? min,double? max)=>min is null&&max is null||v.HasValue&&(!min.HasValue||v.Value>=min.Value)&&(!max.HasValue||v.Value<=max.Value);
    private static bool DateRange(DateTime? date,DateTime? from,DateTime? to)=>from is null&&to is null||date.HasValue&&(!from.HasValue||date.Value.Date>=from.Value.Date)&&(!to.HasValue||date.Value.Date<=to.Value.Date);
    public bool Matches(MyFileItemModel f)
    {
        var kind=Kind(f);
        if(kind==8&&Type==0&&!Recursive&&KeepFolders&&HasSize&&Include.Length==0&&Exclude.Length==0&&Extensions.Length==0&&Quality==0&&MinimumMinutes is null&&MaximumMinutes is null&&Star==0&&Label.Length==0&&CreatedFrom is null&&CreatedTo is null&&ModifiedFrom is null&&ModifiedTo is null)return true;
        if(Type!=0&&kind!=Type)return false;
        if(!Range(kind==8?null:f.Size/1048576d,MinimumMiB,MaximumMiB))return false;
        var name=f.Name??"";
        if(Words(Include).Any(w=>!name.Contains(w,StringComparison.OrdinalIgnoreCase))||Words(Exclude).Any(w=>name.Contains(w,StringComparison.OrdinalIgnoreCase)))return false;
        var ext=System.IO.Path.GetExtension(name).TrimStart('.');if(ext.Length==0)ext=f.FileExtension??"";
        if(Extensions.Length>0&&(kind==8||!Extensions.Contains(ext,StringComparer.OrdinalIgnoreCase)))return false;
        if(Quality!=0&&(kind!=4||f.VideoResolution!=Quality&&f.VideoResolution2!=Quality))return false;
        if(!Range(f.PlayLong>0?f.PlayLong/60d:null,MinimumMinutes,MaximumMinutes))return false;
        if(Star!=0&&f.IsStarred!=(Star==1))return false;
        if(Label.Length>0&&!f.LabelNames.Any(l=>l.Contains(Label,StringComparison.OrdinalIgnoreCase)))return false;
        return DateRange(f.CreateTime,CreatedFrom,CreatedTo)&&DateRange(f.UpdateTime,ModifiedFrom,ModifiedTo);
    }
}
