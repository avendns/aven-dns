using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using Shape=System.Windows.Shapes.Path;

namespace Nexus.Aurora;
public partial class Shell
{
    private sealed partial class Hub
    {
        Viewbox? reveal;
        void EndReveal(){
            if(reveal?.Parent is Grid parent)parent.Children.Remove(reveal);
            reveal=null;
        }
        void Choose(bool gaming){
            if(page!=-1)return;
            var parent=Parent as Grid;
            var old=stage.Children[0] as Canvas;
            bool animate=Animate&&parent!=null&&old!=null;
            if(animate)stage.Children.Remove(old!);
            if(gaming)Page(0);else Return();
            if(!animate)return;
            var zoom=new ScaleTransform();
            var view=new Viewbox{Child=old,IsHitTestVisible=false,Focusable=false,
                RenderTransformOrigin=new System.Windows.Point(gaming?.75:.25,.48),RenderTransform=zoom};
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(view,System.Windows.Input.KeyboardNavigationMode.None);
            reveal=view;parent!.Children.Add(view);
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
            var expansion=new DoubleAnimation(1,1.52,TimeSpan.FromMilliseconds(540)){EasingFunction=ease};
            var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(390)){BeginTime=TimeSpan.FromMilliseconds(90),EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
            fade.Completed+=(_,_)=>{if(ReferenceEquals(view,reveal))EndReveal();};
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty,expansion);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty,expansion);
            view.BeginAnimation(OpacityProperty,fade);
        }
        public async System.Threading.Tasks.Task VerifyMotion(string report){
            opt.Motion=true;motionChoice=true;
            Page(-1);host.UpdateLayout();Choose(true);
            await System.Threading.Tasks.Task.Delay(210);
            if(page!=0 || Animate && reveal==null)throw new InvalidOperationException("Gaming transition");
            Page(-1);host.UpdateLayout();
            if(reveal!=null)throw new InvalidOperationException("Interrupted animation still attached");
            Choose(false);host.UpdateLayout();
            await System.Threading.Tasks.Task.Delay(235);
            if(reveal==null || reveal.Opacity<=0 || reveal.Opacity>=1)throw new InvalidOperationException("DNS reveal not animating");
            await System.Threading.Tasks.Task.Delay(530);
            if(page!=-2||reveal!=null||dns.Visibility!=Visibility.Visible)throw new InvalidOperationException("DNS reveal");
            host.Capture(report+".dns.png");
            opt.Motion=false;motionChoice=false;Page(-1);Choose(true);
            if(reveal!=null||page!=0)throw new InvalidOperationException("Reduced motion");
            Return();System.IO.File.AppendAllText(report,"PASS selector interruption, animated DNS reveal and reduced motion. System animation enabled: "+SystemParameters.ClientAreaAnimation+"\n");
        }
        void SplitMenu(){
            var canvas=new Canvas{Width=1440,Height=870,ClipToBounds=true};
            stage.Children.Add(canvas);
            canvas.Background=Brushes.Transparent;
            canvas.MouseLeftButtonUp+=(_,e)=>{
                if(page!=-1||e.Handled)return;
                var point=e.GetPosition(canvas);
                var edge=791-point.Y*140/870;
                if(Math.Abs(point.X-edge)>55 && point.Y>108 && point.Y<750)
                    Choose(point.X>edge);
            };
            void At(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);canvas.Children.Add(el);}
            void Label(string s,double x,double y,double size,string color){
                var text=Text(s,size,color,true);text.Width=620;text.TextAlignment=TextAlignment.Center;At(text,x-310,y);
            }
            void Enter(FrameworkElement el,double dx){
                if(!Animate)return;
                var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
                var slide=new TranslateTransform();
                var transforms=new TransformGroup();
                if(el.RenderTransform is ScaleTransform scale)transforms.Children.Add(scale);
                transforms.Children.Add(slide);el.RenderTransform=transforms;
                slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(dx,0,TimeSpan.FromMilliseconds(440)){EasingFunction=ease});
                el.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(280)));
            }
            string[] net={icons[0],"M0,7Q12,-3 24,7 M4,12Q12,5 20,12 M8,17Q12,13 16,17 M11,21H13","M12,1L22,5V12Q22,19 12,24Q2,19 2,12V5Z M6,11L10,15L17,8",icons[5],"M1,1H23V17H1Z M12,17V23 M6,23H18","M2,2H22V9H2Z M2,14H22V21H2Z M5,6H7 M5,17H7"};
            string[] games={icons[4],icons[3],"M6,1H18V9Q18,15 12,16Q6,15 6,9Z M6,4H1Q1,12 7,12 M18,4H23Q23,12 17,12 M12,16V22 M6,22H18",icons[6],"M14,1L3,14H11L9,24L21,10H13Z","M8,1H16V8H23V16H16V23H8V16H1V8H8Z"};
            foreach(bool red in new[]{false,true}){
                double cx=red?1076:364;
                var half=new Canvas{Width=1440,Height=870,Clip=Geometry.Parse(red?"M790,0H1440V870H650Z":"M0,0H792L652,870H0Z")};
                var glow=new RadialGradientBrush((Color)ColorConverter.ConvertFromString(red?"#C8223A":"#075CCE"),(Color)ColorConverter.ConvertFromString(red?"#260815":"#041431")){Center=new System.Windows.Point(cx/1440,.41),GradientOrigin=new System.Windows.Point(cx/1440,.41),RadiusX=.4,RadiusY=.77};
                half.Background=glow;
                for(int i=0;i<20;i++){
                    var doodle=Icon((red?games:net)[i%6],38+(i*31)%58,"#FFFFFF");
                    double x=(red?720:0)+42+(i%5)*137+(i*17%29),y=26+(i/5)*232+(i*37%91);
                    if(Math.Abs(x+30-cx)<245&&y>155&&y<650)continue; if(Math.Abs(x-690)<90)continue;
                    doodle.Opacity=.24;doodle.RenderTransform=new RotateTransform(i*71%59-29);
                    Canvas.SetLeft(doodle,x);Canvas.SetTop(doodle,y);half.Children.Add(doodle);
                }
                for(int i=0;i<15;i++){
                    var wave=new Shape{Data=Geometry.Parse("M0,630 Q260,890 570,741 T1150,741 Q1300,795 1440,624"),Stroke=Ink(red?"#FF939E":"#5CD8FF"),StrokeThickness=1.6,Opacity=.28};
                    Canvas.SetTop(wave,i*6);half.Children.Add(wave);
                }
                At(half,0,0);Enter(half,red?200:-200);
            }
            At(new Shape{Data=Geometry.Parse("M791,0L651,870"),Stroke=Fade("#9FDFFF","#FFA1D6"),StrokeThickness=3,Opacity=.78},0,0);
            Label("A V E N",720,62,28,"#FFFFFF");
            var center=Card(Text("   A   ",42,"#E1B7FF",true),double.NaN,"#6827B7","#311472");center.Padding=new Thickness(4);center.CornerRadius=new CornerRadius(38);At(center,675,385);
            foreach(bool red in new[]{false,true}){
                double cx=red?1076:364;
                var mark=Icon(red?games[0]:net[1],146,"#FFFFFF");mark.StrokeThickness=8;mark.RenderTransformOrigin=new System.Windows.Point(.5,.5);mark.RenderTransform=new RotateTransform(red?-9:0);At(mark,cx-73,210);
                Label(red?"Aven Gaming":"Aven DNS",cx,375,60,"#FFFFFF");
                Label(red?"Discover games, launch and practice.":"Compare DNS and check your connection.",cx,467,22,red?"#FFD9D9":"#CDEAFF");
                var action=Btn(red?"Enter Gaming   →":"Enter DNS   →",()=>Choose(red),true,286);
                action.Resources["ShineInk"]=Ink(red?"#FFB6A1":"#8AD8FF");
                action.Resources["AccentInk"]=Ink(red?"#FFC0B1":"#BAE5FF");
                action.Height=68;action.FontSize=22;action.FontWeight=FontWeights.SemiBold;
                action.Background=Fade(red?"#F53251":"#128DFF",red?"#A40525":"#1544BC");
                At(action,cx-143,544);Enter(action,red?80:-80);
            }
            Label("Choose a space   /   Switch anytime from Menu",720,787,17,"#F7EFFF");
        }
    }
}
