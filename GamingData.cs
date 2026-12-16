using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.IO;
using Microsoft.Win32;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Net.Http;
using System.Threading.Tasks;

namespace Nexus.Aurora;

internal record PlayItem(string Name,string Store,string Id,string Genre="",string Players="",string Look="",string Pace="",decimal? Price=null,string Summary="",string? Executable=null,string? Thumbnail=null,int? ServerSize=null,int? Playing=null,string? Maturity=null)
{
    public string Key => Store+":"+Id;
    public string Link => Store switch {
        "Steam" => "https://store.steampowered.com/app/"+Id+"/",
        "Epic" => "https://store.epicgames.com/en-US/p/"+Id,
        _ => "https://www.roblox.com/games/"+Id
    };
    public string Launch => Store switch {
        "Steam" when Regex.IsMatch(Id,@"^[0-9]{1,10}$") => "steam://rungameid/"+Id,
        "Epic" when Regex.IsMatch(Id,@"^[a-zA-Z0-9_.-]{1,150}$") => "com.epicgames.launcher://apps/"+Id+"?action=launch&silent=true",
        "Local" when Path.IsPathFullyQualified(Id) && !Id.StartsWith(@"\\") && File.Exists(Id) && Path.GetExtension(Id).Equals(".exe",StringComparison.OrdinalIgnoreCase) => Id,
        _ => throw new InvalidOperationException("Choose the installed executable again.")
    };
}
internal record Round(string Mode,int Hits,int Shots,int Seconds,DateTime When,double? Reaction);
internal class PlayOptions
{
    public string Start {get;set;}="Ask each time";
    public bool Minimize {get;set;}=true;
    public bool MinimizeStore {get;set;}=true;
    public bool Scan {get;set;}=true;
    public bool Motion {get;set;}=true;
    public bool FollowWindowsMotion {get;set;}
    public bool Sound {get;set;}
    public double Sens {get;set;}=1;
    public int Size {get;set;}=54;
    public int Duration {get;set;}=30;
    public string Color {get;set;}="Cyan";
    public string Sight {get;set;}="Cross";
    public string Background {get;set;}="Midnight";
    public string Difficulty {get;set;}="Normal";
    public List<string> Manual {get;set;}=new();
    public Dictionary<string,string> Saved {get;set;}=new();
    public List<Round> History {get;set;}=new();
    public List<PlayItem> Discoveries {get;set;}=new();
    public List<PlayItem> Recent {get;set;}=new();
}
internal static partial class PlayData
{
    internal static readonly PlayItem[] Catalog={
        new("Stardew Valley","Steam","413150","Simulation","Solo Co-op","Pixel","Relaxed",null,"Build a farm and explore a small town."),
        new("Terraria","Steam","105600","Survival","Solo Co-op","Pixel","Adventure",null,"Dig, build and explore procedurally generated worlds."),
        new("Portal 2","Steam","620","Puzzle","Solo Co-op","3D","Story",null,"Solve physics puzzles alone or with a partner."),
        new("Hollow Knight","Steam","367520","Adventure","Solo","Stylized","Story",null,"Explore a hand-drawn underground kingdom."),
        new("Celeste","Steam","504230","Platformer","Solo","Pixel","Story",null,"Climb a mountain one tricky jump at a time."),
        new("Brawlhalla","Steam","291550","Action","Multiplayer","Stylized","Competitive",0,"Platform battles with friends."),
        new("Trackmania","Epic","trackmania","Racing","Solo Multiplayer","3D","Competitive",0,"Race the clock with free starter access."),
        new("Rocket League","Epic","rocket-league","Racing","Multiplayer","3D","Competitive",0,"Team football in rocket-powered cars."),
        new("Fall Guys","Epic","fall-guys","Platformer","Multiplayer","Stylized","Competitive",0,"Race through colorful obstacle courses."),
        new("Natural Disaster Survival","Roblox","189707","Survival","Multiplayer","Stylized","Adventure",0,"Find shelter and survive a changing environment."),
        new("Theme Park Tycoon 2","Roblox","69184822","Simulation","Multiplayer","Stylized","Relaxed",0,"Design rides and manage a theme park."),
        new("Work at a Pizza Place","Roblox","192800","Simulation","Multiplayer Co-op","Stylized","Relaxed",0,"Team up to make and deliver pizzas.")
    };
    internal record Details(decimal? Price,double? Ram,double? Storage,string Specs,byte[]? Image);
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(7),MaxResponseContentBufferSize=1500000};
    static double? Gigabytes(string s,string pattern){
        var m=Regex.Match(s,pattern,RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture,out double n)? n/(m.Groups[2].Value.ToUpperInvariant()=="MB"?1024:1):null;
    }
    public static async Task<Details> Fetch(PlayItem game,System.Threading.CancellationToken cancel=default){
        using var doc=JsonDocument.Parse(await Download("https://store.steampowered.com/api/appdetails?cc=us&l=english&appids="+game.Id,cancel));
        var data=doc.RootElement.GetProperty(game.Id).GetProperty("data");
        decimal? price=data.TryGetProperty("is_free",out var free)&&free.ValueKind==JsonValueKind.True?0:game.Price;
        if(data.TryGetProperty("price_overview",out var p)&&p.GetProperty("currency").GetString()=="USD") price=p.GetProperty("final").GetDecimal()/100;
        var raw=data.TryGetProperty("pc_requirements",out var pc)&&pc.ValueKind==JsonValueKind.Object&&pc.TryGetProperty("minimum",out var minimum)?minimum.GetString():"";
        var specs=System.Net.WebUtility.HtmlDecode(Regex.Replace(raw??"","<[^>]+>"," ").Replace("\n"," "));
        specs=Regex.Replace(specs,@"\s+"," ").Trim();
        byte[]? art=null;
        if(data.TryGetProperty("header_image",out var img)&&Uri.TryCreate(img.GetString(),UriKind.Absolute,out var uri)&&uri.Scheme=="https"&& (uri.Host.EndsWith(".steamstatic.com",StringComparison.OrdinalIgnoreCase)||uri.Host.EndsWith(".akamaihd.net",StringComparison.OrdinalIgnoreCase)))
            try{art=await Download(uri.AbsoluteUri,cancel);}catch(HttpRequestException){}catch(TaskCanceledException){}
        if(art==null&&game.Thumbnail!=null){
            try{art=await Download(game.Thumbnail,cancel);}catch(HttpRequestException){}catch(TaskCanceledException){}
        }
        return new(price,Gigabytes(specs,@"Memory:\s*([\d.]+)\s*(GB|MB)"),Gigabytes(specs,@"Storage:\s*([\d.]+)\s*(GB|MB)"),specs,art);
    }
    static string[] Files(string dir,string pattern){
        try{return Directory.GetFiles(dir,pattern);}catch(IOException){}catch(UnauthorizedAccessException){}return [];
    }
    public static List<PlayItem> Installed(){
        var list=new List<PlayItem>();
        string? root=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string;
        if(!string.IsNullOrEmpty(root)){
            var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){root};
            try{foreach(Match m in Regex.Matches(File.ReadAllText(Path.Combine(root,"steamapps","libraryfolders.vdf")),"\"path\"\\s+\"([^\"]+)\""))dirs.Add(m.Groups[1].Value.Replace(@"\\",@"\"));}catch(IOException){}catch(UnauthorizedAccessException){}
            foreach(var dir in dirs.Where(x=>Regex.IsMatch(x,@"^[a-zA-Z]:[\\/]")))
            foreach(var file in Files(Path.Combine(dir,"steamapps"),"appmanifest_*.acf")){
                try{
                    string s=File.ReadAllText(file);
                    string Field(string k)=>Regex.Match(s,"\""+k+"\"\\s+\"([^\"]+)\"").Groups[1].Value;
                    if(Field("name")!="" && Regex.IsMatch(Field("appid"),@"^\d+$") && Field("appid")!="228980" && int.TryParse(Field("StateFlags"),out int flags)&&(flags&4)!=0)
                        list.Add(new(Field("name"),"Steam",Field("appid")));
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        foreach(var file in Files(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),@"Epic\EpicGamesLauncher\Data\Manifests"),"*.item")){
            try{
                using var d=JsonDocument.Parse(File.ReadAllText(file));var e=d.RootElement;
                if(e.TryGetProperty("bIsIncompleteInstall",out var inc)&&inc.ValueKind==JsonValueKind.True)continue;
                if(e.TryGetProperty("DisplayName",out var n)&&e.TryGetProperty("AppName",out var id)&&e.TryGetProperty("LaunchExecutable",out var exe)&&!string.IsNullOrEmpty(exe.GetString())&&n.GetString() is string name && id.GetString() is string slug)list.Add(new(name,"Epic",slug,Executable:e.TryGetProperty("InstallLocation",out var dir)&&dir.GetString() is string folder?Path.Combine(folder,exe.GetString()!):null));
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){}
        }
        return list.DistinctBy(x=>x.Key).OrderBy(x=>x.Name).ToList();
    }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
    [StructLayout(LayoutKind.Sequential)] struct Memory{public uint Length,Load;public ulong Total,Available,Page,FreePage,Virtual,FreeVirtual,Extended;}
    public static (double Total,double Used,long Idle,long Time) Read(){
        var m=new Memory{Length=64};GlobalMemoryStatusEx(ref m);GetSystemTimes(out long idle,out long k,out long u);
        return (m.Total/1073741824d,(m.Total-m.Available)/1073741824d,idle,k+u);
    }
    public static string Device(bool gpu){
        try{
            if(!gpu)return Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null)?.ToString()?.Trim()??"";
            using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if(k!=null)foreach(var sub in k.GetSubKeyNames().Where(x=>Regex.IsMatch(x,@"^\d{4}$"))){
                using var a=k.OpenSubKey(sub);if(a?.GetValue("DriverDesc") is string name)return name;
            }
        }catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
        return "";
    }
}

internal sealed class GpuSampler : IDisposable
{
    IntPtr query,counter;
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(IntPtr source,UIntPtr data,out IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query,string path,UIntPtr user,out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter,uint format,ref uint size,out uint count,IntPtr buffer);
    public GpuSampler(){
        if(!Environment.Is64BitProcess || PdhOpenQueryW(IntPtr.Zero,UIntPtr.Zero,out query)!=0)return;
        if(PdhAddEnglishCounterW(query,@"\GPU Engine(*)\Utilization Percentage",UIntPtr.Zero,out counter)==0)PdhCollectQueryData(query);
    }
    public double? Read(){
        if(counter==IntPtr.Zero||PdhCollectQueryData(query)!=0)return null;
        uint bytes=0;
        PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,out _,IntPtr.Zero);
        if(bytes==0||bytes>8000000)return null;
        IntPtr buffer=Marshal.AllocHGlobal((int)bytes);
        try{
            if(PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,out uint n,buffer)!=0||n>bytes/24)return null;
            var sums=new Dictionary<string,double>();
            // x64 PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, padded status, double.
            for(int i=0;i<n;i++){
                var item=buffer+24*i;
                if((uint)Marshal.ReadInt32(item,8)>1)continue;
                string name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(item))??"";
                int pos=name.IndexOf("luid_",StringComparison.Ordinal);
                if(pos<0)continue;
                double value=BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item,16));
                if(double.IsFinite(value))sums[name[pos..]]=sums.GetValueOrDefault(name[pos..])+value;
            }
            return sums.Count==0?null:Math.Clamp(sums.Values.Max(),0,100);
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    public void Dispose(){if(query!=IntPtr.Zero)PdhCloseQuery(query);query=counter=IntPtr.Zero;}
}
