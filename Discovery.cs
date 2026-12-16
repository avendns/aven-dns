using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Net.Http;

namespace Nexus.Aurora;
public partial class Shell
{
    private sealed partial class Hub
    {
        CancellationTokenSource? lookup;
        readonly List<PlayItem> online=new();
        readonly Dictionary<string,BitmapSource> covers=new();
        int offset;
        bool searched;
        Action? renderResults;
        string searchStatus="";
        static bool Recoverable(Exception ex)=>ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException or FormatException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or OperationCanceledException;
        Border InstalledRow(PlayItem game,StackPanel content){
            var preview=new Border{Width=118,Height=70,Margin=new Thickness(0,0,15,0),ClipToBounds=true,CornerRadius=new CornerRadius(10),Background=Fade("#9D1015","#260407"),Child=Icon(icons[4],36)};
            preview.Loaded+=async (_,_)=>{
                try{
                    if(!covers.TryGetValue(game.Key,out var img)){
                        byte[]? data=await Task.Run(()=>PlayData.Cover(game));
                        if(data==null&&game.Store=="Steam"&&details.TryGetValue(game.Key,out var d))data=d.Image;
                        if(data==null)return;
                        using var stream=new MemoryStream(data);
                        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.DecodePixelWidth=240;bitmap.EndInit();bitmap.Freeze();
                        if(covers.Count<150)covers[game.Key]=bitmap;
                        img=bitmap;
                    }
                    preview.Child=new Image{Source=img,Stretch=img.Width/img.Height>1.3?Stretch.UniformToFill:Stretch.Uniform};
                }catch(Exception e)when(Recoverable(e)){}
            };
            return Card(Row(preview,content));
        }
        async Task FindOnline(){
            if((!live&&!checkingStore)||page!=1||platform is "Roblox" or "Epic")return;
            if(budget!=""&&Number(budget)==null){note.Text="Enter a valid budget in US dollars.";return;}
            lookup?.Cancel();using var request=new CancellationTokenSource();lookup=request;
            var ct=request.Token;
            try{
                note.Text="Searching the Steam store…";
                var items=await PlayData.Search(search,genre,players,look,pace,price,offset,ct);
                ct.ThrowIfCancellationRequested();
                int failed=0;var matches=new List<PlayItem>();
                online.Clear();online.AddRange(items);searched=true;searchStatus="Live Steam results   ·   Checking prices and hardware";renderResults?.Invoke();
                async Task LoadItem(PlayItem game){
                    ct.ThrowIfCancellationRequested();note.Text=$"Checking {matches.Count+1} of {items.Count}   /   {game.Name}";
                    try{
                        if(!details.ContainsKey(game.Key)){
                            var data=await PlayData.Fetch(game,ct);
                            if(details.Count>=60)details.Remove(details.Keys.First());
                            details[game.Key]=data;
                        }
                    }catch(Exception e)when(Recoverable(e)){if(checkingStore&&game.Id=="400")throw;failed++;}
                    ct.ThrowIfCancellationRequested();
                }
                foreach(var batch in items.Chunk(3)){
                    await Task.WhenAll(batch.Select(LoadItem));ct.ThrowIfCancellationRequested();
                    matches.AddRange(batch);renderResults?.Invoke();
                }
                ct.ThrowIfCancellationRequested();online.Clear();online.AddRange(matches);searched=true;
                searchStatus=$"Steam live   /   Page {offset/12+1}   ·   {matches.Count} listings"+(failed>0?$"   ·   {failed} missing details":"");
            }catch(Exception e)when(Recoverable(e)){
                if(ct.IsCancellationRequested)return;
                if(checkingStore)throw;
                searched=false;online.Clear();searchStatus="Steam unavailable. Showing curated games only. Retry with Find games.";
            }finally{if(lookup==request)lookup=null;}
            if(page==1&&!ct.IsCancellationRequested)Page(1);
        }
        bool checkingStore;
        public async Task CheckSearch(string report){
            checkingStore=true;budget="";platform="Steam";search="Portal";Page(1);
            await FindOnline();
            if(!online.Any(x=>x.Id=="400")||!details.ContainsKey("Steam:400"))throw new InvalidOperationException("Live finder failed "+searchStatus+" "+online.Count+" "+details.Count+" "+page);
            host.Capture(report+".steam.png");
            library=await Task.Run(PlayData.Installed);
            scanned=true;Page(2);await Task.Delay(400);host.Capture(report+".library.png");
            File.AppendAllText(report,"PASS live finder UI and local scan: "+library.Count+" installed listings, "+covers.Count+" images loaded\n");
            checkingStore=false;Return();
        }
        void Finder(){
            if(cpu==""&&ram=="")Hardware();
            var results=Col();
            void Update(){
                results.Children.Clear();
                if(new[]{ram,disk,budget}.Any(x=>x!=""&&Number(x)==null)){results.Children.Add(Text("Enter positive numbers using a decimal point."));return;}
                var games=online.Where(x=>{
                    var p=details.GetValueOrDefault(x.Key)?.Price;
                    return (budget==""||p!=null&&Number(budget)>=(double)p.Value)&&(price!="Paid"||p>0)&&(price!="Free"||p==0);
                }).Concat(PlayData.Catalog.Where(x=>!searched||x.Store!="Steam").Where(Match)).DistinctBy(x=>x.Key).OrderBy(g=>Compatibility(details.GetValueOrDefault(g.Key)).StartsWith("RAM")?0:1).ToList();
                results.Children.Add(Text((searchStatus==""?"Curated picks   /   Press Find games for live Steam results":searchStatus)+$"   ·   {games.Count} matches",18,"#FFD7D2"));
                if(games.Count==0)results.Children.Add(Text("Try broader filters. Budgets exclude missing prices."));
                foreach(var game in games)results.Children.Add(GameRow(game,false));
            }
            void Changed(){
                lookup?.Cancel();online.Clear();searched=false;offset=0;searchStatus="";note.Text="";Update();
            }
            ComboBox Filter(string value,string label,IEnumerable<string> options,Action<string> save,int width=185)=>Pick(value,options.Distinct().Prepend(label),v=>{save(v);Changed();},width);
            StackPanel Input(string label,string value,int width,Action<string> save)=>Col(Text(label,16,"#FFC8C0"),Field(value,label,v=>{save(v);Changed();},width));
            renderResults=Update;var games=PlayData.Catalog;
            StackPanel Spec(string label,string choice,IEnumerable<string> options,int width,Action<string> select){
                var current=choice==""?"Unknown":choice;
                return Col(Text(label,16,"#FFC8C0"),Pick(current,options.Prepend(current).Distinct(),s=>{select(s=="Unknown"?"":s);Update();},width));
            }
            var gpuOptions=new[]{"RTX 5090","RTX 5080","RTX 5070 Ti","RTX 5070","RTX 5060 Ti","RTX 5060","RTX 5050","RTX 4090","RTX 4080","RTX 4070 Ti","RTX 4070","RTX 4060 Ti","RTX 4060","RTX 4050","RTX 3090","RTX 3080","RTX 3070","RTX 3060 Ti","RTX 3060","RTX 3050","RTX 2080","RTX 2070","RTX 2060","GTX 1660","GTX 1650","GTX 1080","GTX 1060","GTX 1050","RX 9070","RX 7900","RX 7800","RX 7700","RX 7600","RX 6700","RX 6600","Intel Arc","Integrated","Unknown"};
            bool curated=platform is "Epic" or "Roblox";
            var find=Btn(curated?"Filter picks":"Find games",()=>{offset=0;if(!curated)_=FindOnline();else Update();},true,154);
            var title=Input("Game title",search,250,x=>search=x);
            title.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter&&!curated){offset=0;_=FindOnline();}};
            var options=Row(title,Input("Budget · USD",budget,120,x=>budget=x),Filter(price,"Any price",["Free","Paid"],x=>price=x,142),find,Btn("Reset",()=>{search=budget="";platform="All stores";genre="All genres";players="Any players";look="Any visuals";pace="Any style";price="Any price";Changed();Page(1);}));
            if(searched&&offset>0)options.Children.Add(Btn("Prev",()=>{offset-=12;_=FindOnline();}));
            if(searched&&online.Count>0)options.Children.Add(Btn("Next",()=>{offset+=12;_=FindOnline();}));
            Add(Card(Col(Row(Spec("Graphics card",gpu,gpuOptions,308,x=>gpu=x),Spec("Processor",cpu,["Intel Core i3","Intel Core i5","Intel Core i7","Intel Core i9","Ryzen 3","Ryzen 5","Ryzen 7","Ryzen 9","Unknown"],260,x=>cpu=x),Spec("RAM · GB",ram,["4","8","12","16","24","32","48","64","128"],105,x=>ram=x),Spec("Free GB",disk,["10","25","50","100","250","500","1000"],105,x=>disk=x),Btn("Detect",()=>{Hardware();Page(1);})),
                Row(Filter(platform,"All stores",games.Select(x=>x.Store),x=>platform=x),Filter(genre,"All genres",games.Select(x=>x.Genre).Concat(["FPS","Horror","RPG","Sports","Strategy"]),x=>genre=x),Filter(players,"Any players",["Solo","Co-op","Multiplayer"],x=>players=x),Filter(look,"Any visuals",games.Select(x=>x.Look),x=>look=x),Filter(pace,"Any style",games.Select(x=>x.Pace),x=>pace=x)),
                options,Text("Steam searches online in USD. Epic and Roblox use local picks. Hardware stays on this device. Check CPU and GPU requirements manually.",16,"#FFD9D8"))),results);Update();
        }
    }
}
