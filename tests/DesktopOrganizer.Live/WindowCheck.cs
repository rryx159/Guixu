using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using DesktopOrganizer.Core;
using DesktopOrganizer.Windows;

namespace DesktopOrganizer.Live;

// Exercise real XAML and button handlers without connecting to Explorer or showing a window.
internal sealed class WindowCheck : IDesktopPositioner, ILayoutStore, IIconReader
{
    private readonly DesktopFrame before = new(new(new(0,0,1920,1080), new(0,0,1920,1040),
        default, new(100,100), 144, false, true), [new("a", new(21,2), IconKind.File)]);
    private DesktopFrame frame;
    private int writes;
    private bool useImageFrame;
    private LayoutState state = new();
    private WindowCheck() { frame = before; }
    public bool PositionsTogether => true;
    public DesktopFrame Read() => frame;
    public IconScene ReadImages()
    {
        uint[] swatches = [0xffde374e,0xffed8021,0xfff2c335,0xff26965c,0xff2860c5,0xff852acd,0xff626262];
        string[] labels = ["旅行计划","笔记","读书清单","每月统计","音乐播放器","相册","项目资料","演讲稿","图书馆","资料归档","课程表","回收站"];
        var icons = labels.Select((name,i)=>new DesktopIcon(i.ToString(),new(100*(i/10),100*(i%10)),
            i==11 ? IconKind.System : IconKind.File,i%2==0 ? ".txt" : ".lnk"){Name=name}).ToArray();
        var pictures = new Dictionary<string,IconPicture>();
        for (int i=0;i<icons.Length;i++)
        {
            var image=BitmapSource.Create(32,32,96,96,PixelFormats.Bgra32,null,
                Enumerable.Repeat(swatches[i%7],32*32).ToArray(),128);
            image.Freeze();
            pictures[icons[i].Id]=new(image,(IconTone)((i+3)%7));
        }
        return new(useImageFrame ? frame : before with { Icons=[..icons] },pictures);
    }
    public void Position(Func<DesktopFrame,IReadOnlyDictionary<string,Pixel>> prepare)
    {
        var plan = prepare(frame);
        if (plan.Count==0) return;
        writes++;
        frame = frame with { Icons = [..frame.Icons.Select(i =>
            plan.TryGetValue(i.Id,out var point) ? i with { Position=point } : i)] };
    }

    public IDisposable Lock() => new System.IO.MemoryStream();
    public LayoutState Load() => state;
    public void Save(LayoutState value) => state = value;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point32 point);

    public static int CheckOverlay()
    {
        // Empty native layer only. No icon or preview is ever drawn over a user's desktop.
        var reader=new ShellDesktop();
        var scene=reader.ReadImages();
        var g=scene.Frame.Geometry;
        var point=new Point32 { X=g.WorkArea.Left+70,Y=g.WorkArea.Top+70 };
        var hit=WindowFromPoint(point);
        var panel=new MotionPanel();
        panel.Begin(scene);
        var window=new DesktopOverlay(panel,g);
        try
        {
            window.Open(scene);
            window.UpdateLayout();
            var origin=panel.Board.PointToScreen(default);
            var end=panel.Board.PointToScreen(new Point(panel.Board.Width,panel.Board.Height));
            bool through=hit==WindowFromPoint(point);
            Console.WriteLine($"主屏缩放 {g.Dpi*100/96}%，图标尺寸 {scene.IconPixels}，透明层 {origin} 至 {end}，鼠标穿透 {through}");
            if (!through || Math.Abs(origin.X-g.WorkArea.Left)>1 || Math.Abs(origin.Y-g.WorkArea.Top)>1 ||
                Math.Abs(end.X-g.WorkArea.Right)>1 || Math.Abs(end.Y-g.WorkArea.Bottom)>1) return 1;
        }
        catch(Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        finally { panel.Reset(); window.Dismiss(); }
        var after=reader.Read();
        int same=scene.Frame.Icons.Intersect(after.Icons).Count();
        Console.WriteLine($"桌面身份和位置相同 {same}/{scene.Frame.Icons.Length}，透明层已关闭。");
        return same==scene.Frame.Icons.Length && same==after.Icons.Length ? 0 : 3;
    }

    public static int CheckQuick()
    {
        var fake=new WindowCheck {useImageFrame=true};
        var engine=new LayoutEngine(fake,fake,ordered:true);
        var store=new SettingsStore(Path.Combine(Path.GetTempPath(),"Organizer-menu-tests",Guid.NewGuid().ToString("N")));
        static void Require(bool value,string reason)
        {
            if (!value) throw new Exception(reason);
        }
        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }
        Require(Refused(()=>QuickPlan.Read(store,fake,false)),"Missing settings should not move icons");
        var types=OrganizerSettings.Preset(Split.Columns).Assign(1,FileCategory.Document,true);
        store.Save(types);
        var start=fake.before with { Icons=[..Enumerable.Range(0,40).Select(i=>
            new DesktopIcon(i.ToString(),new(100*(i/10),100*(i%10)),IconKind.File,".txt") {Name="文档"+i})] };
        fake.frame=start;
        var plan=QuickPlan.Read(store,fake,true);
        Require(plan.Layout.Steps.Length==40 && plan.Layout.Targets.Count==40,"Expected independent moves");
        int animated=0;
        var message=plan.Apply(store,engine,batch=>{
            if (fake.state.Pending!=null && fake.writes==0 && batch.Length==40) animated++;
        });
        Require(animated==1 && fake.writes==1 && message.Contains("按类型") &&
            fake.frame.Icons.SequenceEqual(plan.Layout.Simulate(start).Icons),"Batch or animation incorrect");
        var saved=fake.state;
        Require(QuickPlan.Read(store,fake,true).Apply(store,engine,null).Contains("无需移动") &&
            fake.state==saved && fake.writes==1,"Empty plan replaced backup");
        Require(engine.Undo().Changed==40 && fake.writes==2 && fake.frame.Icons.SequenceEqual(start.Icons),"Bulk undo failed");
        Console.WriteLine("模拟按类型整理 40 个图标，40 个独立步骤合为 1 次定位、1 次动画。重复整理 0 次定位，撤销 1 次定位。");
        fake.frame=start with {Geometry=start.Geometry with {AutoArrange=true}};
        Require(Refused(()=>QuickPlan.Read(store,fake,false)),"Auto arrange ignored");
        fake.frame=start;
        var adjusted=plan.Apply(store,engine,_=>{
            var added=new DesktopIcon("new",plan.Layout.Targets["0"],IconKind.File);
            fake.frame=start with {Icons=[..start.Icons.Skip(2),added]};
        });
        Require(adjusted.Contains("消失 2") && fake.frame.Icons.Last().Id=="new" &&
            fake.state.Last?.Targets.Count==38,"Changed icons not handled");
        fake.state=new();
        fake.useImageFrame=false;
        fake.frame=fake.ReadImages().Frame;
        fake.useImageFrame=true;
        var original=fake.frame;
        var colors=types with {Mode=SortMode.ByColor,ColorTypes=[FileCategory.Shortcut],AnimateMoves=false};
        store.Save(colors);
        Require(Refused(()=>plan.Apply(store,engine,null)),"Stale plan accepted");
        store.Choices.Set("1",IconTone.Blue);
        var color=QuickPlan.Read(store,fake,false);
        Require(color.Layout.Rows.Single(r=>r.Icon.Id=="1").Zone=="蓝" && color.Layout.Moves.Any() &&
            color.Layout.Moves.All(r=>r.Icon.Extension==".lnk" && r.Icon.Kind==IconKind.File),"Color filter or override lost");
        store.Choices.Set("1",IconTone.Green);
        Require(Refused(()=>color.Apply(store,engine,null)),"Stale correction accepted");
        store.Choices.Set("1",IconTone.Blue);
        var pinnedId=color.Layout.Moves.First().Icon.Id;
        store.Library.SetPins(store.Library.Pins(),store.Library.Pins().Add(pinnedId));
        fake.frame=store.Library.Protect(fake.frame);
        var locked=QuickPlan.Read(store,fake,false);
        Require(locked.Layout.Rows.Single(r=>r.Icon.Id==pinnedId).Status==Placement.Pinned &&
            !locked.Layout.Targets.ContainsKey(pinnedId),"Menu missed a manually pinned icon");
        store.Library.SetPins(store.Library.Pins(),store.Library.Pins().Clear());
        fake.frame=original;
        int prior=fake.writes;
        string notice="";
        int code=QuickArrange.Run(fake,store,engine,(text,error)=>{
            if (!error && Application.Current.Windows.Count==0) notice=text;
            return Task.CompletedTask;
        });
        Require(code==0 && notice.Contains("按颜色") && fake.writes==prior+1 &&
            fake.frame.Icons.SequenceEqual(color.Layout.Simulate(original).Icons),"Menu did not honor saved mode");
        Require(engine.Undo().Changed==color.Layout.Targets.Count && fake.frame.Icons.SequenceEqual(original.Icons),"Color undo failed");
        Console.WriteLine("模拟右键入口通过，使用保存的颜色模式、勾选和手动颜色，无设置窗口，收到完成提示，撤销位置一致。");
        return 0;
    }

    public static int Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        foreach (var link in new[]{ (@"%WINDIR%\System32\notepad.exe",""),(@"%SystemRoot%\explorer.exe",""),
            ("ms-settings:display",""),("ms-windows-store://home",""),("","Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            (@"shell:AppsFolder\Microsoft.Windows.Photos_8wekyb3d8bbwe!App",""),("","MSEdge"),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Microsoft\Edge\Application\msedge.exe"),"") })
            if (SystemShortcuts.Classify(link.Item1,link.Item2)!=IconKind.System) throw new Exception("System app not protected");
        foreach (var target in new[]{@"D:\Games\notepad.exe",@"C:\Windows-old\cmd.exe","steam://rungameid/1",
            "https://example.org/ms-settings:",@"shell:AppsFolder\Vendor.Other_123!App"})
            if (SystemShortcuts.Classify(target,"")!=IconKind.File) throw new Exception("Ordinary link locked");
        if (SystemShortcuts.Classify("","")!=IconKind.Unverified) throw new Exception("Unverified link movable");
        Console.WriteLine("系统应用识别通过，Windows 工具、设置、商店、照片和 Edge 已保护，普通程序和游戏链接可整理。");
        var fake = new WindowCheck();
        var engine = new LayoutEngine(fake,fake);
        engine.Arrange(fake.before, new Dictionary<string,Pixel> { ["a"]=new(421,402) });
        var saved = fake.state.Last!;
        foreach (var interrupted in new[] { false, true })
        {
            fake.state = interrupted ? new(Pending: saved) : new(Last: saved);
            fake.frame = fake.before with { Icons = [fake.before.Icons[0] with { Position = new(421,402) }] };
            var window = new UndoWindow(engine, fake);
            var button = (Button)window.FindName("Action");
            if (!button.IsEnabled || (string)button.Content != (interrupted ? "恢复原布局" : "撤销上次整理")) return 1;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (button.IsEnabled || fake.frame.Icons[0] != fake.before.Icons[0] || fake.state.Restorable != null) return 2;
            window.Close();
        }
        fake.state = new(Last: saved);
        var original = fake.before.Geometry;
        fake.frame = fake.frame with { Icons = [fake.before.Icons[0] with { Position = new(421,402) }],
            Geometry = original with { Dpi = 96 } };
        var blocked = new UndoWindow(engine, fake);
        if (((Button)blocked.FindName("Action")).IsEnabled ||
            !((TextBlock)blocked.FindName("Notice")).Text.Contains("缩放")) return 3;
        var recheck = (Button)blocked.FindName("Recheck");
        var undo = (Button)blocked.FindName("Action");
        fake.frame = fake.frame with { Geometry = original with { Primary = new(0,0,1280,720) } };
        recheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (undo.IsEnabled || fake.state.Last != saved) return 4;
        fake.frame = fake.frame with { Geometry = original };
        recheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!undo.IsEnabled || fake.state.Last != saved) return 5;
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (fake.frame.Icons[0] != fake.before.Icons[0] || fake.state.Restorable != null) return 6;
        blocked.Close();
        fake.state = new(Last: saved);
        var initial = fake.frame;
        var preview = new PreviewWindow(fake);
        ((Button)preview.FindName("Reload")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (((DataGrid)preview.FindName("Rows")).Items.Count != initial.Icons.Length ||
            fake.frame != initial || fake.state.Last != saved) return 7;
        preview.Close();
        CheckEditor(fake);
        Console.WriteLine("WPF 通过，预演及刷新不修改布局或备份，显示设置复原后重新检查并成功撤销。");
        return 0;
    }

    private static void CheckEditor(WindowCheck fake)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Organizer-window-tests", Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(directory);
        var engine = new LayoutEngine(fake,fake,ordered:true);
        var editor = new SettingsWindow(engine,fake,store);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Render(SettingsWindow window,int width,int height,string? file)
        {
            var root = window.Page;
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            foreach (var b in new[] {window.ArrangeButton,window.UndoButton,window.PreviewButton,
                window.PlayButton,window.SaveButton,window.MenuButton,window.TypeMode,window.ColorMode,window.PinsButton,window.ArchiveButton,
                window.NewZone,window.DeleteZone,window.Four,window.AutoPlanButton})
            {
                if (window.ZonesPanel.Visibility!=Visibility.Visible &&
                    (b==window.NewZone || b==window.DeleteZone || b==window.Four || b==window.AutoPlanButton)) continue;
                var p = b.TranslatePoint(new Point(),root);
                if (p.X < 0 || p.Y < 0 || p.X+b.ActualWidth > width+1 || p.Y+b.ActualHeight > height+1)
                    throw new Exception("Button clipped: " + b.Name);
            }
            if (file!=null) Snapshot(root,width,height,file);
        }
        static void Snapshot(FrameworkElement root,int width,int height,string file)
        {
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var target = new RenderTargetBitmap(width*3/2,height*3/2,144,144,PixelFormats.Pbgra32);
            target.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            using var stream = File.Create(Path.Combine(AppContext.BaseDirectory,file));
            png.Save(stream);
        }
        Render(editor,1124,750,"settings-150.png");
        var scene=fake.ReadImages();
        var sample=scene.Frame;
        var library=new LayoutLibrary(Path.Combine(directory,"library"));
        var pins=new LibraryWindow(editor,library,fake,sample,scene,true);
        if (pins.Accept.IsEnabled || pins.IconList.Children.Count!=12) throw new Exception("Pin list unavailable");
        var box=((DockPanel)((Border)pins.IconList.Children[0]).Child).Children.OfType<CheckBox>().Single();
        Toggle(box,true);
        Snapshot(pins.Surface,790,560,"pins-150.png");
        Toggle(pins.OnlyPinned,true);
        if (!pins.Accept.IsEnabled || pins.IconList.Children.Count!=2) throw new Exception("Pin selection failed");
        pins.Search.Text="回收";
        if (pins.IconList.Children.Count!=1 || ((DockPanel)((Border)pins.IconList.Children[0]).Child)
            .Children.OfType<CheckBox>().Single().IsEnabled) throw new Exception("System pin unlocked");
        pins.Close();
        library.Capture("日常桌面",sample);
        library.Capture("工作桌面",sample with { Icons=[..sample.Icons.Select((icon,index)=>index<4 ?
            icon with {Position=new(1700,100*index)} : icon)] });
        library.SetPins(library.Pins(),library.Pins().Add("8"));
        var archives=new LibraryWindow(editor,library,fake,library.Protect(sample),scene,false);
        Snapshot(archives.Surface,790,560,"layouts-150.png");
        if (!archives.Accept.IsEnabled || !archives.Summary.Text.Contains("4 个")) throw new Exception("Archive preview missing");
        archives.Layouts.SelectedIndex=1;
        if (archives.Accept.IsEnabled || archives.Layouts.Items.Count!=2) throw new Exception("Empty restore enabled");
        archives.Close();
        Console.WriteLine("归序窗口通过。固定名单、搜索、系统锁定和存档切换，未定位图标。");
        void Drag(double x, double y, double endX, double endY)
        {
            var b = editor.Board;
            if (!editor.BeginDrag(new(x*b.Width,y*b.Height))) throw new Exception("Drag start failed");
            editor.FinishDrag(new(endX*b.Width,endY*b.Height));
        }
        Drag(.499,.5,.4,.5);
        Click(editor.SaveButton);
        if (store.Load().Zones[0].Area.Right != .4 || store.Load().Zones[1].Area.Left != .4)
            throw new Exception("Shared edge was not resized");
        Click(editor.NewZone);
        Drag(.65,.5,1,1);
        Click(editor.SaveButton);
        if (store.Load().Zones.Length != 3) throw new Exception("Create gesture failed");
        Drag(.8,.75,.6,.75);
        Click(editor.SaveButton);
        if (store.Load().Zones[2].Area.Left != .45) throw new Exception("Move gesture failed");
        Drag(.6,.75,.35,.75);
        Click(editor.SaveButton);
        if (store.Load().Zones[2].Area.Left != .45) throw new Exception("Accepted overlap");
        Click(editor.Back);
        Click(editor.Back);
        Click(editor.Back);
        Drag(.8,.5,.8,.5);
        static void Toggle(CheckBox b,bool value)
        {
            b.IsChecked=value;
            b.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        Toggle(editor.Fallback,true);
        if (!editor.DeleteZone.IsEnabled) throw new Exception("Other cannot be removed");
        Click(editor.DeleteZone);
        if (editor.Board.Children.Count!=1) throw new Exception("Remove fallback failed");
        Click(editor.Back);
        Click(editor.Back);
        Click(editor.SaveButton);
        if (store.Load().Zones.Length != 2) throw new Exception("Undo edit failed");
        Console.WriteLine("模拟拖拽通过。调整分隔线、框选新建、移动、拒绝重叠、撤回编辑、删除其他区。");
        Click(editor.Four);
        if (editor.Board.Children.Count != 4) throw new Exception("Four-zone preset failed");
        editor.ZoneName.Text = "我的文档";
        editor.Suffix.Text = "foo .bar";
        Click(editor.AddExt);
        Click(editor.SaveButton);
        if (!store.Load().Suffixes(0).Contains(".foo")) throw new Exception("Saving rules failed");
        Render(editor,884,520,"small-150.png");
        editor.Close();
        var next = new SettingsWindow(engine,fake,store);
        if (next.ZoneName.Text != "我的文档" || next.Board.Children.Count != 4)
            throw new Exception("UI reload failed");
        if (!fake.frame.Icons.SequenceEqual(fake.before.Icons)) throw new Exception("Editing moved an item");
        next.Close();
        // Use only this in-memory desktop for all button tests, including Arrange.
        fake.state = new();
        fake.writes = 0;
        fake.frame = fake.before with { Icons = [fake.before.Icons[0] with { Position=new(421,102), Extension=".jpg", Name="示例.jpg" }] };
        var before = fake.frame;
        int prompts = 0;
        var choice = MessageBoxResult.Cancel;
        var main = new SettingsWindow(engine,fake,store,_ => { prompts++; return choice; });
        main.ZoneName.Text = "草稿";
        main.Close();
        if (prompts != 1) throw new Exception("Close warning missing");
        main.Suffix.Text = "jpg";
        Click(main.AddExt);
        Click(main.ArrangeButton);
        if (prompts != 2 || fake.writes != 0) throw new Exception("Draft cancellation failed");
        static void WaitForOperation(SettingsWindow window)
        {
            var timeout = DateTime.UtcNow.AddSeconds(6);
            while ((!window.Page.IsEnabled || !window.PreviewButton.IsEnabled) && DateTime.UtcNow < timeout)
            {
                window.Dispatcher.Invoke(DispatcherPriority.Background,new Action(() => {}));
                Thread.Sleep(5);
            }
            if (!window.Page.IsEnabled || !window.PreviewButton.IsEnabled) throw new Exception("UI action timeout");
        }
        choice = MessageBoxResult.No;
        Click(main.ArrangeButton);
        WaitForOperation(main);
        if (fake.writes!=0 || store.Load().Zones[0].Name!="我的文档") throw new Exception("Unsaved settings moved icons");
        choice = MessageBoxResult.Yes;
        if (!main.MoveCount.Text.Contains("图片 1 个")) throw new Exception("Count missing");
        Click(main.ArrangeButton);
        WaitForOperation(main);
        if (fake.writes!=1 || store.Load().Zones[0].Name!="草稿" || !main.UndoButton.IsEnabled ||
            !main.MoveCount.Text.Contains("0 个")) throw new Exception("Save before arrange failed");
        Click(main.UndoButton);
        WaitForOperation(main);
        if (fake.frame.Icons[0] != before.Icons[0] || main.UndoButton.IsEnabled) throw new Exception("Undo failed");
        main.Close();
        Console.WriteLine("模拟桌面通过。关闭提醒、取消整理、拒绝未保存整理、保存再整理、撤销按钮。");
        Console.WriteLine("设置窗口通过。四宫格、名称、后缀和重启检查完成，已渲染 150% 布局。");
        var oldFrame=fake.frame;
        var oldSettings=store.Load();
        var autoStore=new SettingsStore(Path.Combine(directory,"auto"));
        var automatic=OrganizerSettings.Preset(Split.Columns).Assign(0,FileCategory.Document,false);
        foreach (var category in new[]{FileCategory.Document,FileCategory.Image,FileCategory.Video,FileCategory.Audio,FileCategory.Archive})
            automatic=automatic.Assign(1,category,true);
        autoStore.Save(automatic);
        static Pixel GridPoint(int i)=>new(21+115*(i/10),2+147*(i%10));
        fake.frame=new DesktopFrame(new(new(0,0,2560,1600),new(0,0,2560,1528),default,new(115,147),144,false,true),
            [..Enumerable.Range(0,45).Select(i=>new DesktopIcon(i.ToString(),GridPoint(i>=5 ? i+1 : i),
                i<4 ? IconKind.System : i>=41 ? IconKind.Folder : IconKind.File,
                i<30 ? ".lnk" : i<33 ? ".abc" : i<39 ? ".txt" : i==39 ? ".zip" : ".jpg"))]);
        var baseline=(fake.frame,fake.writes,fake.state);
        var autoEditor=new SettingsWindow(engine,fake,autoStore);
        var dialog=new AutoPlanWindow(autoEditor,fake.frame,autoStore.Load());
        var proposal=dialog.Proposal ?? throw new Exception("Missing proposal");
        if (proposal.Loads.Length!=6 || proposal.Loads.Sum(l=>l.Count)!=12 || !dialog.Accept.IsEnabled)
            throw new Exception("Wrong initial selection");
        if (!dialog.Footer.Text.Contains("左侧补位")) throw new Exception("Packing count missing");
        Toggle(dialog.PackLeft,false);
        if (dialog.Proposal!.Settings.CompactLeft || dialog.Footer.Text.Contains("左侧补位"))
            throw new Exception("Could not opt out of left packing");
        Toggle(dialog.PackLeft,true);
        Snapshot(dialog.Surface,1008,660,"auto-150.png");
        Toggle(dialog.KeepGroups,true);
        if (dialog.Types.IsEnabled || dialog.Proposal?.Loads.Length!=2) throw new Exception("Group preservation failed");
        Toggle(dialog.KeepGroups,false);
        Toggle(dialog.All,false);
        if (dialog.Proposal!=null || dialog.Accept.IsEnabled) throw new Exception("Empty proposal accepted");
        Toggle(dialog.All,true);
        Toggle(dialog.Fill,true);
        if (dialog.Proposal?.Loads.Length!=8) throw new Exception("Select all failed");
        Snapshot(dialog.Surface,814,495,"auto-small-150.png");
        dialog.Close();
        autoEditor.ApplyProposal(proposal);
        if (autoStore.Load().Zones.Length!=2 || autoEditor.Board.Children.Count!=6) throw new Exception("Draft was saved early");
        Click(autoEditor.Back);
        if (autoEditor.Board.Children.Count!=2) throw new Exception("Undo auto planning failed");
        autoEditor.ApplyProposal(proposal);
        Click(autoEditor.SaveButton);
        autoEditor.Close();
        if (SettingsStore.Encode(autoStore.Load())!=SettingsStore.Encode(proposal.Settings) ||
            baseline!=(fake.frame,fake.writes,fake.state)) throw new Exception("Unexpected change from automatic planning");
        fake.frame=oldFrame;
        Console.WriteLine("自动规划窗口通过。检查了选择类型、保留分组、铺满、撤回、保存和重新读取，模拟桌面和备份未改变。");
        var left=OrganizerSettings.Preset(Split.Columns).Remove(1);
        store.Save(left);
        fake.frame=fake.before with { Icons=[new("a",new(21,2),IconKind.File,".lnk"){Name="桌面应用.lnk"}] };
        var rules=new SettingsWindow(engine,fake,store,_=>MessageBoxResult.No);
        if (!rules.MoveCount.Text.Contains("0 个")) throw new Exception("Unchecked link counted");
        Toggle(rules.Outsiders,true);
        if (!rules.MoveCount.Text.Contains("快捷方式 1 个") || !rules.Transfers.Text.Contains("桌面应用.lnk → 分区外空位"))
            throw new Exception("Outsider destination missing");
        rules.Close();
        fake.frame=fake.before with { Icons=[new("a",new(321,302),IconKind.File,".lnk"){Name="桌面应用.lnk"}] };
        var packing=new SettingsWindow(engine,fake,store);
        if (packing.CompactLeft.IsChecked!=true || !packing.PlanWarning.Text.Contains("1 个") ||
            !packing.MoveCount.Text.Contains("快捷方式 1 个")) throw new Exception("Left pack summary missing");
        Toggle(packing.CompactLeft,false);
        Click(packing.SaveButton);
        if (!packing.MoveCount.Text.Contains("0 个") || store.Load().CompactLeft)
            throw new Exception("Compact setting not saved");
        packing.Close();
        store.Save(oldSettings);
        fake.frame=oldFrame;
        int writes = fake.writes;
        var state = fake.state;
        var colors = new SettingsWindow(null,fake,store);
        Click(colors.ColorMode);
        WaitForOperation(colors);
        var panel=colors.ColorsPanel;
        if (panel.Items.Children.Count!=12 || panel.Map.Children.Count!=12 ||
            panel.Legend.Children.Count!=7 || colors.ArrangeButton.IsEnabled || colors.UndoButton.IsEnabled)
            throw new Exception("Preview unavailable or write actions enabled: "+panel.Notice.Text);
        if (!colors.SystemCount.Text.Contains("1 个") || !(colors.SystemCount.ToolTip as string)!.Contains("回收站") ||
            panel.Items.Children.Cast<Border>().Select(b=>((DockPanel)b.Child).Children.OfType<ComboBox>().Single())
                .Single(c=>(string)c.Tag=="11").IsEnabled) throw new Exception("Protected icons missing from UI");
        Render(colors,1124,750,"colors-150.png");
        Render(colors,864,520,"compact-colors-150.png");
        Click(panel.MapButton);
        Render(colors,1124,750,"map-150.png");
        Click(panel.ListButton);
        static ComboBox Correction(ColorPanel panel) => panel.Items.Children.Cast<Border>()
            .Select(b=>((DockPanel)b.Child).Children.OfType<ComboBox>().Single()).Single(c=>(string)c.Tag=="0");
        if ((string)Correction(panel).Items[1]!="蓝") throw new Exception("Blue must be first");
        Correction(panel).SelectedIndex=1;
        if (store.Choices.Load()["0"]!=IconTone.Blue) throw new Exception("Manual choice not saved");
        var docs=(CheckBox)panel.Filters.Children[0];
        docs.IsChecked=false;
        docs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (panel.All.IsChecked==true || !panel.Summary.Text.Contains("5 / 12")) throw new Exception("Filter failed");
        Click(colors.SaveButton);
        colors.Close();
        var again=new SettingsWindow(null,fake,store);
        Click(again.PreviewButton);
        WaitForOperation(again);
        if (again.ColorsPanel.Visibility!=Visibility.Visible || !again.ColorsPanel.Summary.Text.Contains("5 / 12") ||
            Correction(again.ColorsPanel).SelectedIndex!=1) throw new Exception("Color reload failed");
        Correction(again.ColorsPanel).SelectedIndex=0;
        if (store.Choices.Load().Count!=0 || fake.writes!=writes || fake.state!=state) throw new Exception("Unexpected writes");
        again.Close();
        fake.frame=fake.ReadImages().Frame;
        var original=fake.frame;
        fake.useImageFrame=true;
        fake.state=new();
        var apply=new SettingsWindow(engine,fake,store);
        apply.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        WaitForOperation(apply);
        if (!apply.ArrangeButton.IsEnabled || !apply.MoveCount.Text.Contains("快捷方式") ||
            apply.MoveCount.Text.Contains("文档")) throw new Exception("Incorrect color move summary");
        var beforeAnimation=fake.writes;
        Click(apply.PlayButton);
        if (apply.Motion.Visibility!=Visibility.Visible) throw new Exception("Animation not started");
        var sampleAt=DateTime.UtcNow.AddMilliseconds(530);
        while (DateTime.UtcNow<sampleAt)
        {
            apply.Dispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));
            Thread.Sleep(5);
        }
        if (apply.FindName("Motion")!=null || apply.Motion.Board.Children.Count==0)
            throw new Exception("Motion must be separate from the software window");
        var panelSize=new Size(1280,1040/1.5);
        apply.Motion.Measure(panelSize);
        apply.Motion.Arrange(new Rect(panelSize));
        apply.Motion.UpdateLayout();
        var layer=new RenderTargetBitmap(1920,1040,144,144,PixelFormats.Pbgra32);
        layer.Render(apply.Motion);
        byte[] rgba=new byte[1920*1040*4];
        layer.CopyPixels(rgba,1920*4,0);
        int pixels=0;
        for(int i=3;i<rgba.Length;i+=4) if(rgba[i]!=0) pixels++;
        if (pixels<100 || pixels>1920*1040/3) throw new Exception("Expected only flying icons on transparent layer");
        Console.WriteLine($"桌面动画离屏渲染通过，模拟图标覆盖 {pixels} 像素，其余透明。");
        WaitForOperation(apply);
        if (fake.writes!=beforeAnimation || fake.state.Restorable!=null || apply.Motion.Visibility!=Visibility.Collapsed)
            throw new Exception("Animation modified desktop or backup");
        Click(apply.ArrangeButton);
        WaitForOperation(apply);
        if (fake.frame==original || !apply.UndoButton.IsEnabled || !apply.MoveCount.Text.Contains("0 个") ||
            original.Icons.Any(i=> (i.Extension==".txt" || i.Kind==IconKind.System) && !fake.frame.Icons.Contains(i)))
            throw new Exception("Color arrangement ignored filter");
        Click(apply.UndoButton);
        WaitForOperation(apply);
        if (!fake.frame.Icons.SequenceEqual(original.Icons)) throw new Exception("Color undo failed");
        apply.Close();
        Console.WriteLine("模拟颜色整理通过。只排勾选类型、保留文档和系统项，第二次零移动，撤销后逐项一致。");
        Console.WriteLine("颜色预演通过。缩略图、排列图、手动改色、恢复自动、类型筛选和重启，未写入位置或布局备份。");
    }
}
