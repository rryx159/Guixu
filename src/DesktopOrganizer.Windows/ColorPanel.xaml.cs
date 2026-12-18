using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class ColorPanel : UserControl
{
    private static readonly string[] Types = ["文档","图片","视频","音频","压缩包","快捷方式","文件夹","其他"];
    private static readonly string[] Palette = ["#DC4153","#F08332","#E9BD22","#16A472","#3274E8","#9052CC","#727C90"];
    private static readonly string[] Options = ["自动",..ColorPlanner.Names];
    private static Brush Ink(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    private static Brush Swatch(IconTone? tone) => Ink(tone == null ? "#C9D1DE" : Palette[(int)tone]);
    private static bool Assigned(PlanRow r) => r.Status is Placement.Reorder or Placement.InPlace;
    private OrganizerSettings settings = OrganizerSettings.Preset(Split.Columns);
    private ColorChoices? store;
    private Dictionary<string,IconTone> choices = new();
    private IconScene? scene;
    internal IconScene? Scene => scene;
    private int request;
    internal bool Loading { get; private set; }
    internal Action<DesktopFrame,LayoutPlan>? PlanChanged { get; set; }
    internal Action<ImmutableArray<FileCategory>>? TypesChanged { get; set; }

    public ColorPanel()
    {
        InitializeComponent();
        foreach (var type in Enum.GetValues<FileCategory>())
        {
            var box = new CheckBox { Tag=type, Content=Types[(int)type] };
            box.Click += Filter;
            Filters.Children.Add(box);
        }
        SetView(false);
    }

    internal async Task Reload(IIconReader reader, ColorChoices storage, OrganizerSettings draft)
    {
        Loading = true;
        int generation = ++request;
        settings = draft;
        store = storage;
        scene = null;
        ClearResults();
        foreach (CheckBox box in Filters.Children) box.IsChecked = draft.ColorTypes.Contains((FileCategory)box.Tag);
        All.IsChecked = Filters.Children.Cast<CheckBox>().All(x=>x.IsChecked==true);
        Summary.Text = "正在读取主屏图标…";
        ShowNotice("");
        try
        {
            var result = await SettingsWindow.Sta(() => (Colors:storage.Load(),Scene:reader.ReadImages()));
            if (generation != request) return;
            choices = result.Colors;
            scene = result.Scene;
            Draw();
        }
        catch
        {
            if (generation != request) return;
            scene = null;
            ClearResults();
            Summary.Text = "未能生成预演";
            ShowNotice("未能读取桌面或已保存的颜色，请检查后点击“仅预演”重试。");
        }
        finally { if (generation==request) Loading=false; }
    }

    private void Filter(object sender,RoutedEventArgs e)
    {
        var boxes = Filters.Children.Cast<CheckBox>().ToArray();
        if (sender==All) foreach (var b in boxes) b.IsChecked=All.IsChecked;
        All.IsChecked = boxes.All(b=>b.IsChecked==true);
        settings = settings with { ColorTypes=[..boxes.Where(b=>b.IsChecked==true).Select(b=>(FileCategory)b.Tag)] };
        TypesChanged?.Invoke(settings.ColorTypes);
        Draw();
    }

    private void SwitchView(object sender,RoutedEventArgs e) => SetView(sender==MapButton);
    private void SetView(bool map)
    {
        ListPane.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        MapPane.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new[] {ListButton,MapButton})
        {
            bool on = (b==MapButton)==map;
            b.Background=Ink(on ? "#EDF3FF" : "#FFFFFF");
            b.Foreground=Ink(on ? "#2156D7" : "#465977");
        }
    }

    private void ShowNotice(string message)
    {
        Notice.Text=message;
        Notice.Visibility=message.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearResults()
    {
        Legend.Children.Clear();
        Items.Children.Clear();
        Map.Children.Clear();
    }

    private static StackPanel Chip(IconTone? tone,string text)
    {
        var panel = new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center };
        panel.Children.Add(new Ellipse { Width=11,Height=11,Fill=Swatch(tone),Margin=new(0,0,6,0) });
        panel.Children.Add(new TextBlock { Text=text,FontSize=13,Foreground=Ink("#394E6A") });
        return panel;
    }

    private void Draw()
    {
        if (scene==null) return;
        var detected = scene.Pictures.ToDictionary(p=>p.Key,p=>p.Value.Detected);
        var plan = ColorPlanner.Plan(scene.Frame,settings,detected,choices);
        var rows = plan.Rows.Where(r=>r.Status!=Placement.Secondary).ToArray();
        var grouped = rows.Where(Assigned).ToArray();
        Summary.Text=$"分区内预演   {grouped.Length} / {rows.Length} 个参与";
        ShowNotice(string.Join(" ",plan.Warnings));
        ClearResults();
        foreach (var tone in ColorPlanner.Order)
        {
            string label=ColorPlanner.Label(tone);
            var chip=Chip(tone,$"{label} {grouped.Count(r=>r.Zone==label)}");
            chip.Margin=new(0,0,15,6);
            Legend.Children.Add(chip);
        }
        var g=scene.Frame.Geometry;
        var area=g.WorkArea;
        Map.Width=area.Right-area.Left;
        Map.Height=area.Bottom-area.Top;
        var counts=scene.Frame.Icons.CountBy(i=>i.Id).ToDictionary();
        foreach (var row in rows)
        {
            var icon=row.Icon;
            var picture=scene.Pictures.GetValueOrDefault(icon.Id);
            var tone=choices.TryGetValue(icon.Id,out var manual) ? manual : picture?.Detected;
            string name=string.IsNullOrWhiteSpace(icon.Name) ? "未命名图标" : icon.Name;
            string status=row.Status switch
            {
                Placement.System => "系统图标 · 保留原位",
                Placement.Pinned => "手动固定 · 保留原位",
                Placement.Excluded => "未勾选 · 保留原位",
                Placement.Full => "空间不足 · 保留原位",
                Placement.Unverified => "未识别 · 保留原位",
                _ => row.Region+" · "+Types[(int)row.Category]+" · "+row.Zone+"组"+(row.Moves ? "" : " · 已就位")
            };
            var entry = new DockPanel { Margin=new(8,6,8,6) };
            var box = new ComboBox { ItemsSource=Options,Width=105,Height=30,Padding=new(7,3,0,0),
                SelectedIndex=!icon.IsProtected && choices.ContainsKey(icon.Id) ? ColorPlanner.Order.IndexOf(manual)+1 : 0, Tag=icon.Id,
                IsEnabled=icon.Id.Length>0 && icon.IsMovable(g) && counts[icon.Id]==1 };
            if (icon.IsProtected) box.Visibility=Visibility.Hidden;
            box.SelectionChanged += Correct;
            DockPanel.SetDock(box,Dock.Right);
            entry.Children.Add(box);
            var chip=icon.IsProtected ? Chip(null,"不参与") : Chip(picture?.Detected,ColorPlanner.Label(picture?.Detected));
            chip.Width=98;
            DockPanel.SetDock(chip,Dock.Right);
            entry.Children.Add(chip);
            entry.Children.Add(new Image { Source=picture?.Image,Width=34,Height=34,Margin=new(0,0,12,0) });
            var words=new StackPanel { VerticalAlignment=VerticalAlignment.Center, ToolTip=name };
            words.Children.Add(new TextBlock { Text=name,TextTrimming=TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text=status,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=status,FontSize=12,Foreground=Ink("#617693") });
            entry.Children.Add(words);
            Items.Children.Add(new Border { Child=entry, BorderBrush=Ink("#EBEFF6"),BorderThickness=new(0,0,0,1) });

            double size=Math.Min(g.Spacing.X,g.Spacing.Y)*.69;
            var tile=new Border { Width=size,Height=size,Padding=new(3),CornerRadius=new(7),
                Background=Brushes.White,BorderThickness=new(0,0,0,Math.Max(3,size*.1)),
                BorderBrush=Assigned(row) ? Swatch(tone) : Brushes.Transparent,Opacity=Assigned(row)?1:.58,
                ToolTip=name+" · "+status,Child=new Image { Source=picture?.Image } };
            Canvas.SetLeft(tile,row.Target.X-area.Left);
            Canvas.SetTop(tile,row.Target.Y-area.Top);
            Map.Children.Add(tile);
        }
        PlanChanged?.Invoke(scene.Frame,plan);
    }

    private void Correct(object sender,SelectionChangedEventArgs e)
    {
        var box=(ComboBox)sender;
        if (!box.IsEnabled || box.SelectedIndex<0 || store==null) return;
        string id=(string)box.Tag;
        try { choices=store.Set(id,box.SelectedIndex==0 ? null : ColorPlanner.Order[box.SelectedIndex-1]); }
        catch
        {
            box.SelectionChanged -= Correct;
            box.SelectedIndex=choices.TryGetValue(id,out var prior) ? ColorPlanner.Order.IndexOf(prior)+1 : 0;
            box.SelectionChanged += Correct;
            ShowNotice("未能保存颜色，已保留原来的选择。请稍后重试。");
            return;
        }
        Draw();
    }
}
