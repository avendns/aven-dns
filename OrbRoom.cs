using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Nexus.Aurora;

// The room, sphere positions and cursor rays all share the camera's world coordinates.
internal sealed partial class OrbRoom : Grid
{
    const double HalfWidth=.75;
    readonly Viewport3D scene=new();
    readonly TranslateTransform3D shift=new();
    readonly ModelVisual3D orb=new();
    readonly double radius;
    Point3D center;
    double u=.5,v=.5,depth=9;
    public bool Visible {
        get=>scene.Children.Contains(orb);
        set{if(value==Visible)return;if(value)scene.Children.Add(orb);else scene.Children.Remove(orb);}
    }
    static SolidColorBrush Paint(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    static GeometryModel3D Surface(MeshGeometry3D mesh,Material mat)=>new(mesh,mat){BackMaterial=mat};
    static void Quad(MeshGeometry3D mesh,Point3D a,Point3D b,Point3D c,Point3D d){
        int n=mesh.Positions.Count;
        foreach(var p in new[]{a,b,c,d})mesh.Positions.Add(p);
        foreach(int i in new[]{0,1,2,2,3,0})mesh.TriangleIndices.Add(n+i);
    }
    static MeshGeometry3D Globe(double r){
        var mesh=new MeshGeometry3D();
        const int rows=32,cols=48;
        for(int i=0;i<=rows;i++){
            double pitch=Math.PI*i/rows;
            for(int j=0;j<=cols;j++){
                double yaw=2*Math.PI*j/cols;
                var normal=new Vector3D(Math.Sin(pitch)*Math.Cos(yaw),Math.Cos(pitch),Math.Sin(pitch)*Math.Sin(yaw));
                mesh.Positions.Add(new Point3D()+r*normal);mesh.Normals.Add(normal);
                if(i==rows||j==cols)continue;
                int a=i*(cols+1)+j,b=a+cols+1;
                foreach(int index in new[]{a,a+1,b,b,a+1,b+1})mesh.TriangleIndices.Add(index);
            }
        }
        mesh.Freeze();return mesh;
    }
    public OrbRoom(double size,string palette){
        ClipToBounds=true;Background=Brushes.Black;IsHitTestVisible=false;
        radius=Math.Clamp(size,12,100)/140;
        scene.Camera=new PerspectiveCamera(new Point3D(),new Vector3D(0,0,-1),new Vector3D(0,1,0),2*Math.Atan(HalfWidth)*180/Math.PI){NearPlaneDistance=1.0,FarPlaneDistance=30};
        var room=new Model3DGroup();
        room.Children.Add(new AmbientLight(Color.FromRgb(64,54,64)));
        room.Children.Add(new DirectionalLight(Colors.White,new Vector3D(.6,-.9,-1)));
        room.Children.Add(new DirectionalLight(Color.FromRgb(255,87,91),new Vector3D(-1,.35,1)));
        var tiles=new MeshGeometry3D();var trim=new MeshGeometry3D();var strips=new MeshGeometry3D();
        const double w=9,h=5.5;
        for(int side=-1;side<=1;side+=2){
            double x=side*w,y=side*h;
            Quad(tiles,new(-w,y,0),new(w,y,0),new(w,y,-18),new(-w,y,-18));
            Quad(tiles,new(x,-h,0),new(x,h,0),new(x,h,-18),new(x,-h,-18));
            x*=.998;y*=.998;
            for(int i=-8;i<=8;i++)
                Quad(trim,new(i,y,0),new(i+.018,y,0),new(i+.018,y,-18),new(i,y,-18));
            for(int i=1;i<18;i++){
                Quad(trim,new(-w,y,-i),new(w,y,-i),new(w,y,-i-.02),new(-w,y,-i-.02));
                Quad(i%3==0?strips:trim,new(x,-h,-i),new(x,h,-i),new(x,h,-i-.07),new(x,-h,-i-.07));
            }
            for(int k=-1;k<=1;k+=2){
                double lane=k*5.15;
                Quad(strips,new(lane,y*.996,0),new(lane+.095,y*.996,0),new(lane+.095,y*.996,-18),new(lane,y*.996,-18));
            }
        }
        Quad(tiles,new(-w,-h,-18),new(w,-h,-18),new(w,h,-18),new(-w,h,-18));
        for(int i=-8;i<=8;i++)Quad(trim,new(i,-h,-17.98),new(i+.018,-h,-17.98),new(i+.018,h,-17.98),new(i,h,-17.98));
        for(int i=-5;i<=5;i++)Quad(trim,new(-w,i,-17.98),new(w,i,-17.98),new(w,i+.018,-17.98),new(-w,i+.018,-17.98));
        foreach(int side in new[]{-1,1}){
            double x=side*7.9,y=side*4.6;
            Quad(strips,new(x,-4.6,-17.9),new(x+.08,-4.6,-17.9),new(x+.08,4.6,-17.9),new(x,4.6,-17.9));
            Quad(strips,new(-7.9,y,-17.9),new(7.98,y,-17.9),new(7.98,y+.08,-17.9),new(-7.9,y+.08,-17.9));
        }
        bool violet=palette=="Violet",black=palette=="Black";
        room.Children.Add(Surface(tiles,new DiffuseMaterial(Paint(black?"#070708":violet?"#2D184E":"#1E1721"))));
        room.Children.Add(Surface(trim,new EmissiveMaterial(Paint(black?"#181819":violet?"#422966":"#492430"))));
        room.Children.Add(Surface(strips,new EmissiveMaterial(Paint(black?"#79797D":violet?"#AA78FF":"#F32442"))));
        room.Freeze();scene.Children.Add(new ModelVisual3D{Content=room});
        var finish=new MaterialGroup();
        finish.Children.Add(new DiffuseMaterial(Paint("#FF422A")));
        finish.Children.Add(new EmissiveMaterial(Paint("#71100B")));
        finish.Children.Add(new SpecularMaterial(Brushes.White,32));
        var ball=new GeometryModel3D(Globe(radius),finish);
        ball.Freeze();orb.Content=ball;orb.Transform=shift;Visible=true;
        Children.Add(scene);SizeChanged+=(_,_)=>Place(u,v,depth);Place(.5,.5,9);
    }
    public void Place(double horizontal,double vertical,double distance){
        u=horizontal;v=vertical;depth=distance;
        double halfY=HalfWidth*ActualHeight/Math.Max(1,ActualWidth);
        double x=Math.Max(0,Math.Min(8.7,depth*HalfWidth)-1.4*radius);
        double y=Math.Max(0,Math.Min(5.2,depth*halfY)-1.4*radius);
        center=new Point3D((2*u-1)*x,(1-2*v)*y,-depth);
        shift.OffsetX=center.X;shift.OffsetY=center.Y;shift.OffsetZ=center.Z;
    }
    public bool Intersects(System.Windows.Point point){
        if(!Visible||ActualWidth<1||ActualHeight<1)return false;
        var ray=new Vector3D((2*point.X-ActualWidth)*HalfWidth/ActualWidth,(ActualHeight-2*point.Y)*HalfWidth/ActualWidth,-1);
        ray=right*ray.X+up*ray.Y-forward*ray.Z;ray.Normalize();
        double travel=Vector3D.DotProduct((Vector3D)center,ray);
        return travel>0 && ((Vector3D)center-travel*ray).LengthSquared<=radius*radius;
    }
    internal static void Verify(string report){
        var room=new OrbRoom(54,"Midnight");
        var size=new Size(960,540);
        room.Measure(size);room.Arrange(new Rect(size));room.UpdateLayout();
        room.Place(.5,.5,6);
        if(!room.Intersects(new(510,270))||room.Intersects(new(50,90)))throw new InvalidDataException("Near projection");
        room.Place(.5,.5,14);
        if(room.Intersects(new(510,270))||!room.Intersects(new(480,270)))throw new InvalidDataException("Far projection");
        room.Visible=false;if(room.Intersects(new(480,270)))throw new InvalidDataException("Hidden sphere");
        room.Visible=true;room.Place(.63,.42,7);
        room.Look(22,0);
        if(room.Intersects(new(480,270)))throw new InvalidDataException("Fixed reticle missed camera motion");
        room.Place(.5,.5,8);room.Look(-22,0);
        if(!room.Intersects(new(480,270))||((PerspectiveCamera)room.scene.Camera).Position!=new Point3D())throw new InvalidDataException("Stationary camera");
        room.Look(12,-5);room.ShowHands();
        room.Children.Add(new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M0,10H7 M13,10H20 M10,0V7 M10,13V20"),
            Width=22,Height=22,Stroke=Brushes.Cyan,StrokeThickness=2,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
        });room.UpdateLayout();
        File.AppendAllText(report,"PASS stationary first-person camera and centered ray after turning\n");
        var bmp=new RenderTargetBitmap(960,540,96,96,PixelFormats.Pbgra32);
        bmp.Render(room);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create(report+".arena.png");png.Save(output);
        File.AppendAllText(report,"PASS perspective, depth-dependent hit testing and hidden sphere\n");
    }
}
