using System.Windows;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class UndoWindow : Window
{
    private readonly LayoutEngine engine;
    private readonly IDesktopReader desktop;
    private DateTimeOffset? displayed;

    internal UndoWindow(LayoutEngine engine, IDesktopReader desktop)
    {
        InitializeComponent();
        this.engine = engine;
        this.desktop = desktop;
        Update();
    }

    private void Refresh(object sender, RoutedEventArgs e) => Update();
    private void ShowPreview(object sender, RoutedEventArgs e) =>
        new PreviewWindow(desktop) { Owner = this }.ShowDialog();

    private void Update(string message = "")
    {
        Action.IsEnabled = false;
        Action.Content = "撤销上次整理";
        Heading.Text = "暂无可撤销的布局";
        Details.Text = "成功整理后，可在这里恢复整理前的图标位置。";
        Notice.Text = message;
        try
        {
            var state = engine.Status();
            displayed = state.Restorable?.Created;
            if (state.Restorable is not { } saved) return;
            if (state.Interrupted) Action.Content = "恢复原布局";
            Heading.Text = state.Interrupted ? "上次操作未完成" : "上次整理前的布局";
            Details.Text = $"{saved.Created.LocalDateTime:yyyy 年 M 月 d 日 HH:mm:ss} · 涉及 {saved.Targets.Count} 个图标\n" +
                "仅恢复图标位置。新增图标保留原位，已消失的图标会跳过。";
            var warning = LayoutEngine.Warning(saved.Before.Geometry, desktop.Read().Geometry);
            if (warning != null) Notice.Text = warning;
            Action.IsEnabled = warning == null;
        }
        catch (Exception e)
        {
            Heading.Text = "无法检查备份或桌面";
            Details.Text = "没有调整图标。请检查后重试。";
            Notice.Text = e.Message;
        }
        finally { Notice.Visibility = Notice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible; }
    }

    private void Undo(object sender, RoutedEventArgs e)
    {
        Action.IsEnabled = false;
        try
        {
            var result = engine.Undo(displayed);
            Update(result.Summary);
        }
        catch (Exception ex) { Update(ex.Message); }
    }
}
