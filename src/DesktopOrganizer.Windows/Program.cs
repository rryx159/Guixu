using System.Text;
using System.IO;
using System.Windows;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--arrange"]) return QuickArrange.Run();
        if (args is ["--install-menu"] or ["--remove-menu"])
        {
            try { DesktopMenu.Set(args[0]=="--install-menu"); return 0; }
            catch { return 1; }
        }
        if (args.Length != 0) Console.OutputEncoding = Encoding.UTF8;
        if (args.Length != 0 && args is not (["--inspect"] or ["--preview"] or ["--preview-window"]))
        {
            Console.Error.WriteLine("无法识别命令。");
            return 2;
        }

        try
        {
            var desktop = new ShellDesktop();
            var settings = new SettingsStore(StoragePath);
            if (args is ["--preview"])
            {
                var active = settings.Load();
                Console.WriteLine(PreviewReport.Read(desktop,active,
                    active.Mode == SortMode.ByColor ? settings.Choices.Load() : null).Markdown());
                return 0;
            }
            if (args is ["--preview-window"] && settings.Load().Mode == SortMode.ByType)
            {
                new Application().Run(new PreviewWindow(desktop,settings.Load()));
                return 0;
            }
            if (args.Length == 0 || args is ["--preview-window"])
            {
                var engine = new LayoutEngine(desktop,new LayoutStore(StoragePath),ordered:true);
                new Application().Run(new SettingsWindow(engine,desktop,settings));
                return 0;
            }
            var frame = desktop.Read();
            var g = frame.Geometry;
            Console.WriteLine("归序 · 只读检查");
            Console.WriteLine($"主屏 {Size(g.Primary)}，工作区 {Size(g.WorkArea)}，缩放 {g.Dpi * 100 / 96}%（{g.Dpi} DPI）");
            Console.WriteLine($"桌面原点 ({g.ViewOrigin.X}, {g.ViewOrigin.Y})，网格间距 {g.Spacing.X} × {g.Spacing.Y} 像素");
            Console.WriteLine($"自动排列 {State(g.AutoArrange)}，对齐到网格 {State(g.AlignToGrid)}");
            Console.WriteLine($"全部 {frame.Icons.Length}，主屏 {frame.PrimaryIcons.Count()}，" +
                $"主屏可识别文件和文件夹 {frame.PrimaryIcons.Count(i => i.IsMovable(g))}，" +
                $"身份待确认 {frame.Icons.Count(i => i.Kind == IconKind.Unverified)}，读取跳过 {frame.SkippedDuringRead}");
            Console.WriteLine($"可供验证的普通文件 {frame.PrimaryIcons.Count(i => i.IsRegularFile)} 个。");
            foreach (var icon in frame.PrimaryIcons.OrderBy(i => i.Position.X).ThenBy(i => i.Position.Y).Take(5))
                Console.WriteLine($"  {icon.Id[..Math.Min(icon.Id.Length, 8)]}  ({icon.Position.X}, {icon.Position.Y})");
            var tracking = new IconTracking(frame);
            Thread.Sleep(400);
            var current = desktop.Read();
            var check = tracking.Review(current);
            int unchanged = frame.Icons.Intersect(current.Icons).Count();
            Console.WriteLine($"再次读取 {current.Icons.Length} 个，身份、类型及位置一致 {unchanged} 个。{check.Summary}");
            if (check.BlockReason != null) Console.WriteLine(check.BlockReason);
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length == 0) MessageBox.Show("窗口未能打开。请检查桌面是否可用后重试。","归序");
            else Console.Error.WriteLine($"操作停止（0x{ex.HResult:X8}）{ex.Message}");
            return 1;
        }
    }

    internal static string StoragePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopOrganizer");
    private static string State(bool enabled) => enabled ? "已开启" : "已关闭";
    private static string Size(Bounds b) => $"{b.Right-b.Left} × {b.Bottom-b.Top}";
}
