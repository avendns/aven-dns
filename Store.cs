using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nexus.Aurora;
internal static partial class PlayData
{
    static bool systemClient;
    static async Task<byte[]> Download(string url,CancellationToken cancel=default){
        var uri=new Uri(url);
        if(uri.Scheme!="https" || !(uri.Host is "games.roblox.com" or "apis.roblox.com" or "thumbnails.roblox.com" or "tr.rbxcdn.com" or "store.steampowered.com" || uri.Host.EndsWith(".steamstatic.com",StringComparison.OrdinalIgnoreCase)||uri.Host.EndsWith(".akamaihd.net",StringComparison.OrdinalIgnoreCase)))throw new HttpRequestException("Unknown store host");
        if(!systemClient){
            try{return await Client.GetByteArrayAsync(uri,cancel);}
            catch(HttpRequestException e)when(e.StatusCode==null){systemClient=true;}
        }
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"curl.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-q","--silent","--fail","--globoff","--proto","=https","--max-filesize","1500000","--max-time","9","--url",uri.AbsoluteUri})start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException();
        using var reg=cancel.Register(()=>{try{if(!proc.HasExited)proc.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
        using var mem=new MemoryStream();
        await proc.StandardOutput.BaseStream.CopyToAsync(mem,cancel);
        await proc.WaitForExitAsync(cancel);
        if(proc.ExitCode!=0||mem.Length>1500000)throw new HttpRequestException("Steam connection failed.");
        return mem.ToArray();
    }
    internal static async Task<List<PlayItem>> Search(string term,string genre,string players,string look,string pace,string price,int offset,CancellationToken cancel){
        var tags=new Dictionary<string,int>{{"Racing",699},{"Simulation",599},{"Survival",1662},{"Adventure",21},{"Action",19},{"Puzzle",1664},{"Platformer",1625},{"FPS",1663},{"Horror",1667},{"RPG",122},{"Sports",701},{"Strategy",9},{"Pixel",3964},{"3D",4191},{"Stylized",4252},{"Relaxed",1654},{"Story",1742},{"Competitive",3878}};
        var filters=new[]{genre,look,pace}.Where(tags.ContainsKey).Select(x=>tags[x]).Distinct();
        string url="https://store.steampowered.com/search/results/?json=1&cc=us&l=english&category1=998&os=win&page="+(offset+1)+"&term="+Uri.EscapeDataString(term)+"&tags="+string.Join(",",filters);
        url+=players switch{"Solo"=>"&category2=2","Multiplayer"=>"&category2=1","Co-op"=>"&category2=9",_=>""};
        url+=price switch{"Free"=>"&maxprice=free","Paid"=>"&hidef2p=1",_=>""};
        using var doc=JsonDocument.Parse(await Download(url,cancel));
        var list=new List<PlayItem>();
        foreach(var item in doc.RootElement.GetProperty("items").EnumerateArray()){
            string logo=item.GetProperty("logo").GetString()??"";
            var m=Regex.Match(logo,@"/apps/([0-9]+)/");
            if(m.Success&&item.GetProperty("name").GetString() is string name)list.Add(new(name,"Steam",m.Groups[1].Value,genre,players,look,pace,Thumbnail:logo));
        }
        return list.DistinctBy(x=>x.Id).ToList();
    }
    internal static Task<byte[]> Thumbnail(PlayItem game,CancellationToken cancel)=>Download(game.Thumbnail!,cancel);
    internal static byte[]? Cover(PlayItem game){
        if(game.Store=="Steam"&&Regex.IsMatch(game.Id,@"^\d+$")&&Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) is string root){
            string cache=Path.Combine(root,"appcache","librarycache");
            string dir=Path.Combine(cache,game.Id);
            var paths=new List<string>{Path.Combine(cache,game.Id+"_header.jpg"),Path.Combine(cache,game.Id+"_library_600x900.jpg")};
            if(Directory.Exists(dir))paths.AddRange(Directory.EnumerateFiles(dir,"*.jpg",new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=2,IgnoreInaccessible=true}).Where(x=>Regex.IsMatch(x,"header|600x900|capsule",RegexOptions.IgnoreCase)));
            var first=paths.FirstOrDefault(x=>File.Exists(x)&&new FileInfo(x).Length<5000000);
            if(first!=null)return File.ReadAllBytes(first);
        }
        var exe=game.Store=="Local"?game.Id:game.Executable;
        if(!string.IsNullOrEmpty(exe)&&Regex.IsMatch(exe,@"^[A-Za-z]:[\\/]")&&File.Exists(exe)&&Path.GetExtension(exe).Equals(".exe",StringComparison.OrdinalIgnoreCase)){
            using var icon=System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if(icon!=null){using var bmp=icon.ToBitmap();using var mem=new MemoryStream();bmp.Save(mem,System.Drawing.Imaging.ImageFormat.Png);return mem.ToArray();}
        }
        return null;
    }
}
