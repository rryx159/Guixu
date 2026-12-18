using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

// The menu entry takes a fresh snapshot and has no dependency on an open editor.
internal sealed record QuickPlan(OrganizerSettings Settings, DesktopFrame Frame, LayoutPlan Layout,
    IconScene? Scene, Dictionary<string,IconTone>? Choices)
{
    internal static QuickPlan Read(SettingsStore store,IDesktopReader desktop,bool animate)
    {
        var settings=store.LoadSaved() ?? throw new InvalidOperationException("请先在归序中保存设置。");
        bool color=settings.Mode==SortMode.ByColor;
        var scene=color || animate && settings.AnimateMoves ? ((IIconReader)desktop).ReadImages() : null;
        var frame=scene?.Frame ?? desktop.Read();
        if (frame.Geometry.AutoArrange)
            throw new InvalidOperationException("请先在桌面右键的“查看”中关闭“自动排列图标”。");
        var choices=color ? store.Choices.Load() : null;
        var plan=color
            ? ColorPlanner.Plan(frame,settings,scene!.Pictures.ToDictionary(p=>p.Key,p=>p.Value.Detected),choices!)
            : settings.Planner().Plan(frame);
        return new(settings,frame,plan,scene,choices);
    }

    internal string Apply(SettingsStore store,LayoutEngine engine,Action<PlanRow[]>? animate)
    {
        if (store.LoadSaved() is not { } current || SettingsStore.Encode(current)!=SettingsStore.Encode(Settings) ||
            Choices!=null && !Choices.OrderBy(p=>p.Key).SequenceEqual(store.Choices.Load().OrderBy(p=>p.Key)))
            throw new InvalidOperationException("整理规则已变化，请重新点击“整理”。");
        var mode=Settings.Mode==SortMode.ByColor ? "按颜色" : "按类型";
        var targets=Layout.Targets;
        var warnings=string.Join(" ",Layout.Warnings);
        if (targets.Count==0)
        {
            if (engine.Status().Interrupted) throw new InvalidOperationException("请先打开归序恢复上次未完成的布局。");
            return $"{mode}整理 · 无需移动。"+warnings;
        }
        var result=engine.Arrange(Frame,targets,Settings.AnimateMoves ? animate : null);
        var summary=$"{mode}整理 · 已移动 {result.Changed} 个图标。";
        if (result.Blocked!=0) summary+=$"{result.Blocked} 个位置有变化，已跳过。";
        var review=result.Review;
        if (review.Missing.Length+review.Added.Length+review.Unreadable>0) summary+=review.Summary;
        return summary+warnings;
    }
}

internal static class QuickArrange
{
    internal static int Run()
    {
        var desktop=new ShellDesktop();
        var store=new SettingsStore(Program.StoragePath);
        var engine=new LayoutEngine(desktop,new LayoutStore(Program.StoragePath),ordered:true);
        return Run(desktop,store,engine,Notice);
    }

    internal static int Run(IDesktopReader desktop,SettingsStore store,LayoutEngine engine,Func<string,bool,Task> notify)
    {
        using var gate=new Mutex(false,@"Local\DesktopOrganizer.QuickArrange");
        try { if (!gate.WaitOne(0)) return 0; }
        catch (AbandonedMutexException) { }
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_)=>{
            string message;
            bool failed=false;
            try { message=await Execute(desktop,store,engine); }
            catch (Exception ex)
            {
                failed=true;
                message=ex switch {
                    InvalidOperationException e when e.Source is "归序" or "DesktopOrganizer.Core" => e.Message,
                    InvalidDataException or System.Text.Json.JsonException => "设置或备份无法读取，请打开归序检查。",
                    IOException or UnauthorizedAccessException => "无法读取设置或保存备份，请检查后重试。",
                    _ => "整理未完成，请打开归序检查桌面和备份。"
                };
            }
            finally { gate.ReleaseMutex(); }
            try { await notify(message,failed); }
            catch { failed=true; }
            finally { app.Shutdown(failed ? 1 : 0); }
        };
        return app.Run();
    }

    private static async Task<string> Execute(IDesktopReader desktop,SettingsStore store,LayoutEngine engine)
    {
        bool animate=SystemParameters.ClientAreaAnimation;
        var plan=await SettingsWindow.Sta(()=>QuickPlan.Read(store,desktop,animate));
        DesktopOverlay? overlay=null;
        MotionPanel? panel=null;
        try
        {
            if (animate && plan.Settings.AnimateMoves && plan.Scene is { } scene && plan.Layout.Moves.Any())
            {
                try
                {
                    panel=new MotionPanel();
                    panel.Begin(scene);
                    overlay=new DesktopOverlay(panel,plan.Frame.Geometry);
                    overlay.Open(scene);
                }
                catch { panel=null; } // Optional visual layer; backups and positioning are independent.
            }
            void Fly(PlanRow[] batch)
            {
                panel!.Dispatcher.Invoke(()=>panel.Fly(batch,false));
                Thread.Sleep(MotionPanel.LandingDelay);
            }
            var result=await SettingsWindow.Sta(()=>plan.Apply(store,engine,panel!=null ? Fly : null));
            if (panel!=null) await Task.Delay(95);
            return result;
        }
        finally { overlay?.Dismiss(); }
    }

    // A short, non-activating notification. No settings window, tray icon or persistent process.
    private static async Task Notice(string message,bool failed)
    {
        var area=SystemParameters.WorkArea;
        var notice=new Window {
            WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,Topmost=true,
            Focusable=false,IsHitTestVisible=false,SizeToContent=SizeToContent.WidthAndHeight,
            WindowStartupLocation=WindowStartupLocation.Manual,
            Content=new Border { Background=new SolidColorBrush(failed ? Color.FromRgb(128,57,29) : Color.FromRgb(28,51,88)),
                Padding=new Thickness(18,12,18,12),CornerRadius=new CornerRadius(10),
                Child=new TextBlock { Text=message,TextWrapping=TextWrapping.Wrap,MaxWidth=Math.Min(380,area.Width-80),
                    FontSize=14,FontFamily=new FontFamily("Microsoft YaHei UI"),Foreground=Brushes.White } }
        };
        notice.SourceInitialized+=(_,_)=>{
            var handle=new System.Windows.Interop.WindowInteropHelper(notice).Handle;
            DesktopOverlay.MakePassive(handle);
        };
        notice.Loaded+=(_,_)=>{
            notice.Left=area.Right-notice.ActualWidth-20;
            notice.Top=area.Bottom-notice.ActualHeight-20;
        };
        notice.Show();
        await Task.Delay(failed || message.Length>26 ? 3800 : 1600);
        notice.Close();
    }
}
