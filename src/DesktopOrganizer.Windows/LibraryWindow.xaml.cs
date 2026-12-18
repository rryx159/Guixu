using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class LibraryWindow : Window
{
    private readonly LayoutLibrary library;
    private readonly IDesktopReader desktop;
    private readonly bool pinMode;
    private readonly IconScene? scene;
    private readonly ImmutableHashSet<string> initial;
    private readonly HashSet<string> chosen;
    private DesktopFrame frame;
    private RestorePlan? preview;
    internal RestorePlan? Requested { get; private set; }

    internal LibraryWindow(SettingsWindow parent,LayoutLibrary library,IDesktopReader desktop,
        DesktopFrame frame,IconScene? scene,bool pinMode)
    {
        this.library=library;
        this.desktop=desktop;
        this.frame=frame;
        this.scene=scene;
        this.pinMode=pinMode;
        initial=library.Pins();
        chosen=new(initial);
        InitializeComponent();
        Resources.MergedDictionaries.Add(parent.Resources);
        if (parent.IsVisible) Owner=parent;
        SettingsWindow.FitWindow(this);
        Heading.Text=pinMode ? "始终固定图标" : "布局存档";
        Title="归序 · "+Heading.Text;
        Accept.Content=pinMode ? "保存固定名单" : "恢复此布局";
        if (pinMode)
        {
            PinPage.Visibility=Visibility.Visible;
            Hint.Text="勾选后，整理、补位、恢复存档和撤销都会跳过这些图标。仍可在桌面上手动拖动它们。";
            Status.Text="系统图标始终固定。保存后立即生效。";
            DrawPins();
        }
        else
        {
            ArchivePage.Visibility=Visibility.Visible;
            Hint.Text="保存主屏图标的当前位置。存档会长期保留，恢复前自动备份，之后可以撤销。";
            Status.Text="只记录图标位置，不复制文件或更改整理规则。";
            Reload();
        }
    }

    private void Error(Exception ex) => Status.Text=ex is ArgumentException or InvalidOperationException
        ? ex.Message : "无法读取桌面或保存记录，请稍后重试。";

    private void FilterPins(object sender,RoutedEventArgs e) => DrawPins();
    private void DrawPins()
    {
        IconList.Children.Clear();
        var icons=frame.PrimaryIcons.ToArray();
        var unique=frame.Icons.CountBy(i=>i.Id).ToDictionary();
        var query=Search.Text.Trim();
        foreach (var icon in icons.OrderBy(i=>i.Kind==IconKind.System).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase))
        {
            bool system=icon.Kind==IconKind.System;
            bool selected=system || chosen.Contains(icon.Id);
            if (OnlyPinned.IsChecked==true && !selected || !icon.Name.Contains(query,StringComparison.OrdinalIgnoreCase)) continue;
            bool editable=(icon.Kind is IconKind.File or IconKind.Folder) && icon.Id.Length>0 && unique[icon.Id]==1;
            var line=new DockPanel {Margin=new(12,4,14,4)};
            var detail=new TextBlock {Text=system ? "系统固定" : !editable ? "暂不可选" :
                AutoPartitioner.Label(FileClassifier.Default.Classify(icon))+(icon.FromPublicDesktop ? " · 公共桌面" : ""),
                VerticalAlignment=VerticalAlignment.Center,FontSize=12,Foreground=system ? Brushes.Teal : Brushes.SlateGray};
            DockPanel.SetDock(detail,Dock.Right);
            line.Children.Add(detail);
            var box=new CheckBox {Tag=icon.Id,IsChecked=selected,IsEnabled=editable,Width=30,
                ToolTip=system ? "系统图标不能取消固定" : icon.Name};
            System.Windows.Automation.AutomationProperties.SetName(box,icon.Name);
            box.Click+=(_,_)=>{
                if (box.IsChecked==true) chosen.Add(icon.Id); else chosen.Remove(icon.Id);
                if (OnlyPinned.IsChecked==true) DrawPins(); else UpdateCount();
            };
            line.Children.Add(box);
            line.Children.Add(new Image {Source=scene?.Pictures.GetValueOrDefault(icon.Id)?.Image,Width=29,Height=29,Margin=new(0,0,12,0)});
            var name=new TextBlock {Text=string.IsNullOrWhiteSpace(icon.Name) ? "未识别的图标" : icon.Name,
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=icon.Name,
                Margin=new(0,0,12,0)};
            if (editable)
            {
                name.Cursor=System.Windows.Input.Cursors.Hand;
                name.MouseLeftButtonUp+=(_,_)=>{box.IsChecked=box.IsChecked!=true; box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));};
            }
            line.Children.Add(name);
            IconList.Children.Add(new Border {Child=line,BorderBrush=Brushes.AliceBlue,BorderThickness=new(0,0,0,1)});
        }
        UpdateCount();
    }
    private void UpdateCount()
    {
        Count.Text=$"显示 {IconList.Children.Count} 个    ·    主屏手动固定 {frame.PrimaryIcons.Count(i=>chosen.Contains(i.Id))} 个    ·    系统固定 {frame.PrimaryIcons.Count(i=>i.Kind==IconKind.System)} 个";
        Accept.IsEnabled=!initial.SetEquals(chosen);
    }

    private void NameChanged(object sender,TextChangedEventArgs e) =>
        Placeholder.Visibility=LayoutName.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
    private void CaptureClick(object sender,RoutedEventArgs e)
    {
        try
        {
            frame=desktop.Read();
            var item=library.Capture(LayoutName.Text,frame);
            LayoutName.Clear();
            Reload();
            Status.Text=$"已保存“{item.Name}”，共 {item.Positions.Count} 个图标。";
        }
        catch (Exception ex) { Error(ex); }
    }
    private void DeleteClick(object sender,RoutedEventArgs e)
    {
        if (Layouts.SelectedItem is not SavedLayout selected ||
            MessageBox.Show(this,$"删除存档“{selected.Name}”？桌面图标和文件都会保留。","删除存档",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try { library.Remove(selected); Reload(); Status.Text="已删除该存档。"; }
        catch (Exception ex) { Error(ex); }
    }
    private void Reload()
    {
        Layouts.ItemsSource=library.All();
        Layouts.SelectedIndex=Layouts.Items.Count>0 ? 0 : -1;
        ShowPreview();
    }
    private void SelectLayout(object sender,SelectionChangedEventArgs e) => ShowPreview();
    private void ShowPreview()
    {
        Map.Children.Clear();
        var item=Layouts.SelectedItem as SavedLayout;
        Delete.IsEnabled=item!=null;
        preview=item?.Preview(frame);
        Summary.Text=preview?.Summary ?? "";
        Accept.IsEnabled=preview?.Targets.Count>0;
        Empty.Visibility=item==null ? Visibility.Visible : Visibility.Collapsed;
        Legend.Visibility=Map.Visibility=preview is { Warning:null } ? Visibility.Visible : Visibility.Collapsed;
        if (preview==null || preview.Warning!=null) return;
        var g=frame.Geometry;
        var work=g.WorkArea;
        Map.Width=work.Right-work.Left;
        Map.Height=work.Bottom-work.Top;
        var size=Math.Min(g.Spacing.X,g.Spacing.Y)*.55;
        foreach (var icon in frame.PrimaryIcons)
        {
            bool moving=preview.Targets.TryGetValue(icon.Id,out var p);
            if (!moving) p=icon.Position;
            var mark=new Border {Width=size,Height=size,CornerRadius=new(size*.24),ToolTip=icon.Name,
                Background=icon.IsProtected ? Brushes.SeaGreen : moving ? Brushes.RoyalBlue : Brushes.LightSlateGray};
            Canvas.SetLeft(mark,p.X-work.Left+size*.28);
            Canvas.SetTop(mark,p.Y-work.Top+size*.24);
            Map.Children.Add(mark);
        }
    }

    private void AcceptClick(object sender,RoutedEventArgs e)
    {
        try
        {
            if (pinMode) library.SetPins(initial,chosen.ToImmutableHashSet());
            else
            {
                if (Layouts.SelectedItem is not SavedLayout item || preview==null) return;
                var latest=desktop.Read();
                if (latest.Geometry!=frame.Geometry || latest.SkippedDuringRead!=frame.SkippedDuringRead ||
                    !latest.Icons.OrderBy(i=>i.Id).SequenceEqual(frame.Icons.OrderBy(i=>i.Id)))
                {
                    frame=latest;
                    ShowPreview();
                    Status.Text="桌面已变化，预览已更新，请重新确认。";
                    return;
                }
                if (preview.Targets.IsEmpty || MessageBox.Show(this,$"恢复“{item.Name}”？\n{preview.Summary}",
                    "恢复布局",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                Requested=preview;
            }
            DialogResult=true;
        }
        catch (Exception ex) { Error(ex); }
    }
}
