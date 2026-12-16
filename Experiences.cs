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
                games.Add((uid,new PlayItem(name.GetString()!,"Roblox",place.ToString(System.Globalization.CultureInfo.InvariantCulture),Summary:"Content maturity · "+rating.GetString())));
            }
        }
        return games;
    }
    internal static async Task<List<PlayItem>> Experiences(string query,CancellationToken cancel){
        string url="https://apis.roblox.com/search-api/omni-search?searchQuery="+Uri.EscapeDataString(query)+"&sessionId="+Guid.NewGuid()+"&pageType=all";
        using var doc=JsonDocument.Parse(await Download(url,cancel));
        var entries=ParseExperiences(doc.RootElement).Take(24).ToArray();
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
        return entries.Select(x=>x.Item with{Thumbnail=icons.GetValueOrDefault(x.Universe)}).ToList();
    }
}

public partial class Shell
{
    private sealed partial class Hub
    {
        bool experiences;
        string experienceQuery="",lastQuery="";
        List<PlayItem> experienceResults=new();
        DateTime nextLookup;
        void SwitchFinder(bool enabled){
            if(experiences==enabled)return;
            experiences=enabled;Page(1);
        }
        void ExperienceFinder(){
            var rows=Col();
            var label=Text("",18,"#FFD7D2");
            var input=Field(experienceQuery,"Experience name",s=>experienceQuery=s,468);
            input.MaxLength=80;
            void Render(string message=""){
                rows.Children.Clear();
                string term=experienceQuery.Trim();
                bool cached=lastQuery!=""&&lastQuery.Equals(term,StringComparison.OrdinalIgnoreCase);
                var items=cached?experienceResults:PlayData.Catalog.Where(x=>x.Store=="Roblox"&&x.Name.Contains(term,StringComparison.OrdinalIgnoreCase)).ToList();
                label.Text=message!=""?message:cached?$"Roblox results   /   {items.Count} experiences":term==""?"Featured experiences":"Local matches   /   Press Enter to search Roblox";
                foreach(var game in items)rows.Children.Add(GameRow(game,false));
                if(items.Count==0)rows.Children.Add(Text(cached?"No matching minimal or mild experiences. Try a different name.":"No local matches. Try searching Roblox."));
            }
            async Task Search(){
                string term=experienceQuery.Trim();
                if(term==""||(!live&&!checkingStore)){Render();return;}
                if(lookup!=null)return;
                if(lastQuery.Equals(term,StringComparison.OrdinalIgnoreCase)){Render();return;}
                if(DateTime.UtcNow<nextLookup){Render("Please wait a moment before searching again.");return;}
                nextLookup=DateTime.UtcNow.AddSeconds(5);
                using var request=new CancellationTokenSource();lookup=request;
                var ct=request.Token;
                label.Text="Searching Roblox…";
                try{
                    var found=await PlayData.Experiences(term,ct);
                    ct.ThrowIfCancellationRequested();
                    experienceResults=found;lastQuery=term;Render();
                    foreach(var batch in found.Where(x=>x.Thumbnail!=null).Chunk(3)){
                        await Task.WhenAll(batch.Select(async x=>{
                            try{
                                var bytes=await PlayData.Thumbnail(x,ct);ct.ThrowIfCancellationRequested();
                                details[x.Key]=new(null,null,null,"",bytes);
                            }catch(Exception ex)when(Recoverable(ex)){}
                        }));
                        ct.ThrowIfCancellationRequested();
                    }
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
            Add(Card(Col(Text("Roblox experiences",28,"#FFFFFF",true),
                Text("Search by name, then open the experience on Roblox. Your Roblox account settings apply.",17,"#FFD7D2"),
                Row(input,Btn("Search Roblox",()=>loadTask=Search(),true),Btn("Clear",()=>input.Clear())),
                Text("Search sends the title to Roblox. Results include minimal and mild experiences only.",16,"#FFD9D8"))),label,rows);
            Render();
        }
        internal async Task VerifyLiveExperiences(string report){
            checkingStore=true;SwitchFinder(true);host.UpdateLayout();
            var box=VisualDescendants(body).OfType<TextBox>().First();
            box.Text="obby";
            var button=VisualDescendants(body).OfType<Button>().First(b=>b.Content as string=="Search Roblox");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loadTask;host.Capture(report+".liveRoblox.png");
            File.AppendAllText(report,"Roblox live: "+experienceResults.Count+" results, "+experienceResults.Count(g=>details.ContainsKey(g.Key))+" images. "+VisualDescendants(body).OfType<TextBlock>().FirstOrDefault(t=>t.Text.StartsWith("Roblox search"))?.Text+"\n");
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
            SwitchFinder(false);host.UpdateLayout();
            if(search!="Portal"||budget!="5"||price!="Paid"||PlayData.Catalog.Any(x=>x.Store=="Roblox"&&Match(x)))throw new InvalidDataException("Store filters");
            search=budget="";price="Any price";
            File.AppendAllText(report,"PASS isolated Roblox picker, experience links, filtering and PC state restoration\n");
        }
    }
}
