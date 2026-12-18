using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class MotionPanel : UserControl
{
    private IconScene? scene;
    private Bounds area;
    private double size;
    internal const int PreviewDuration=1540;
    internal const int LandingDelay=215;

    public MotionPanel()
    {
        InitializeComponent();
        Reset();
    }

    internal void Begin(IconScene images)
    {
        Reset();
        scene=images;
        var g=images.Frame.Geometry;
        area=g.WorkArea;
        Board.Width=area.Right-area.Left;
        Board.Height=area.Bottom-area.Top;
        size=images.IconPixels>0 ? images.IconPixels : Math.Min(g.Spacing.X,g.Spacing.Y)*.65;
        Visibility=Visibility.Visible;
    }

    internal void Fly(PlanRow[] batch,bool preview)
    {
        if (scene==null || batch.Length==0) return;
        Board.Children.Clear();
        var protectedIcons=scene.Frame.Icons.Where(i=>i.IsProtected).Select(i=>i.Id).ToHashSet();
        var accent=preview ? Color.FromRgb(108,202,255) : Color.FromRgb(83,242,195);
        var duration=preview ? 850 : 235;
        var margin=Math.Round(size*.12);
        for (int i=0;i<batch.Length;i++)
        {
            var row=batch[i];
            var from=row.Icon.Position;
            var to=row.Target;
            if (!row.Moves || protectedIcons.Contains(row.Icon.Id) || !row.Icon.IsMovable(scene.Frame.Geometry) ||
                !area.Contains(from) || !area.Contains(to)) continue;
            var image=scene.Pictures.GetValueOrDefault(row.Icon.Id)?.Image;
            double x=from.X-area.Left, y=from.Y-area.Top;
            double dx=to.X-from.X, dy=to.Y-from.Y;
            double distance=Math.Sqrt(dx*dx+dy*dy);
            double bend=Math.Min(size*1.15,distance*.19);
            double delay=(preview ? 320 : 35)*i/(double)batch.Length;
            double Clamp(double start,double end,double offset,double bound) =>
                Math.Clamp(start+end*.5+offset,0,Math.Max(0,bound-size))-start;
            double mx=Clamp(x,dx,-dy/distance*bend,Board.Width);
            double my=Clamp(y,dy,dx/distance*bend,Board.Height);
            var shift=new TranslateTransform();
            var tile=new Border {
                Width=size+2*margin,Height=size+2*margin,
                Padding=new Thickness(margin-2),BorderThickness=new Thickness(2),
                CornerRadius=new CornerRadius(size*.26),
                BorderBrush=new SolidColorBrush(accent),
                Background=new SolidColorBrush(Color.FromArgb(158,20,34,56)),
                RenderTransform=shift,Opacity=0,
                Child=image!=null ? new Image {Source=image,Stretch=Stretch.Uniform} :
                    new TextBlock { Text=string.IsNullOrEmpty(row.Icon.Name) ? "•" :
                        System.Globalization.StringInfo.GetNextTextElement(row.Icon.Name),
                        Foreground=Brushes.White,FontSize=size*.48,
                        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center }
            };
            Canvas.SetLeft(tile,x-margin);
            Canvas.SetTop(tile,y-margin);
            Board.Children.Add(tile);
            DoubleAnimationUsingKeyFrames Glide(double middle,double end) => new() {
                BeginTime=TimeSpan.FromMilliseconds(delay),KeyFrames={
                    new SplineDoubleKeyFrame(middle,TimeSpan.FromMilliseconds(duration*.5),new KeySpline(.42,0,.7,.45)),
                    new SplineDoubleKeyFrame(end,TimeSpan.FromMilliseconds(duration),new KeySpline(.30,.55,.58,1))
                }};
            shift.BeginAnimation(TranslateTransform.XProperty,Glide(mx,dx));
            shift.BeginAnimation(TranslateTransform.YProperty,Glide(my,dy));
            tile.BeginAnimation(OpacityProperty,new DoubleAnimationUsingKeyFrames {
                BeginTime=TimeSpan.FromMilliseconds(delay),KeyFrames={
                    new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(45)),
                    new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(duration)),
                    new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(duration+140))
                }});
            var pulse=new Ellipse { Width=size,Height=size,Stroke=new SolidColorBrush(accent),
                StrokeThickness=3,Opacity=0,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform() };
            Canvas.SetLeft(pulse,to.X-area.Left);
            Canvas.SetTop(pulse,to.Y-area.Top);
            Board.Children.Add(pulse);
            var start=TimeSpan.FromMilliseconds(delay+duration-20);
            var life=TimeSpan.FromMilliseconds(260);
            pulse.BeginAnimation(OpacityProperty,new DoubleAnimation(.9,0,life){BeginTime=start});
            var expand=new DoubleAnimation(.85,1.56,life){BeginTime=start,EasingFunction=new QuadraticEase()};
            pulse.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,expand);
            pulse.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty,expand);
        }
    }

    internal void Reset()
    {
        Visibility=Visibility.Collapsed;
        Board.Children.Clear();
        scene=null;
    }
}
