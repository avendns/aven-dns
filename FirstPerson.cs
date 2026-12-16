using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace Nexus.Aurora;

internal sealed partial class OrbRoom
{
    Vector3D forward=new(0,0,-1),right=new(1,0,0),up=new(0,1,0);
    double yaw,pitch;
    readonly TranslateTransform handMotion=new();
    public void Look(double horizontal,double vertical){
        yaw=Math.Clamp(yaw+horizontal,-68,68);
        pitch=Math.Clamp(pitch+vertical,-58,58);
        double a=yaw*Math.PI/180,b=pitch*Math.PI/180;
        forward=new Vector3D(Math.Sin(a)*Math.Cos(b),Math.Sin(b),-Math.Cos(a)*Math.Cos(b));
        right=new Vector3D(Math.Cos(a),0,Math.Sin(a));
        up=Vector3D.CrossProduct(right,forward);
        var camera=(PerspectiveCamera)scene.Camera;
        camera.LookDirection=forward;camera.UpDirection=up;
    }
    public void Flash(){
        handMotion.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(-5,0,TimeSpan.FromMilliseconds(155)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
    }
    public void ShowHands(){
        // Camera-space foreground uses a separate depth buffer, independent of the room and targets.
        var view=new Viewport3D{Camera=new OrthographicCamera(new Point3D(-4.3,3.8,7.8),new Vector3D(4.3,-3.8,-7.8),new Vector3D(0,1,0),6.1),RenderTransform=handMotion};
        var group=new Model3DGroup();
        group.Children.Add(new AmbientLight(Color.FromRgb(96,88,106)));
        group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(.4,-1,-.35)));
        group.Children.Add(new DirectionalLight(Color.FromRgb(255,73,71),new Vector3D(-1,-.2,.7)));
        group.Children.Add(new PointLight(Color.FromRgb(20,178,255),new Point3D(-1,1,-1.7)){QuadraticAttenuation=.4});
        var unit=Globe(1);
        static Material Finish(string color,bool lit){
            var coat=new MaterialGroup();
            coat.Children.Add(new DiffuseMaterial(Paint(color)));
            if(lit)coat.Children.Add(new EmissiveMaterial(Paint(color)));
            else coat.Children.Add(new SpecularMaterial(Paint("#777789"),26));
            return coat;
        }
        void Part(MeshGeometry3D mesh,Point3D at,double w,double h,double length,string color,double angle,bool lit){
            var pose=new Transform3DGroup();
            pose.Children.Add(new ScaleTransform3D(w,h,length));
            pose.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1,0,0),angle)));
            pose.Children.Add(new TranslateTransform3D(at.X,at.Y,at.Z));
            group.Children.Add(new GeometryModel3D(mesh,Finish(color,lit)){Transform=pose});
        }
        void Oval(double x,double y,double z,double w,double h,double l,string c,double angle=0,bool lit=false)=>Part(unit,new(x,y,z),w,h,l,c,angle,lit);
        var hull=new MeshGeometry3D();
        (double x,double y)[] section={(-.62,-1),(.62,-1),(1,-.62),(1,.62),(.62,1),(-.62,1),(-1,.62),(-1,-.62)};
        Point3D P(int index,double z)=>new(section[index%8].x,section[index%8].y,z);
        for(int i=0;i<8;i++){
            Quad(hull,P(i,-1),P(i+1,-1),P(i+1,1),P(i,1));
            Quad(hull,new(0,0,1),P(i,1),P(i+1,1),new(0,0,1));
            Quad(hull,new(0,0,-1),P(i+1,-1),P(i,-1),new(0,0,-1));
        }
        hull.Freeze();
        void Shell(double x,double y,double z,double w,double h,double l,string c,double angle=0,bool lit=false)=>Part(hull,new(x,y,z),w,h,l,c,angle,lit);
        const string glove="#292739",dark="#151728",red="#D0152E",ice="#34DCFF",metal="#DADDEB";
        // Jacket, wrist trim, palm and curled glove segments.
        Shell(.38,-1.56,2.4,.56,.52,1.42,red,28);
        Shell(.31,-1.11,1.5,.57,.53,.27,dark,28);
        Shell(.29,-1.02,1.3,.57,.52,.045,metal,28);
        Oval(.14,-.7,.84,.54,.56,.77,glove,26);
        Shell(0,-.44,.35,.29,.64,.34,dark,-12);
        for(int i=0;i<3;i++){
            double y=-.38-i*.21;
            Oval(-.13,y,.04+i*.04,.44,.145,.2,glove,-8);
            Oval(-.395,y,.24+i*.04,.14,.133,.28,"#484251",8);
        }
        Oval(-.35,-.35,.76,.22,.21,.56,glove,25);
        Oval(-.41,-.16,.33,.2,.16,.29,"#514657",12);
        Oval(.035,-.095,-.37,.19,.15,.46,glove,4);
        // Chunky arcade emitter and illuminated energy bands.
        Shell(0,.27,-.7,.48,.42,1.54,dark);
        Shell(0,.34,-1.94,.53,.46,.39,red);
        Shell(0,.34,-1.69,.55,.48,.048,ice,0,true);
        Shell(0,.32,-1.43,.43,.42,.19,ice,0,true);
        Shell(0,.34,-.31,.53,.49,.95,metal);
        Shell(0,.365,-.16,.55,.48,.58,red);
        Shell(0,.34,.64,.5,.46,.2,dark);
        Shell(0,.34,.86,.37,.325,.045,"#433C59");
        Shell(0,.34,.92,.266,.17,.025,dark);
        for(int i=-1;i<=1;i++)Shell(i*.14,.34,.95,.04,.083,.01,ice,0,true);
        Shell(0,.83,-.35,.16,.05,.79,dark);
        Shell(0,.887,-.4,.065,.016,.53,ice,0,true);
        for(int i=0;i<3;i++)Shell(-.554,.35,-.52+i*.26,.025,.17,.061,dark,-20);
        group.Freeze();
        view.Children.Add(new ModelVisual3D{Content=group});
        view.VerticalAlignment=VerticalAlignment.Bottom;view.HorizontalAlignment=HorizontalAlignment.Right;
        void Fit(){
            double dim=Math.Min(ActualWidth*.51,ActualHeight*.81);
            view.Width=dim;view.Height=dim;
            view.Margin=new Thickness(0,0,ActualWidth*.15-dim*.20,-dim*.225);
        }
        SizeChanged+=(_,_)=>Fit();Fit();Children.Add(view);
    }
}
