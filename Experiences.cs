using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;

namespace Nexus.Aurora;

internal static partial class PlayData
{
    internal static List<(long Universe,PlayItem Item)> ParseExperiences(JsonElement root){
        var games=new List<(long Universe,PlayItem Item)>();
        var seen=new HashSet<long>();
        foreach(var group in root.GetProperty("searchResults").EnumerateArray()){
            if(!group.TryGetProperty("contentGroupType",out var type)||type.GetString()!="Game"||
                !group.TryGetProperty("contents",out var rows)||rows.ValueKind!=JsonValueKind.Array)continue;
            foreach(var r in rows.EnumerateArray()){
                if(!r.TryGetProperty("rootPlaceId",out var id)||!id.TryGetInt64(out long place)||place<=0||
                   !r.TryGetProperty("universeId",out var universe)||!universe.TryGetInt64(out long uid)||uid<=0||
                   !r.TryGetProperty("name",out var name)||string.IsNullOrWhiteSpace(name.GetString())||
                   !r.TryGetProperty("contentMaturity",out var rating)||rating.GetString() is not ("minimal" or "mild")||
                   r.TryGetProperty("isSponsored",out var ad)&&ad.ValueKind==JsonValueKind.True||!seen.Add(place))continue;
                games.Add((uid,new PlayItem(name.GetString()!,"Roblox",place.ToString(System.Globalization.CultureInfo.InvariantCulture),Summary:"Content maturity · "+rating.GetString(),Maturity:rating.GetString(),Playing:r.TryGetProperty("playerCount",out var count)&&count.TryGetInt32(out int users)?users:null)));
            }
        }
        return games;
    }
    internal static async Task<(List<PlayItem> Games,string? Next)> Experiences(string query,Guid session,string? cursor,CancellationToken cancel){
        string url="https://apis.roblox.com/search-api/omni-search?searchQuery="+Uri.EscapeDataString(query)+"&sessionId="+session+"&pageType=all";
        if(!string.IsNullOrEmpty(cursor))url+="&pageToken="+Uri.EscapeDataString(cursor);
        using var doc=JsonDocument.Parse(await Download(url,cancel));
        string? next=doc.RootElement.TryGetProperty("nextPageToken",out var token)?token.GetString():null;
        var entries=ParseExperiences(doc.RootElement).ToArray();
        var icons=new Dictionary<long,string>();
        if(entries.Length>0){
            try{
                string ids=string.Join(",",entries.Select(x=>x.Universe));
                using var thumbnails=JsonDocument.Parse(await Download("https://thumbnails.roblox.com/v1/games/icons?universeIds="+ids+"&size=150x150&format=Png&isCircular=false",cancel));
                foreach(var icon in thumbnails.RootElement.GetProperty("data").EnumerateArray()){
                    if(icon.GetProperty("state").GetString()=="Completed"&&icon.GetProperty("imageUrl").GetString() is string img&&
                       Uri.TryCreate(img,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host=="tr.rbxcdn.com")
                        icons[icon.GetProperty("targetId").GetInt64()]=img;
                }
            }catch(Exception e)when(e is IOException or System.Net.Http.HttpRequestException or KeyNotFoundException or JsonException or InvalidOperationException or TaskCanceledException){cancel.ThrowIfCancellationRequested();}
        }
        var metadata=new Dictionary<long,(string Genre,int? Max,int? Playing)>();
        if(entries.Length>0){
            try{
                var ids=string.Join(",",entries.Select(x=>x.Universe));
                using var games=JsonDocument.Parse(await Download("https://games.roblox.com/v1/games?universeIds="+ids,cancel));
                foreach(var game in games.RootElement.GetProperty("data").EnumerateArray()){
                    string category=game.TryGetProperty("genre_l1",out var categoryValue)?categoryValue.GetString()??"":"";
                    int? capacity=game.TryGetProperty("maxPlayers",out var cap)&&cap.TryGetInt32(out int maximum)?maximum:null;
                    int? playing=game.TryGetProperty("playing",out var play)&&play.TryGetInt32(out int active)?active:null;
                    metadata[game.GetProperty("id").GetInt64()]=(category,capacity,playing);
                }
            }catch(Exception e)when(e is IOException or System.Net.Http.HttpRequestException or KeyNotFoundException or JsonException or InvalidOperationException or TaskCanceledException){cancel.ThrowIfCancellationRequested();}
        }
        return (entries.Select(x=>{
            var meta=metadata.GetValueOrDefault(x.Universe);
            return x.Item with{Thumbnail=icons.GetValueOrDefault(x.Universe),Genre=meta.Genre??"",ServerSize=meta.Max,Playing=meta.Playing??x.Item.Playing};
        }).ToList(),next);
    }
}

public partial class Shell
{
    private sealed partial class Hub
    {
        bool experiences,byGenre=true;
        string experienceGenre="All genres",capacity="Any size",ordering="Best match",maturity="Minimal + mild";
        static readonly string[] categories=["All genres","Obby & Platformer","Simulation","Survival","Racing","Adventure","Action","Roleplay & Avatar Sim","Sports","Puzzle","Strategy","Party & Casual","RPG","Shooter"];
        string ExperienceTerm()=>!byGenre?experienceQuery.Trim():experienceGenre switch{
            "All genres"=>"popular","Obby & Platformer"=>"obby","Roleplay & Avatar Sim"=>"roleplay","Party & Casual"=>"party",_=>experienceGenre
        };
        bool FitsExperience(PlayItem g)=>g.Store=="Roblox"&&
            (experienceGenre=="All genres"||experienceGenre.Equals(g.Genre,StringComparison.OrdinalIgnoreCase))&&
            (maturity!="Minimal only"||g.Maturity=="minimal")&&
            (capacity switch{"1–6 players"=>g.ServerSize is >=1 and <=6,"7–16 players"=>g.ServerSize is >=7 and <=16,"17+ players"=>g.ServerSize>=17,_=>true});
        void BrowseBy(bool genres){if(genres!=byGenre){byGenre=genres;Page(1);}}
        string experienceQuery="",lastQuery="";
        List<PlayItem> experienceResults=new();
        DateTime nextLookup;
        Func<Task>? moreExperiences;
        Guid robloxSession;
        string? cursor;
        readonly Queue<PlayItem> experienceQueue=new();
        readonly HashSet<string> seenTokens=new();
        void SwitchFinder(bool enabled){
            if(experiences==enabled)return;
            experiences=enabled;Page(1);
        }
        void ExperienceFinder(){
            var rows=Col();
            var rendered=new Dictionary<string,Border>();
            var label=Text("",18,"#FFD7D2");
            var input=Field(experienceQuery,"Experience name",s=>experienceQuery=s,468);
            input.MaxLength=80;
            void Render(string message=""){
                rows.Children.Clear();
                string term=ExperienceTerm();
                bool cached=lastQuery!=""&&lastQuery.Equals(term,StringComparison.OrdinalIgnoreCase);
                var items=cached?experienceResults:PlayData.Catalog.Where(x=>x.Store=="Roblox"&&(byGenre||x.Name.Contains(term,StringComparison.OrdinalIgnoreCase))).ToList();
                if(byGenre){
                    items=items.Where(FitsExperience).ToList();
                    if(ordering=="Most playing")items=items.OrderByDescending(g=>g.Playing).ToList();
                    if(ordering=="A to Z")items=items.OrderBy(g=>g.Name).ToList();
                }
                label.Text=message!=""?message:cached?$"Roblox results   /   {items.Count} experiences":byGenre?"Local picks   /   Select Find games to browse Roblox":term==""?"Featured experiences":"Local matches   /   Press Enter to search Roblox";
                foreach(var game in items){
                    if(!rendered.TryGetValue(game.Key,out var row))rendered[game.Key]=row=GameRow(game,false);
                    rows.Children.Add(row);
                }
                if(cached&&(experienceQueue.Count>0||cursor!=null))rows.Children.Add(Btn("Load more experiences",()=>loadTask=Search(true)));
                if(items.Count==0)rows.Children.Add(Text(byGenre?(cached?"No verified matches. Try a broader genre or server size.":"Select Find games to search Roblox for this genre."):cached?"No matching minimal or mild experiences. Try a different name.":"No local matches. Try searching Roblox."));
            }
            moreExperiences=()=>Search(true);
            async Task Search(bool append=false){
                string term=ExperienceTerm();
                if(term==""||(!live&&!checkingStore)){Render();return;}
                if(lookup!=null)return;
                bool same=lastQuery.Equals(term,StringComparison.OrdinalIgnoreCase);
                if(append&&(!same||experienceQueue.Count==0&&cursor==null))return;
                if(!append&&same){Render();return;}
                bool fetchPage=!same||experienceQueue.Count==0;
                if(fetchPage&&DateTime.UtcNow<nextLookup){Render("Roblox is busy. Please try again shortly.");return;}
                using var request=new CancellationTokenSource();lookup=request;
                var ct=request.Token;
                label.Text=append?"Loading more experiences…":"Searching Roblox…";
                try{
                    if(fetchPage){
                        nextLookup=DateTime.UtcNow.AddSeconds(5);
                        var id=same?robloxSession:Guid.NewGuid();
                        var response=await PlayData.Experiences(term,id,same?cursor:null,ct);
                        ct.ThrowIfCancellationRequested();
                        if(!same){
                            foreach(var old in experienceResults)if(!opt.Saved.ContainsKey(old.Key))details.Remove(old.Key);
                            experienceResults.Clear();experienceQueue.Clear();seenTokens.Clear();rendered.Clear();
                            lastQuery=term;robloxSession=id;
                        }
                        var known=experienceResults.Select(g=>g.Id).ToHashSet();
                        foreach(var game in response.Games)if(known.Add(game.Id))experienceQueue.Enqueue(game);
                        cursor=!string.IsNullOrEmpty(response.Next)&&seenTokens.Add(response.Next)&&experienceQueue.Count>0?response.Next:null;
                    }
                    var incoming=experienceQueue.Take(append?4:8).ToList();
                    await Task.WhenAll(incoming.Where(x=>x.Thumbnail!=null).Select(async x=>{
                        try{
                            var bytes=await PlayData.Thumbnail(x,ct);ct.ThrowIfCancellationRequested();
                            details[x.Key]=new(null,null,null,"",bytes);
                        }catch(Exception ex)when(Recoverable(ex)){}
                    }));
                    ct.ThrowIfCancellationRequested();
                    foreach(var item in incoming){experienceQueue.Dequeue();experienceResults.Add(item);rendered.Remove(item.Key);}
                    Render();

                }catch(Exception e)when(Recoverable(e)){
                    if(!ct.IsCancellationRequested){
                        nextLookup=DateTime.UtcNow.AddSeconds(30);
                        Render("Roblox search is unavailable. Showing local matches. Try again in 30 seconds.");
                    }
                }finally{if(lookup==request)lookup=null;}
            }
            input.TextChanged+=(_,_)=>{lookup?.Cancel();lookup=null;Render();};
            input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_=Search();}};
            Add(Row(Btn("Game Finder",()=>BrowseBy(true),byGenre,195),Btn("Search by name",()=>BrowseBy(false),!byGenre,206)));
            if(byGenre){
                StackPanel Choice(string name,string selected,string[] values,Action<string> set,int width){
                    return Col(Text(name,16,"#FFBCB4"),Pick(selected,values,v=>{set(v);Render();},width));
                }
                Add(Card(Col(Row(
                    Choice("Genre",experienceGenre,categories,v=>{lookup?.Cancel();lookup=null;experienceGenre=v;},259),
                    Choice("Server capacity",capacity,["Any size","1–6 players","7–16 players","17+ players"],v=>capacity=v,195),
                    Choice("Content",maturity,["Minimal + mild","Minimal only"],v=>maturity=v,211),
                    Choice("Sort by",ordering,["Best match","Most playing","A to Z"],v=>ordering=v,196)),
                    Row(Btn("Find games",()=>loadTask=Search(),true,182),Btn("Reset",()=>{experienceGenre="All genres";capacity="Any size";ordering="Best match";maturity="Minimal + mild";Page(1);}),Text("Choose a genre to search Roblox. Server size is the maximum per session.",16,"#FFD7D2")))),label,rows);
            }else Add(Card(Col(Text("Roblox experiences",28,"#FFFFFF",true),
                Text("Search by name, then open the experience on Roblox. Your Roblox account settings apply.",17,"#FFD7D2"),
                Row(input,Btn("Search Roblox",()=>loadTask=Search(),true),Btn("Clear",()=>input.Clear())),
                Text("Search sends the title to Roblox. Results include minimal and mild experiences only.",16,"#FFD9D8"))),label,rows);
            Render();
        }
        internal async Task VerifyLiveExperiences(string report){
            checkingStore=true;SwitchFinder(true);host.UpdateLayout();
            var genreBox=VisualDescendants(body).OfType<ComboBox>().First(b=>b.Items.Contains("Obby & Platformer"));
            genreBox.SelectedItem="Obby & Platformer";
            var button=VisualDescendants(body).OfType<Button>().First(b=>b.Content as string=="Find games");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loadTask;host.Capture(report+".liveRoblox.png");
            File.AppendAllText(report,$"Genre matches {experienceResults.Count(FitsExperience)}, capacity available {experienceResults.Count(g=>g.ServerSize.HasValue)}. Roblox live: "+experienceResults.Count+" results, "+experienceResults.Count(g=>details.ContainsKey(g.Key))+" images. "+VisualDescendants(body).OfType<TextBlock>().FirstOrDefault(t=>t.Text.StartsWith("Roblox search"))?.Text+"\n");
            checkingStore=false;SwitchFinder(false);Return();
        }
        internal void VerifyExperiences(string report){
            using var doc=JsonDocument.Parse("""{"searchResults":[{"contentGroupType":"Game","contents":[{"name":"Sample","rootPlaceId":9876543210,"universeId":42,"contentMaturity":"minimal"},{"name":"Ad","rootPlaceId":21,"universeId":10,"contentMaturity":"minimal","isSponsored":true},{"name":"Restricted","rootPlaceId":22,"universeId":11,"contentMaturity":"restricted"}]}]}""");
            var parsed=PlayData.ParseExperiences(doc.RootElement);
            if(parsed.Count!=1||parsed[0].Item.Link!="https://www.roblox.com/games/9876543210")throw new InvalidDataException("Experience lookup");
            platform="All stores";price="Paid";budget="5";search="Portal";Page(1);SwitchFinder(true);host.UpdateLayout();
            var controls=VisualDescendants(body).OfType<TextBlock>().Select(t=>t.Text).ToList();
            if(!controls.Contains("Natural Disaster Survival")||controls.Contains("Budget · USD")||controls.Contains("Store page"))throw new InvalidDataException("Roblox view");
            host.Capture(report+".experiences.png");
            if(VisualDescendants(body).OfType<TextBox>().Any())throw new InvalidDataException("Unexpected text input");
            experienceGenre="Obby & Platformer";capacity="7–16 players";maturity="Minimal only";
            var sample=parsed[0].Item with{Genre=experienceGenre,ServerSize=16};
            if(!FitsExperience(sample)||FitsExperience(sample with{ServerSize=17})||FitsExperience(sample with{Genre="Racing"})||FitsExperience(sample with{Maturity="mild"}))throw new InvalidDataException("Genre filters");
            experienceGenre="All genres";capacity="Any size";maturity="Minimal + mild";
            BrowseBy(false);host.UpdateLayout();
            if(!VisualDescendants(body).OfType<TextBox>().Any())throw new InvalidDataException("Missing name input");
            BrowseBy(true);SwitchFinder(false);host.UpdateLayout();
            if(search!="Portal"||budget!="5"||price!="Paid"||PlayData.Catalog.Any(x=>x.Store=="Roblox"&&Match(x)))throw new InvalidDataException("Store filters");
            search=budget="";price="Any price";
            File.AppendAllText(report,"PASS Roblox genre, capacity, maturity, name search, experience links, filtering and PC state restoration\n");
        }
    }
}
