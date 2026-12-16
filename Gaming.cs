using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Input;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Globalization;
using FilePath=System.IO.Path;
using XY=System.Windows.Point;
using VectorPath=System.Windows.Shapes.Path;

namespace Nexus.Aurora;

public partial class Shell
{
    private static bool? motionChoice;
    private static bool MotionEnabled=>motionChoice??SystemParameters.ClientAreaAnimation;
    private Hub? hub;
    private void StartHub(){
        var original=(UIElement)Content;
        foreach(var element in VisualDescendants(original))if(element is Button b)WireButton(b);
        Content=null;
        var root=new Grid{ClipToBounds=true};root.Children.Add(original);
        hub=new Hub(this,original,connected);
        root.Children.Add(hub);Content=root;
        hub.Start();
    }
    private void OpenGaming()=>hub?.Page(-1);
    internal async Task VerifySteam(string report){
        var items=await PlayData.Search("Portal","All genres","Any players","Any visuals","Any style","Any price",0,default);
        var portal=items.First(x=>x.Id=="400");
        var data=await PlayData.Fetch(portal);
        if(data.Image==null||data.Price==null)throw new IOException("Missing Steam data");
        await hub!.CheckSearch(report);
        File.AppendAllText(report,$"PASS Steam search: {items.Count} titles, {portal.Name}, {data.Image.Length} cover bytes, USD {data.Price}\n");
    }
    internal async Task TestHub(string path){
        StartHub();hub!.Verify(path);await hub.VerifyMotion(path);if(Environment.GetEnvironmentVariable("AVEN_TEST_ROBLOX")=="1")await hub.VerifyLiveExperiences(path); File.AppendAllText(path,"\nPASS Aven selector, eight Gaming page layouts, isolated finder, launcher URI checks and DNS return\n");
    }
    private sealed partial class Hub : Viewbox
    {
        readonly Shell host;
        readonly UIElement dns;
        readonly bool live;
        readonly PlayOptions opt;
        readonly string file=FilePath.Combine(Program.Data,"gaming-v1.json");
        readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
        readonly Grid stage=new(){Width=1440,Height=870};
        readonly TextBlock note=Text("",17,"#FFBEB7");
        readonly StackPanel body=new();
        readonly string[] pages={"Dashboard","Game Finder","Game Launcher","Aim Trainer","Gaming Mode","Performance","Favorites","Settings"};
        readonly string[] icons={"M3,3H10V10H3Z M14,3H21V10H14Z M3,14H10V21H3Z M14,14H21V21H14Z","M17,17L22,22 M18,10A8,8 0 1 1 2,10A8,8 0 1 1 18,10Z","M6,3L21,12L6,21Z","M12,1V7 M12,17V23 M1,12H7 M17,12H23 M20,12A8,8 0 1 1 4,12A8,8 0 1 1 20,12Z","M4,7Q5,4 9,6H15Q19,4 20,7L23,18Q22,22 17,16H7Q2,22 1,18Z M5,11H11 M8,8V14 M16,12H17 M18,9H19","M1,12H6L10,3L14,21L18,12H23","M12,21L3,12C-3,3 8,0 12,7C16,0 27,3 21,12Z","M2,6H22 M2,17H22 M7,3V9 M16,14V20"};
        int page=-2;
        bool blocked,scanned,scanning;
        List<PlayItem> library=new();
        Dictionary<string,PlayData.Details> details=new();
        Action? refresh;
        Action? stop;
        readonly List<double> samples=new();
        long lastTime,lastIdle;
        string cpu="",gpu="",ram="",disk="";
        string search="",platform="All stores",genre="All genres",players="Any players",look="Any visuals",pace="Any style",price="Any price",budget="";
        static Brush Ink(string s)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
        static LinearGradientBrush Fade(string a,string b)=>new((Color)ColorConverter.ConvertFromString(a),(Color)ColorConverter.ConvertFromString(b),22);
        static TextBlock Text(string s,double size=19,string color="#FFF8F8",bool bold=false)=>new(){Text=s,FontSize=size,Foreground=Ink(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6),VerticalAlignment=VerticalAlignment.Center};
        static StackPanel Row(params UIElement[] items){var r=new StackPanel{Orientation=Orientation.Horizontal};foreach(var item in items)r.Children.Add(item);return r;}
        static StackPanel Col(params UIElement[] items){var r=new StackPanel();foreach(var item in items)r.Children.Add(item);return r;}
        static Border Card(UIElement content,double w=double.NaN,string a="#720B14",string b="#160508")=>new(){Background=Fade(a,b),CornerRadius=new CornerRadius(22),BorderBrush=Ink("#96212B"),BorderThickness=new Thickness(1),Padding=new Thickness(22,16,22,18),Margin=new Thickness(0,0,15,16),Child=content,Width=w};
        static VectorPath Icon(string d,int size=23,string color="#FFDCD7")=>new(){Data=Geometry.Parse(d),Stroke=Ink(color),StrokeThickness=2,Stretch=Stretch.Uniform,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Width=size,Height=size,Margin=new Thickness(0,0,14,0)};
        bool Animate=>opt.FollowWindowsMotion?SystemParameters.ClientAreaAnimation:opt.Motion;
        Button Btn(string s,Action click,bool primary=false,double w=double.NaN,int icon=-1){
            if(double.IsNaN(w))w=Math.Ceiling(new FormattedText(s,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),18,Brushes.White,1).Width)+40;
            var scale=new ScaleTransform();
            var b=new Button{Content=icon<0?s:Row(Icon(icons[icon]),Text(s,19)),Width=w,MinHeight=46,Padding=new Thickness(15,6,15,6),Margin=new Thickness(0,4,10,5),Foreground=Brushes.White,Background=primary?Fade("#FF2333","#AB0012"):Fade("#951020","#45070A"),BorderBrush=Ink("#BE2A31"),FontSize=18,Cursor=Cursors.Hand,RenderTransformOrigin=new XY(.5,.5),RenderTransform=scale};
            System.Windows.Automation.AutomationProperties.SetName(b,s);
            void MoveTo(double value){if(!Animate)return;foreach(var prop in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty})scale.BeginAnimation(prop,new DoubleAnimation(value,TimeSpan.FromMilliseconds(value<1?75:210)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});}
            void Feedback(bool down=false){
                bool hot=b.IsEnabled&&(b.IsMouseOver||b.IsKeyboardFocused);
                MoveTo(down?.964:hot?1.022:1);
                if(b.Template?.FindName("Light",b) is Border light){
                    double amount=down?.36:hot?.21:0;
                    if(Animate)light.BeginAnimation(OpacityProperty,new DoubleAnimation(amount,TimeSpan.FromMilliseconds(down?65:hot?165:250)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
                    else {light.BeginAnimation(OpacityProperty,null);light.Opacity=amount;}
                }
            }
            b.MouseEnter+=(_,_)=>Feedback();b.MouseLeave+=(_,_)=>Feedback();
            b.GotKeyboardFocus+=(_,_)=>Feedback();b.LostKeyboardFocus+=(_,_)=>Feedback();
            b.PreviewMouseLeftButtonDown+=(_,_)=>Feedback(true);b.PreviewMouseLeftButtonUp+=(_,_)=>Feedback();
            b.PreviewKeyDown+=(_,e)=>{if(e.Key is Key.Space or Key.Enter)Feedback(true);};
            b.PreviewKeyUp+=(_,_)=>Feedback();
            b.Click+=(_,_)=>click();return b;
        }
        static ComboBox Pick(string selected,IEnumerable<string> options,Action<string> set,double w=185){
            var box=new ComboBox{ItemsSource=options.ToArray(),SelectedItem=selected,Width=w,Height=46,FontSize=18,Margin=new Thickness(0,5,12,8)};
            box.SelectionChanged+=(_,_)=>{if(box.SelectedItem is string s)set(s);};return box;
        }
        static TextBox Field(string s,string label,Action<string> set,double w){
            var t=new TextBox{Text=s,ToolTip=label,Width=w,Height=46,FontSize=17,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,5,12,8)};
            System.Windows.Automation.AutomationProperties.SetName(t,label);t.TextChanged+=(_,_)=>set(t.Text);return t;
        }
        public Hub(Shell shell,UIElement original,bool connected){
            host=shell;dns=original;live=connected;Child=stage;BackgroundSetup();
            Resources["TrackInk"]=Ink("#180406");Resources["ThumbInk"]=Ink("#CF2835");
            Resources["ControlSurface"]=Ink("#370609");Resources["ControlStroke"]=Ink("#BA2732");
            Resources["AccentInk"]=Ink("#FFB0A4");Resources["ShineInk"]=Ink("#FFBBAA");
            Resources[SystemColors.HighlightBrushKey]=Ink("#A90015");
            try{opt=live?LocalStore.Read<PlayOptions>(file)??new():new();
                if(opt.Discoveries==null||opt.Manual==null||opt.History==null||opt.Recent==null||opt.Saved==null)throw new InvalidDataException();}
            catch(Exception ex) when(ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException){opt=new();blocked=true;}
            motionChoice=opt.FollowWindowsMotion?null:opt.Motion;
            timer.Tick+=(_,_)=>{if(host.WindowState!=WindowState.Minimized)refresh?.Invoke();};
            shell.Closed+=(_,_)=>{launcherWait?.Cancel();launcherWait?.Dispose();stop?.Invoke();timer.Stop();};
        }
        void BackgroundSetup(){
            stage.Background=Fade("#070506","#390206");ClipToBounds=true;
        }
        void Save(){
            if(!live)return;
            if(blocked){note.Text="Your previous gaming file could not be read. Changes are temporary.";return;}
            try{LocalStore.Write(file,opt);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){note.Text="Could not save your gaming preferences.";}
        }
        public void Start(){if(opt.Start=="Aven DNS")Return();else Page(opt.Start=="Aven Gaming"?0:-1);}
        void Reset(){
            EndReveal();
            lookup?.Cancel();lookup=null;moreExperiences=null;finderScroll=null;renderResults=null;stop?.Invoke();stop=null;refresh=null;timer.Stop();body.Children.Clear();stage.Children.Clear();
            if(body.Parent is ScrollViewer old)old.Content=null;
            if(note.Parent is Panel panel)panel.Children.Remove(note);
            note.Text=blocked?"Gaming preferences unavailable. Changes are temporary.":"";
        }
        void Return(){Reset();page=-2;if(Parent is Grid panel)panel.Background=null;Visibility=Visibility.Collapsed;dns.Visibility=Visibility.Visible;host.Title="Aven DNS";host.ShowPage(0);}
        static Canvas Art(bool play){
            var c=new Canvas{Width=460,Height=155,ClipToBounds=true};
            for(int i=0;i<19;i++){
                var wave=new VectorPath{Data=Geometry.Parse("M-12,112 C145,215 294,-36 470,47"),Stroke=Fade(play?"#FF402D":"#E61626",play?"#FF594C":"#FF7766"),StrokeThickness=1.5,Opacity=.28+i*.025};
                Canvas.SetTop(wave,i*3-28);c.Children.Add(wave);
            }
            var art=Icon(play?"M4,7Q5,4 9,6H15Q19,4 20,7L23,18Q22,22 17,16H7Q2,22 1,18Z M5,11H11 M8,8V14 M16,12H17 M18,9H19":"M2,4H22V10H2Z M2,14H22V20H2Z M6,7H7 M6,17H7",145,play?"#FFBCB0":"#FFAAA3");
            art.StrokeThickness=5;art.Fill=Ink("#DA200103");art.RenderTransformOrigin=new XY(.5,.5);art.RenderTransform=new RotateTransform(-12);
            Canvas.SetLeft(art,154);c.Children.Add(art);return c;
        }
        public void Page(int index){
            Reset();page=index;
            if(Parent is Grid panel){
                var split=new LinearGradientBrush{StartPoint=new System.Windows.Point(0,0),EndPoint=new System.Windows.Point(1,0)};
                split.GradientStops.Add(new GradientStop(Color.FromRgb(4,20,49),.5));
                split.GradientStops.Add(new GradientStop(Color.FromRgb(38,8,21),.5));
                panel.Background=index<0?split:Ink("#080303");
            }
            Visibility=Visibility.Visible;dns.Visibility=Visibility.Collapsed;host.Title=index<0?"Aven":"Aven Gaming";
            if(index<0){SplitMenu();return;}
            var side=Col(Text("Aven",39,"#FFFFFF",true),Text("G A M I N G",17,"#FF908C",true));
            side.Margin=new Thickness(22,30,16,0);side.VerticalAlignment=VerticalAlignment.Top;
            for(int j=0;j<pages.Length;j++){int n=j;var button=Btn(pages[j],()=>Page(n),index==j,230,j);button.HorizontalContentAlignment=HorizontalAlignment.Left;button.Height=55;if(j==0)button.Margin=new Thickness(0,40,0,5);side.Children.Add(button);}
            var menuButton=Btn("Menu",()=>Page(-1),true,230);
            menuButton.Height=55;menuButton.HorizontalAlignment=HorizontalAlignment.Left;
            menuButton.VerticalAlignment=VerticalAlignment.Bottom;menuButton.Margin=new Thickness(22,0,0,25);

            stage.Children.Add(new Border{Width=276,Background=Fade("#5F0710","#0A0304"),HorizontalAlignment=HorizontalAlignment.Left,Child=side});stage.Children.Add(menuButton);
            var main=new Grid{Margin=new Thickness(315,26,22,18)};
            main.Children.Add(new Border{Child=Row(Icon(icons[index],39,"#FF7A72"),Text(pages[index],39,"#FFFFFF",true)),VerticalAlignment=VerticalAlignment.Top});
            var scroll=new ScrollViewer{Content=body,Margin=new Thickness(0,86,0,48),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            main.Children.Add(scroll);note.VerticalAlignment=VerticalAlignment.Bottom;main.Children.Add(note);stage.Children.Add(main);
            if(index==1){
                finderScroll=scroll;scrollIntent=false;scroll.ScrollChanged+=ScrollFinder;
                scroll.PreviewMouseWheel+=(_,e)=>scrollIntent=e.Delta<0;
                scroll.PreviewKeyDown+=(_,e)=>scrollIntent=e.Key is Key.Down or Key.PageDown or Key.End or Key.Space;
                scroll.PreviewMouseDown+=(_,_)=>scrollIntent=true;
                scroll.PreviewMouseMove+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)scrollIntent=true;};
                scroll.PreviewTouchMove+=(_,_)=>scrollIntent=true;
            }
            if(Animate)main.BeginAnimation(OpacityProperty,new DoubleAnimation(.36,1,TimeSpan.FromMilliseconds(225)));
            switch(index){case 0:Home();break;case 1:Finder();break;case 2:Launcher();break;case 3:Trainer();break;case 4:Mode();break;case 5:Performance();break;case 6:Favorites();break;case 7:Settings();break;}
            if(refresh!=null){refresh();timer.Start();}
            if(live && opt.Scan && !scanned && !scanning && index is 0 or 2)_=Scan();
        }
        void Add(params UIElement[] children){foreach(var child in children)body.Children.Add(child);}
        Border Metric(string label,string value)=>Card(Col(Text(label,18,"#FFD8D8"),Text(value,28,"#FFFAFA",true)),342);
        void Home(){
            Add(Card(Row(Col(Text("YOUR LIBRARY",16,"#FFDBDA",true),Text("Ready to play?",40,"#FFFFFF",true),Row(Btn("Open launcher",()=>Page(2),true),Btn("Find a game",()=>Page(1)))),Art(true)),double.NaN,"#AC0016","#290103"),
                Row(Metric("Library entries",scanned||opt.Manual.Count>0?AllGames().Count().ToString():"Not scanned"),Metric("Favorites",opt.Saved.Count.ToString()),Metric("Training sessions",opt.History.Count.ToString())),
                Text("Recently launched",24,"#FFFFFF",true));
            if(opt.Recent.Count==0)Add(Card(Text("Launch a game from your library to see it here.")));
            foreach(var item in opt.Recent.Take(2))Add(GameRow(item,true));
            var status=Text("");refresh=()=>status.Text=LiveSummary();
            Add(Card(Col(status,Row(Btn("Performance",()=>Page(5)),Btn("Aim Trainer",()=>Page(3)),Btn("Gaming Mode",()=>Page(4))))));
        }
        string LiveSummary(){
            var m=PlayData.Read();double usage=lastTime>0 && m.Time>lastTime?100d*(1-(double)(m.Idle-lastIdle)/(m.Time-lastTime)):-1;
            lastTime=m.Time;lastIdle=m.Idle;
            if(usage>=0){samples.Add(Math.Clamp(usage,0,100));if(samples.Count>60)samples.RemoveAt(0);}
            return $"CPU  {(usage<0?"…":usage.ToString("F0")+"%")}      RAM  {m.Used:F1} / {m.Total:F1} GB      Gaming mode  {(host.session.Gaming?"Active":"Off")}";
        }
        IEnumerable<PlayItem> AllGames()=>library.Concat(opt.Manual.Where(x=>!string.IsNullOrEmpty(x)).Select(path=>new PlayItem(FilePath.GetFileNameWithoutExtension(path),"Local",path))).DistinctBy(x=>x.Key);
        async Task Scan(){
            if(scanning)return;
            scanning=true;note.Text="Reading installed game manifests…";
            try{library=await Task.Run(PlayData.Installed);scanned=true;}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){note.Text="Game manifests could not be read.";return;}
            finally{scanning=false;}
            if(page is 0 or 2)Page(page);
        }
        void Launcher(){
            Add(Card(Col(Text("Installed games",26,"#FFFFFF",true),Text("Uses Steam and Epic on this PC. Their sign-in or update screens may appear. Roblox game pages open through Game Finder.",18,"#FFDADA"),
                Row(Btn("Scan libraries",()=>_=Scan(),true),Btn("Add local game",()=>{
                    var picker=new Microsoft.Win32.OpenFileDialog{Title="Choose a trusted game you installed",Filter="Application (*.exe)|*.exe",CheckFileExists=true};
                    if(picker.ShowDialog(host)==true){
                        if(picker.FileName.StartsWith(@"\\")||!FilePath.GetExtension(picker.FileName).Equals(".exe",StringComparison.OrdinalIgnoreCase)){note.Text="Select a local executable.";return;}
                        if(!opt.Manual.Contains(picker.FileName,StringComparer.OrdinalIgnoreCase))opt.Manual.Add(picker.FileName);
                        Page(2);Save();
                    }
                }),Btn("Open Steam",()=>Open("steam://open/games")),Btn("Open Epic",()=>Open("com.epicgames.launcher://store/"))))));
            if(!AllGames().Any())Add(Card(Text(scanning?"Scanning…":"No games listed. Scan your libraries or add an installed game manually.")));
            foreach(var item in AllGames())Add(GameRow(item,true));
        }
        bool Open(string target,bool local=false){
            if(!live)return false;
            try{
                if(local&&MessageBox.Show(host,target,"Launch this program?",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
                using var process=Process.Start(new ProcessStartInfo(target){UseShellExecute=!local,WorkingDirectory=local?FilePath.GetDirectoryName(target)!:""});
                return true;
            }catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException){note.Text="Launch failed. Check that the game or store client is installed.";return false;}
        }
        System.Threading.CancellationTokenSource? launcherWait;
        void Launch(PlayItem item){
            try{
                if(!Open(item.Launch,item.Store=="Local"))return;
                opt.Recent.RemoveAll(x=>x.Key==item.Key);opt.Recent.Insert(0,item);opt.Recent=opt.Recent.Take(8).ToList();Save();
                launcherWait?.Cancel();launcherWait?.Dispose();launcherWait=null;
                if(opt.MinimizeStore && item.Store is "Steam" or "Epic"){
                    launcherWait=new();
                    _=LauncherWindows.AfterLaunch(item,launcherWait.Token);
                }
                if(opt.Minimize)host.WindowState=WindowState.Minimized;
            }catch(InvalidOperationException ex){note.Text=ex.Message;}
        }
        Border GameRow(PlayItem g,bool installed){
            var info=details.GetValueOrDefault(g.Key);
            var cost=info?.Price??g.Price;
            var caption=g.Store+(installed?"":"   /   "+(g.Genre=="All genres"?"Windows":g.Genre)+"   /   "+(cost==0?"Free to start":cost==null?"Check price":"US $"+cost.Value.ToString("0.00")));
            if(g.Store=="Roblox")caption=g.Genre==""?"Roblox experience":g.Genre;
            var desc=Col(Text(g.Name,22,"#FFFFFF",true),Text(caption,17,"#FFCBC9"));desc.Width=installed?240:258;
            var row=Row(desc,Btn(installed?"Play":g.Store=="Roblox"?"Open Roblox":"Store page",()=>{if(installed)Launch(g);else Open(g.Link);},true));
            if(!opt.Saved.ContainsKey(g.Key))row.Children.Add(Btn("Save",()=>{if(!installed&&!opt.Discoveries.Any(x=>x.Key==g.Key))opt.Discoveries.Add(g);opt.Saved[g.Key]="Want to play";Page(page);Save();}));
            else{
                row.Children.Add(Pick(opt.Saved[g.Key],["Want to play","Playing","Completed","Favorites"],s=>{opt.Saved[g.Key]=s;Save();},178));
                row.Children.Add(Btn("Unsave",()=>{opt.Saved.Remove(g.Key);opt.Discoveries.RemoveAll(x=>x.Key==g.Key);Page(page);Save();}));
            }
            if(g.Store=="Local")row.Children.Add(Btn("Unlist",()=>{opt.Manual.Remove(g.Id);opt.Recent.RemoveAll(x=>x.Key==g.Key);opt.Saved.Remove(g.Key);opt.Discoveries.RemoveAll(x=>x.Key==g.Key);Page(page);Save();}));
            var content=Col(row);if(installed) return InstalledRow(g,content);
            if(!installed){
                if(g.Store=="Roblox"&&page==1&&(g.Playing.HasValue||g.ServerSize.HasValue))
                    content.Children.Add(Text(string.Join("   ·   ",new[]{g.Playing.HasValue?$"{g.Playing:N0} playing":null,g.ServerSize.HasValue?$"Up to {g.ServerSize} per server":null}.Where(x=>x!=null)),17,"#FFB4A0"));
                if(g.Summary!="")content.Children.Add(Text(g.Summary+(g.Players==""?"":"   ·   "+g.Players),17,"#FFDAD9"));
                Image? cover=null;
                if(info?.Image is byte[] data){
                    try{var img=new BitmapImage();using var stream=new MemoryStream(data);img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.StreamSource=stream;img.DecodePixelWidth=g.Store=="Roblox"?150:280;img.EndInit();cover=new Image{Source=img,Width=g.Store=="Roblox"?125:220,Margin=new Thickness(0,0,20,0),VerticalAlignment=VerticalAlignment.Top};}catch(Exception e)when(e is IOException or NotSupportedException or ArgumentException){}
                }
                if(info!=null&&info.Specs!=""){
                    var more=new Expander{Header=Text("Minimum requirements",17,"#FFDEDC"),Content=Text(info.Specs,16,"#FFE0E0")};
                    content.Children.Add(more);
                }
                if(g.Store!="Roblox")content.Children.Add(Text(Compatibility(info),16,"#FFB7A7"));
                if(cover!=null){content.Width=744;return Card(Row(cover,content));}
            }
            return Card(content);
        }
        static double? Number(string input)=>double.TryParse(input,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n)&&n>=0?n:null;
        string Compatibility(PlayData.Details? d){
            if(Number(ram)<d?.Ram||Number(disk)<d?.Storage)return "Below the listed RAM or storage minimum.";
            if(Number(ram)>=d?.Ram&&Number(disk)>=d?.Storage)return "RAM and storage meet the minimum. "+SpecNote(d.Specs);
            return "Compatibility unknown. Check the store requirements.";
        }
        string SpecNote(string specs){
            var model=System.Text.RegularExpressions.Regex.Match(gpu,@"(?i)\b(RTX|GTX|RX)\s*(\d{3,4})(?:\s*(Ti|XT|SUPER))?\b");
            bool named=model.Success&&System.Text.RegularExpressions.Regex.IsMatch(specs,@"(?i)\b"+model.Groups[1].Value+@"\s*"+model.Groups[2].Value+@"\s*"+model.Groups[3].Value+@"\b");
            return named?"Your GPU model appears in the requirements. Check CPU and laptop variants.":"Compare "+(gpu==""?"your GPU":gpu)+" and CPU against the requirements.";
        }
        void Hardware(){
            cpu=PlayData.Device(false);gpu=PlayData.Device(true);ram=Math.Round(PlayData.Read().Total).ToString();
            try{disk=new DriveInfo(FilePath.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace/1073741824L+"";}catch(IOException){disk="";}
        }
        bool Match(PlayItem x){
            var cost=details.GetValueOrDefault(x.Key)?.Price??x.Price;
            bool Filter(string choice,string actual)=>choice.StartsWith("All ")||choice.StartsWith("Any ")||actual.Contains(choice,StringComparison.OrdinalIgnoreCase);
            return x.Store!="Roblox"&&x.Name.Contains(search,StringComparison.OrdinalIgnoreCase)&&Filter(platform,x.Store)&&Filter(genre,x.Genre)&&Filter(players,x.Players)&&Filter(look,x.Look)&&Filter(pace,x.Pace)
                &&(price=="Any price"||price=="Free"&&cost==0||price=="Paid"&&(cost>0||cost==null))
                &&(budget==""||cost!=null&&Number(budget)>=(double)cost.Value);
        }
        void Favorites(){
            var entries=AllGames().Concat(PlayData.Catalog).Concat(opt.Discoveries).DistinctBy(x=>x.Key).Where(x=>opt.Saved.ContainsKey(x.Key)).ToList();
            if(entries.Count==0)Add(Card(Col(Text("Your collection starts here",27),Btn("Browse games",()=>Page(1),true))));
            foreach(var group in entries.GroupBy(x=>opt.Saved[x.Key])){
                Add(Text(group.Key,23,"#FFD6D0",true));
                foreach(var game in group)Add(GameRow(game,AllGames().Any(x=>x.Key==game.Key)));
            }
        }
        void Mode(){
            var status=Text("",24);var toggle=Btn("Activate manually",()=>{host.ToggleGamingMode(this,new RoutedEventArgs());Page(4);},true,280);
            refresh=()=>{
                status.Text=(host.session.Gaming?"Active":"Off")+"   /   "+(host.session.Games.Length==0?"No supported game detected":string.Join(", ",host.session.Games));
                toggle.Content=host.session.ForceGaming?"End manual mode":"Activate manually";toggle.IsEnabled=live&&!host.session.Changing;
            };
            Add(Card(Col(status,Text("While active, Aven spaces out network checks and defers DNS optimization. It does not change game settings."),Row(toggle,Btn("Detection settings",()=>Page(7)))),double.NaN,"#920610"),
                Card(Col(Text("Background monitoring",25),Text($"Gaming check interval   ·   {host.session.Profile.Preferences.GamingSeconds} seconds"),Text(host.session.Paused?"Monitoring is paused. Resume it in Aven DNS → Live Monitor.":"Monitoring is enabled. View network measurements in Performance."),Btn("Performance",()=>Page(5)))));
        }
        static UIElement Chart(List<double> data,double max){
            var grid=new Canvas{Width=930,Height=138,Background=Ink("#0F0506")};
            for(int i=1;i<4;i++)grid.Children.Add(new Line{X1=0,X2=930,Y1=i*34,Y2=i*34,Stroke=Ink("#6B1A21")});
            var line=new Polyline{Stroke=Fade("#FF997D","#FF1D22"),StrokeThickness=3};
            for(int i=0;i<data.Count;i++)line.Points.Add(new XY(930d*i/Math.Max(1,data.Count-1),135-132*data[i]/Math.Max(1,max)));
            grid.Children.Add(line);return grid;
        }
        void Performance(){
            var sampler=new GpuSampler();stop=sampler.Dispose;var current=Text("",22);var chart=Col();var metrics=Text("");var network=Text("");
            var adapters=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up&&n.NetworkInterfaceType!=System.Net.NetworkInformation.NetworkInterfaceType.Loopback).ToList();
            long previous=-1;var watch=Stopwatch.StartNew();
            refresh=()=>{
                current.Text=LiveSummary()+"     GPU peak engine  "+(sampler.Read() is double load?load.ToString("F0")+"%":"—");chart.Children.Clear();chart.Children.Add(Chart(samples,100));
                var points=host.Samples().Where(p=>p.Gateway.HasValue).Select(p=>p.Gateway.GetValueOrDefault()).ToArray();
                metrics.Text=(host.session.Paused?"Paused · historical":"Recent checks")+"   /   "+(points.Length<2?"Waiting for two gateway readings":$"Gateway {points.Last():F1} ms   ·   Mean variation {points.Zip(points.Skip(1),(a,b)=>Math.Abs(a-b)).Average():F1} ms");
                try{
                    long total=adapters.Sum(a=>{var stats=a.GetIPStatistics();return stats.BytesReceived+stats.BytesSent;});
                    network.Text=previous>=0&&total>=previous&&adapters.Count>0?$"Combined adapter traffic   ·   {(total-previous)*8e-6/watch.Elapsed.TotalSeconds:F2} Mbps":"Waiting for adapter samples";
                    previous=total;watch.Restart();
                }catch(System.Net.NetworkInformation.NetworkInformationException){network.Text="Adapter counters unavailable";}
            };
            Hardware();
            Add(Card(Col(current,Text("CPU usage   ·   0–100%   /   Last 60 active samples",17,"#FFCCCC"),chart)),Card(Col(network,metrics)),Card(Col(Text(cpu),Text(gpu),Text("System drive   ·   "+disk+" GB free"))));
        }
        void Settings(){
            Button Toggle(string label,bool value,Action<bool> apply)=>Btn(label+"   ·   "+(value?"On":"Off"),()=>{apply(!value);Page(7);Save();},value,450);
            Add(Card(Col(Text("Startup",26),Pick(opt.Start,["Ask each time","Aven DNS","Aven Gaming"],s=>{opt.Start=s;Save();},300),
                Row(Toggle("Scan installed games",opt.Scan,x=>opt.Scan=x),Toggle("Minimize Aven after launch",opt.Minimize,x=>opt.Minimize=x)),
                Toggle("Minimize Steam or Epic",opt.MinimizeStore,x=>{opt.MinimizeStore=x;if(!x)launcherWait?.Cancel();}),
                Row(Pick(opt.FollowWindowsMotion?"Motion · Windows":opt.Motion?"Motion · On":"Motion · Off",["Motion · On","Motion · Off","Motion · Windows"],x=>{opt.FollowWindowsMotion=x=="Motion · Windows";opt.Motion=x=="Motion · On";motionChoice=opt.FollowWindowsMotion?null:opt.Motion;Save();},448),Toggle("Trainer sounds",opt.Sound,x=>opt.Sound=x)))),
                Card(Col(Text("Game detection",25),Text("Uses the same preference as Aven DNS. Supported games automatically enter Gaming Mode until they exit."),
                Btn("Automatic detection   ·   "+(host.session.AutoDetect?"On":"Off"),()=>{
                    if(!live)return;
                    var options=host.appOptions with{AutoDetect=!host.session.AutoDetect};
                    try{LocalStore.Write(FilePath.Combine(Program.Data,"application.json"),options);}
                    catch(Exception err) when(err is IOException or UnauthorizedAccessException){note.Text="Unable to save detection preference.";return;}
                    host.appOptions=options;host.session.AutoDetect=options.AutoDetect;host.session.ScheduleAfterGamingChange();host.AutoGaming.IsChecked=options.AutoDetect;Page(7);
                },host.session.AutoDetect))),
                Card(Col(Text("Privacy",24),Text("Favorites, manual paths and scores stay on this device. Steam listing requests are optional. Aven never asks for your store password."))));
        }
        string mode="Grid Reflex";
        void Trainer(){
            var sensitivity=Text(opt.Sens.ToString("F2")+"×");
            var slider=new Slider{Minimum=.5,Maximum=2,Value=opt.Sens,Width=230,Margin=new Thickness(10)};
            slider.ValueChanged+=(_,_)=>{opt.Sens=slider.Value;sensitivity.Text=opt.Sens.ToString("F2")+"×";};
            StackPanel Menu(string title,string current,string[] list,Action<string> action)=>Col(Text(title,17,"#FFBCB4"),Pick(current,list,s=>{action(s);Save();}));
            var preview=new OrbRoom(opt.Size,opt.Background){Width=355,Height=178};preview.Place(.4,.43,7);preview.ShowHands();
            Add(Card(Row(preview,Col(Text("   3D   /   First person",29,"#FFFFFF",true),Text("    Stand in one spot. Look around with the mouse.",19,"#FFCED0"),Text("    Nearer spheres look larger. Farther ones need more precision.",17,"#FFCED0"))),double.NaN,"#4A040A"),
                Card(Col(Row(Menu("Exercise",mode,["Grid Reflex","Tracking","Precision","Reaction","Speed Challenge"],v=>mode=v),
                Menu("Seconds",opt.Duration+"",["15","30","60","90"],v=>opt.Duration=int.Parse(v)),
                Menu("Orb size",opt.Size+"",["32","42","54","68"],v=>{opt.Size=int.Parse(v);Page(3);}),
                Menu("Speed",opt.Difficulty,["Easy","Normal","Hard"],v=>opt.Difficulty=v)),
                Row(Menu("Aim shape",opt.Sight,["Cross","Circle","Dot"],v=>opt.Sight=v),Menu("Color",opt.Color,["Cyan","Magenta","Lime"],v=>opt.Color=v),Menu("Background",opt.Background,["Midnight","Violet","Black"],v=>{opt.Background=v;Page(3);})),
                Row(Text("Sensitivity"),slider,sensitivity,Btn("Start 3D",()=>{Save();Arena(false);},true),Btn("Fullscreen",()=>{Save();Arena(true);})),
                Text("Click to start. Move the mouse to look around. Click spheres, or hold for Tracking. Esc exits.",17,"#FFCED0")),double.NaN,"#760716"),
                Text("Training history",24,"#FFFFFF",true));
            if(opt.History.Count==0)Add(Text("Finish a session to see scores and accuracy trends."));
            else{
                var history=opt.History.TakeLast(30).ToList();
                Add(Text("Accuracy   /   last 30 rounds   ·   0–100%"),Chart(history.Select(x=>100d*x.Hits/Math.Max(1,x.Shots)).ToList(),100));
                foreach(var x in history.AsEnumerable().Reverse()){
                    int best=opt.History.Where(r=>r.Mode==x.Mode&&r.Seconds==x.Seconds).Max(r=>r.Hits);
                    Add(Text($"{x.When:g}   {x.Mode}   {x.Seconds}s   ·   {x.Hits} hits   {x.Shots-x.Hits} misses   {100d*x.Hits/Math.Max(1,x.Shots):F0}%   ·   Best {best}"+(x.Reaction.HasValue?$"   ·   {x.Reaction:F0} ms":"")));
                }
            }
        }
        void Arena(bool full){
            var field=new Canvas{Background=Ink(opt.Background=="Black"?"#000000":opt.Background=="Violet"?"#2B123A":"#0B0304"),ClipToBounds=true,Cursor=Cursors.Arrow};
            var status=Text("   Click to start   /   Mouse to look   /   Esc to exit",22);
            var layout=new DockPanel{Background=Ink("#240408")};DockPanel.SetDock(status,Dock.Top);layout.Children.Add(status);layout.Children.Add(field);
            var win=new Window{Owner=host,Title="Aven · First person · "+mode,Width=970,Height=620,MinWidth=500,MinHeight=400,WindowStartupLocation=WindowStartupLocation.CenterOwner,WindowStyle=full?WindowStyle.None:WindowStyle.SingleBorderWindow,WindowState=full?WindowState.Maximized:WindowState.Normal,Content=layout};
            double size=mode=="Precision"?opt.Size*.6:opt.Size;
            var room=new OrbRoom(size,opt.Background){Visible=false};
            field.SizeChanged+=(_,_)=>{room.Width=field.ActualWidth;room.Height=field.ActualHeight;};
            var sight=Icon(opt.Sight=="Circle"?"M1,10A9,9 0 1 1 19,10A9,9 0 1 1 1,10Z":"M0,10H20M10,0V20",opt.Sight=="Dot"?5:23,opt.Color);sight.Margin=new Thickness(0);
            room.ShowHands();sight.IsHitTestVisible=false;field.Children.Add(room);field.Children.Add(sight);
            var watch=new Stopwatch();double appeared=0,next=0,sum=0,last=0;
            int hits=0,shots=0;XY aim=new();bool moving=mode=="Tracking";
            var pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(moving?16:32)};
            void Place(){
                double speed=opt.Difficulty=="Easy"?1:opt.Difficulty=="Hard"?2.7:1.75;
                double t=watch.Elapsed.TotalSeconds*speed;
                double X()=>mode=="Grid Reflex"?Random.Shared.Next(5)/4d:Random.Shared.NextDouble();
                room.Place(moving?.5+.47*Math.Sin(t):X(),moving?.5+.47*Math.Cos(t*1.6):X(),moving?10+3.5*Math.Sin(t*.72):6.5+Random.Shared.NextDouble()*7);
            }
            void Spawn(){Place();appeared=watch.Elapsed.TotalMilliseconds;room.Visible=mode!="Reaction";next=appeared+Random.Shared.Next(500,1800);}
            bool Hit()=>room.Intersects(aim);
            void Center(){
                aim=new XY(field.ActualWidth*.5,field.ActualHeight*.5);
                Canvas.SetLeft(sight,aim.X-sight.Width/2);
                Canvas.SetTop(sight,aim.Y-sight.Height/2);
            }
            field.SizeChanged+=(_,_)=>Center();
            bool engaged=false,waitingRelease=false;
            System.Drawing.Point origin=default;
            void Recenter(){
                if(!engaged||!win.IsActive||!field.IsMouseCaptured)return;
                var screen=field.PointToScreen(aim);
                origin=new System.Drawing.Point((int)Math.Round(screen.X),(int)Math.Round(screen.Y));
                System.Windows.Forms.Cursor.Position=origin;
            }
            void Pause(){
                if(!engaged)return;
                engaged=false;watch.Stop();pulse.Stop();
                if(field.IsMouseCaptured)field.ReleaseMouseCapture();
                field.Cursor=Cursors.Arrow;
                status.Text="   Paused   /   Click to resume   /   Esc to exit";
            }
            win.Deactivated+=(_,_)=>Pause();
            field.LostMouseCapture+=(_,_)=>Pause();
            win.LocationChanged+=(_,_)=>Pause();
            field.SizeChanged+=(_,_)=>{if(engaged)Recenter();};
            field.MouseMove+=(_,_)=>{
                if(!engaged||!field.IsMouseCaptured||!win.IsActive)return;
                var p=System.Windows.Forms.Cursor.Position;
                int dx=p.X-origin.X,dy=p.Y-origin.Y;
                if(dx==0&&dy==0)return;
                double rate=.09*Math.Clamp(opt.Sens,.5,2);
                room.Look(dx*rate,-dy*rate);
                Recenter();
            };
            field.MouseLeftButtonUp+=(_,_)=>waitingRelease=false;
            field.MouseLeftButtonDown+=(_,e)=>{
                e.Handled=true;
                if(!engaged){
                    if(!win.IsActive||!field.CaptureMouse())return;
                    engaged=true;waitingRelease=true;field.Cursor=Cursors.None;
                    Center();Recenter();
                    if(watch.ElapsedTicks==0)Spawn();
                    watch.Start();pulse.Start();return;
                }
                if(Animate)room.Flash();

                if(!watch.IsRunning||moving||watch.Elapsed.TotalSeconds>=opt.Duration)return;
                shots++;
                if(Hit()){hits++;sum+=watch.Elapsed.TotalMilliseconds-appeared;if(opt.Sound)System.Media.SystemSounds.Asterisk.Play();Spawn();}
                else if(mode=="Reaction")Spawn();
            };
            pulse.Tick+=(_,_)=>{
                var now=watch.Elapsed.TotalMilliseconds;
                if(now>=opt.Duration*1000){pulse.Stop();opt.History.Add(new(mode+" FP",hits,shots,opt.Duration,DateTime.Now,moving||hits==0?null:sum/hits));Save();win.DialogResult=true;return;}
                if(moving){Place();if(now-last>=100){last=now;shots++;if(!waitingRelease&&field.IsMouseOver&&Mouse.LeftButton==MouseButtonState.Pressed&&Hit())hits++;}}
                else if(!room.Visible&&now>=next){room.Visible=true;appeared=now;}
                else if(mode=="Speed Challenge"&&now-appeared>(opt.Difficulty=="Hard"?600:opt.Difficulty=="Easy"?1500:950)){shots++;Spawn();}
                status.Text=$"   {mode}    /    {opt.Duration-now/1000:F1}s    /    {hits} hits    /    {shots-hits} misses    /    Esc to cancel";
            };
            win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)win.Close();};
            win.Closed+=(_,_)=>{Pause();pulse.Stop();};
            if(win.ShowDialog()==true)Page(3);
        }
        public void Verify(string report){ opt.Motion=false; OrbRoom.Verify(report);LauncherWindows.Verify(report);VerifyExperiences(report);
            for(int i=-1;i<8;i++){Page(i);host.UpdateLayout();host.Capture(report+"."+i+".png");}
            budget="0";platform="Steam";
            if(Compatibility(new(null,1000000000,1000000000,"",null)).StartsWith("RAM"))throw new InvalidDataException("Requirements check");
            if(PlayData.Catalog.Count(Match)!=1||new PlayItem("test","Steam","620").Launch!="steam://rungameid/620")throw new InvalidDataException("Game filters");
            try{_ = new PlayItem("bad","Epic","a?bad").Launch;throw new InvalidDataException("Launcher validation");}catch(InvalidOperationException){}
            var probe=FilePath.Combine(FilePath.GetTempPath(),Guid.NewGuid()+".json");
            try{opt.Saved["test"]="Playing";LocalStore.Write(probe,opt);if(LocalStore.Read<PlayOptions>(probe)?.Saved["test"]!="Playing")throw new InvalidDataException("Favorites persistence");}finally{File.Delete(probe);}
            Return();
        }
    }
}
