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
        ScrollViewer? finderScroll;
        readonly Queue<PlayItem> pending=new();
        bool exhausted;
        Task loadTask=Task.CompletedTask;
        bool scrollIntent;
        void ScrollFinder(object sender,ScrollChangedEventArgs e){
            if(!scrollIntent||e.ExtentHeightChange!=0||e.ViewportHeightChange!=0||page!=1||sender!=finderScroll||e.OriginalSource!=sender||e.VerticalChange<=0||lookup!=null||e.VerticalOffset+e.ViewportHeight<e.ExtentHeight-340)return;
            scrollIntent=false;
            if(experiences){if(moreExperiences!=null)loadTask=moreExperiences();return;}
            if(!exhausted&&platform!="Epic")loadTask=FindOnline(true);
        }
        void ClearFeed(){
            lookup?.Cancel();lookup=null;pending.Clear();online.Clear();offset=0;
            searched=false;exhausted=false;searchStatus="";
            foreach(var key in details.Keys.Where(k=>!opt.Saved.ContainsKey(k)).ToArray())details.Remove(key);
        }
        async Task FindOnline(bool append=false){
            if(experiences||(!live&&!checkingStore)||page!=1||platform=="Epic")return;
            if(budget!=""&&Number(budget)==null){note.Text="Enter a valid budget in US dollars.";return;}
            if(!append){ClearFeed();renderResults?.Invoke();finderScroll?.ScrollToTop();}
            if(lookup!=null||exhausted)return;
            using var request=new CancellationTokenSource();lookup=request;
            var ct=request.Token;
            try{
                note.Text=append?"Loading more Steam games…":"Searching the Steam store…";
                int failed=0;
                if(pending.Count==0){
                    var items=await PlayData.Search(search,genre,players,look,pace,price,offset,ct);
                    ct.ThrowIfCancellationRequested();
                    var known=online.Select(x=>x.Key).ToHashSet();
                    foreach(var item in items)if(known.Add(item.Key))pending.Enqueue(item);
                    offset++;
                    exhausted=pending.Count==0;
                }
                searched=true;
                var batch=pending.Take(append?3:9).ToList();
                async Task LoadItem(PlayItem game){
                    if(details.TryGetValue(game.Key,out var existing)&&existing.Image!=null)return;
                    try{
                        var data=await PlayData.Fetch(game,ct);
                        ct.ThrowIfCancellationRequested();details[game.Key]=data;
                    }catch(Exception e)when(Recoverable(e)){
                        ct.ThrowIfCancellationRequested();failed++;
                        if(game.Thumbnail!=null){
                            try{
                                var bytes=await PlayData.Thumbnail(game,ct);
                                ct.ThrowIfCancellationRequested();details[game.Key]=new(null,null,null,"",bytes);
                            }catch(Exception imageError)when(Recoverable(imageError)){}
                        }
                    }
                }
                foreach(var group in batch.Chunk(3)){
                    note.Text=$"Loading prices and covers   ·   {online.Count} games loaded";
                    await Task.WhenAll(group.Select(LoadItem));ct.ThrowIfCancellationRequested();
                    foreach(var game in group){pending.Dequeue();online.Add(game);}
                    searchStatus="Steam live   /   US prices";renderResults?.Invoke();
                }
                note.Text=failed>0?$"{failed} listings missing details. Check the store for current prices.":exhausted?"End of Steam results.":"Scroll down for more games.";
                searchStatus=exhausted?"End of results":"Steam live   /   US prices";
            }catch(Exception e)when(Recoverable(e)){
                if(ct.IsCancellationRequested)return;
                if(checkingStore)throw;
                note.Text="Steam is unavailable. Try again when connected.";
                searchStatus="Steam request failed";
            }finally{
                if(lookup==request){lookup=null;renderResults?.Invoke();}
            }
        }

        bool checkingStore;
        public async Task CheckSearch(string report){
            checkingStore=true;budget="";platform="Steam";search="Portal";Page(1);
            await FindOnline();
            if(!online.Any(x=>x.Id=="400")||!details.ContainsKey("Steam:400"))throw new InvalidOperationException("Live finder failed "+searchStatus+" "+online.Count+" "+details.Count+" "+page);
            host.Capture(report+".steam.png");
            var listed=VisualDescendants(body).OfType<TextBlock>().Select(t=>t.Text).ToArray();
            if(details["Steam:400"].Price is decimal portalPrice&&!listed.Any(s=>s.Contains("US $"+portalPrice.ToString("0.00"))))throw new InvalidDataException("Visible price");
            int initial=online.Count;
            scrollIntent=true;finderScroll!.ScrollToEnd();await host.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await loadTask;
            if(online.Count!=initial+3||online.Select(x=>x.Key).Distinct().Count()!=online.Count||finderScroll.VerticalOffset==0)throw new InvalidOperationException("Scroll failed to append distinct games");
            int resting=online.Count;await Task.Delay(750);if(online.Count!=resting||lookup!=null)throw new InvalidOperationException("Idle fetch");
            var second=await PlayData.Search("Portal","All genres","Any players","Any visuals","Any style","Any price",1,default);
            if(!second.Any(g=>!online.Any(x=>x.Id==g.Id)))throw new InvalidOperationException("Duplicate Steam page");
            File.AppendAllText(report,$"PASS scrolled from {initial} to {online.Count} Steam games, {details.Values.Count(d=>d.Price!=null)} prices and {details.Values.Count(d=>d.Image!=null)} covers; distinct next page\n");
            library=await Task.Run(PlayData.Installed);
            scanned=true;Page(2);await Task.Delay(400);host.Capture(report+".library.png");
            File.AppendAllText(report,"PASS live finder UI and local scan: "+library.Count+" installed listings, "+covers.Count+" images loaded\n");
            checkingStore=false;Return();
        }
        void Finder(){
            Add(Row(Btn("PC games",()=>SwitchFinder(false),!experiences,176),Btn("Roblox experiences",()=>SwitchFinder(true),experiences,245)));
            if(experiences){ExperienceFinder();return;}
            if(cpu==""&&ram=="")Hardware();
            var results=Col();
            var cards=new Dictionary<string,Border>();
            bool liveCards=false;
            var heading=Text("",18,"#FFD7D2");
            void Update(){
                if(!searched||!liveCards){cards.Clear();results.Children.Clear();}
                liveCards=searched;
                if(results.Children.Count==0)results.Children.Add(heading);
                if(new[]{ram,disk,budget}.Any(x=>x!=""&&Number(x)==null)){results.Children.Clear();results.Children.Add(Text("Enter positive numbers using a decimal point."));return;}
                var games=online.Where(x=>{
                    var p=details.GetValueOrDefault(x.Key)?.Price;
                    return (budget==""||p!=null&&Number(budget)>=(double)p.Value)&&(price!="Paid"||p>0)&&(price!="Free"||p==0);
                }).Concat(PlayData.Catalog.Where(x=>!searched||x.Store!="Steam").Where(Match)).DistinctBy(x=>x.Key).ToList();
                heading.Text=(platform=="Epic"?"Curated Epic games":searchStatus==""?"Curated picks   /   Scroll down or select Find games":searchStatus)+$"   ·   {games.Count} matches";
                if(cards.Count>games.Count||!games.Take(cards.Count).Select(g=>g.Key).SequenceEqual(cards.Keys)){
                    cards.Clear();results.Children.Clear();results.Children.Add(heading);
                }
                while(results.Children.Count>cards.Count+1)results.Children.RemoveAt(results.Children.Count-1);
                foreach(var game in games){
                    if(cards.ContainsKey(game.Key))continue;
                    var row=GameRow(game,false);cards.Add(game.Key,row);results.Children.Add(row);
                }
                if(games.Count==0)results.Children.Add(Text("Try broader filters. Budgets exclude missing prices."));
                if(!exhausted&&platform!="Epic")
                    results.Children.Add(lookup!=null?Text("Loading prices and artwork…"):Btn("Load more games",()=>loadTask=FindOnline(true)));
            }
            void Changed(){
                ClearFeed();note.Text="";Update();
            }
            ComboBox Filter(string value,string label,IEnumerable<string> options,Action<string> save,int width=185)=>Pick(value,options.Distinct().Prepend(label),v=>{save(v);Changed();},width);
            StackPanel Input(string label,string value,int width,Action<string> save)=>Col(Text(label,16,"#FFC8C0"),Field(value,label,v=>{save(v);Changed();},width));
            renderResults=Update;var games=PlayData.Catalog.Where(x=>x.Store!="Roblox").ToArray();
            StackPanel Spec(string label,string choice,IEnumerable<string> options,int width,Action<string> select){
                var current=choice==""?"Unknown":choice;
                return Col(Text(label,16,"#FFC8C0"),Pick(current,options.Prepend(current).Distinct(),s=>{select(s=="Unknown"?"":s);Update();},width));
            }
            var gpuOptions=new[]{"RTX 5090","RTX 5080","RTX 5070 Ti","RTX 5070","RTX 5060 Ti","RTX 5060","RTX 5050","RTX 4090","RTX 4080","RTX 4070 Ti","RTX 4070","RTX 4060 Ti","RTX 4060","RTX 4050","RTX 3090","RTX 3080","RTX 3070","RTX 3060 Ti","RTX 3060","RTX 3050","RTX 2080","RTX 2070","RTX 2060","GTX 1660","GTX 1650","GTX 1080","GTX 1060","GTX 1050","RX 9070","RX 7900","RX 7800","RX 7700","RX 7600","RX 6700","RX 6600","Intel Arc","Integrated","Unknown"};
            bool curated=platform=="Epic";
            var find=Btn(curated?"Filter picks":"Find games",()=>{offset=0;if(!curated)_=FindOnline();else Update();},true,154);
            var title=Input("Game title",search,250,x=>search=x);
            title.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter&&!curated){offset=0;_=FindOnline();}};
            var options=Row(title,Input("Budget · USD",budget,120,x=>budget=x),Filter(price,"Any price",["Free","Paid"],x=>price=x,142),find,Btn("Reset",()=>{search=budget="";platform="All stores";genre="All genres";players="Any players";look="Any visuals";pace="Any style";price="Any price";Changed();Page(1);}));


            Add(Card(Col(Row(Spec("Graphics card",gpu,gpuOptions,308,x=>gpu=x),Spec("Processor",cpu,["Intel Core i3","Intel Core i5","Intel Core i7","Intel Core i9","Ryzen 3","Ryzen 5","Ryzen 7","Ryzen 9","Unknown"],260,x=>cpu=x),Spec("RAM · GB",ram,["4","8","12","16","24","32","48","64","128"],105,x=>ram=x),Spec("Free GB",disk,["10","25","50","100","250","500","1000"],105,x=>disk=x),Btn("Detect",()=>{Hardware();Page(1);})),
                Row(Pick(platform,["All stores","Steam","Epic"],x=>{platform=x;ClearFeed();Page(1);}),Filter(genre,"All genres",games.Select(x=>x.Genre).Concat(["FPS","Horror","RPG","Sports","Strategy"]),x=>genre=x),Filter(players,"Any players",["Solo","Co-op","Multiplayer"],x=>players=x),Filter(look,"Any visuals",games.Select(x=>x.Look),x=>look=x),Filter(pace,"Any style",games.Select(x=>x.Pace),x=>pace=x)),
                options,Text("Steam searches online in USD. Epic uses local picks. Hardware stays on this device. Check CPU and GPU requirements manually.",16,"#FFD9D8"))),results);Update();
        }
    }
}
