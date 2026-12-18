using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class AutoPlanWindow : Window
{
    private readonly DesktopFrame frame;
    private readonly OrganizerSettings source;
    private readonly CheckBox[] boxes;
    private readonly HashSet<FileCategory> original;
    private readonly HashSet<FileCategory> chosen;
    internal PartitionProposal? Proposal { get; private set; }

    internal AutoPlanWindow(SettingsWindow parent,DesktopFrame frame,OrganizerSettings settings)
    {
        this.frame=frame;
        source=settings;
        InitializeComponent();
        Resources.MergedDictionaries.Add(parent.Resources);
        if (parent.IsVisible) Owner=parent;
        SettingsWindow.FitWindow(this);
        var area=frame.Geometry.WorkArea;
        Map.Width=720;
        Map.Height=720.0*(area.Bottom-area.Top)/(area.Right-area.Left);
        original=settings.Zones.SelectMany(z=>z.Categories).ToHashSet();
        chosen=new(original);
        PackLeft.IsChecked=source.CompactLeft;
        PackLeft.IsEnabled=!source.Zones.Any(z=>z.IsFallback);
        PackingNote.Text=PackLeft.IsEnabled ? "左侧未分配的图标也会依次补位。" : "已启用“其他”区，左侧补位暂停。";
        var counts=AutoPartitioner.Eligible(frame).CountBy(FileClassifier.Default.Classify).ToDictionary();
        boxes=Enum.GetValues<FileCategory>().Select(type=>
        {
            string label=AutoPartitioner.Label(type);
            int count=counts.GetValueOrDefault(type);
            var box=new CheckBox { Height=30,Tag=type,Content=$"{label} {count}",FontSize=13,
                ToolTip=$"主屏有 {count} 个可识别的{label}图标" };
            box.Click+=TypeClick;
            Types.Children.Add(box);
            return box;
        }).ToArray();
        Rebuild();
    }

    private void SelectAll(object sender,RoutedEventArgs e)
    {
        chosen.Clear();
        if (All.IsChecked==true) chosen.UnionWith(Enum.GetValues<FileCategory>());
        Rebuild();
    }

    private void TypeClick(object sender,RoutedEventArgs e)
    {
        var box=(CheckBox)sender;
        var type=(FileCategory)box.Tag;
        if (box.IsChecked==true) chosen.Add(type); else chosen.Remove(type);
        Rebuild();
    }

    private void Replan(object sender,RoutedEventArgs e) => Rebuild();
    private void Adopt(object sender,RoutedEventArgs e)
    {
        if (Proposal!=null) DialogResult=true;
    }

    private void Rebuild()
    {
        bool keep=KeepGroups.IsChecked==true;
        var selection=keep ? original : chosen;
        All.IsChecked=selection.Count==boxes.Length;
        All.IsEnabled=Types.IsEnabled=!keep;
        foreach (var box in boxes) box.IsChecked=selection.Contains((FileCategory)box.Tag);
        TypeNote.Text=keep ? "按现有分组统计，包含自定义后缀。" :
            "每类单独分区，空类别也会留位。";
        if (source.Zones.Any(z=>z.IsFallback)) TypeNote.Text+=" 已启用“其他”区，未分配类型也会参与。";
        if (source.Zones.Any(z=>z.Extensions.Length>0)) TypeNote.Text+=" 自定义后缀沿用原分区。";
        Map.Children.Clear();
        Accept.IsEnabled=false;
        Proposal=null;
        try
        {
            var rules=source with { CompactLeft=PackLeft.IsChecked==true };
            var proposal=AutoPartitioner.Generate(frame,rules,selection,keep,Fill.IsChecked==true);
            var plan=proposal.Preview;
            int count=proposal.Loads.Sum(x=>x.Count);
            Summary.Text=$"主屏方案   ·   {proposal.Loads.Length} 个分区   ·   {count} 个图标";
            ZoneInfo.Text="图标数 / 可用位置    "+string.Join("    ",proposal.Loads.Select(z=>$"{z.Name} {z.Count}/{z.Capacity}"));
            Warning.Text=string.Join(" ",plan.Warnings);
            int compact=plan.Rows.Count(r=>r.Status==Placement.CompactLeft);
            int outsiders=plan.Rows.Count(r=>r.Status==Placement.MoveOutside);
            int total=plan.Targets.Count;
            Footer.Text=$"仅更新草稿。整理时预计移动 {total} 个图标"+
                (compact+outsiders==0 ? "。" : $"（分区整理 {total-compact-outsiders} 个"+
                    (compact>0 ? $"，左侧补位 {compact} 个" : "")+
                    (outsiders>0 ? $"，移出分区 {outsiders} 个" : "")+"）。");
            Draw(proposal);
            Proposal=proposal;
            Accept.IsEnabled=true;
        }
        catch (ArgumentException ex)
        {
            Summary.Text="暂时没有可用方案";
            Warning.Text=ex.Message;
            ZoneInfo.Text="";
            Footer.Text="可以修改右侧选项，或取消返回。";
        }
    }

    private static Brush Ink(string value)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    private void Draw(PartitionProposal proposal)
    {
        var area=frame.Geometry.WorkArea;
        double scale=Map.Width/(area.Right-area.Left);
        var zones=proposal.Settings.Zones;
        var labels=new List<Border>();
        for (int i=0;i<zones.Length;i++)
        {
            var z=zones[i];
            var load=proposal.Loads[i];
            var palette=SettingsWindow.Palette(i);
            double width=(z.Area.Right-z.Area.Left)*Map.Width;
            double height=(z.Area.Bottom-z.Area.Top)*Map.Height;
            var tile=new Border { Width=width,Height=height,Padding=new(2),
                Child=new Border {CornerRadius=new(9), BorderThickness=new(2),
                    Background=Ink(palette.Fill),BorderBrush=Ink(palette.Line)} };
            Canvas.SetLeft(tile,z.Area.Left*Map.Width);
            Canvas.SetTop(tile,z.Area.Top*Map.Height);
            Map.Children.Add(tile);
            var text=new StackPanel { HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text=z.Name,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Center,
                Foreground=Ink(palette.Text),FontSize=17 });
            text.Children.Add(new TextBlock { Text=$"{load.Count} / {load.Capacity}",TextAlignment=TextAlignment.Center,
                Foreground=Ink(load.Count>load.Capacity ? "#AF4618" : palette.Text),FontSize=15 });
            var label=new Border { Width=width,Height=height,Padding=new Thickness(6),ToolTip=$"{z.Name}，{load.Count} 个图标，可放 {load.Capacity} 个",
                Background=Brushes.Transparent,Child=new Viewbox { StretchDirection=StretchDirection.DownOnly,
                    Child=new Border {Background=Ink("#ECFFFFFF"),CornerRadius=new(6),Padding=new(7,4,7,4),Child=text} } };
            Canvas.SetLeft(label,z.Area.Left*Map.Width);
            Canvas.SetTop(label,z.Area.Top*Map.Height);
            labels.Add(label);
        }
        var spacing=frame.Geometry.Spacing;
        double size=Math.Clamp(Math.Min(spacing.X,spacing.Y)*scale*.36,4,14);
        var colors=zones.Select((z,i)=>(z.Name,Brush:Ink(SettingsWindow.Palette(i).Line))).ToDictionary(p=>p.Name,p=>p.Brush);
        foreach (var row in proposal.Preview.Rows.Where(r=>area.Contains(r.Target)))
        {
            bool assigned=row.Status is Placement.CrossZone or Placement.Reorder or Placement.InPlace;
            var mark=new Rectangle { Width=size,Height=size,RadiusX=size*.28,RadiusY=size*.28,
                Fill=assigned ? colors[row.Zone] : Ink("#A3B3C9"),Opacity=.8 };
            Canvas.SetLeft(mark,(row.Target.X-area.Left+spacing.X*.4)*scale-size/2);
            Canvas.SetTop(mark,(row.Target.Y-area.Top+spacing.Y*.4)*scale-size/2);
            Map.Children.Add(mark);
        }
        foreach (var label in labels) Map.Children.Add(label);
    }
}
