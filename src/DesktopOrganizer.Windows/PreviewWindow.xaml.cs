using System.Windows;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class PreviewWindow : Window
{
    private readonly IDesktopReader reader;
    private readonly OrganizerSettings? settings;
    internal PreviewWindow(IDesktopReader reader, OrganizerSettings? settings = null, bool dirty = false)
    {
        InitializeComponent();
        this.reader = reader;
        this.settings = settings;
        SettingsWindow.FitWindow(this);
        Heading.Text = dirty ? "仅预演 · 未保存的修改" : "仅预演 · 当前设置";
        ReadPreview();
    }
    private void Refresh(object sender, RoutedEventArgs e) => ReadPreview();

    private void ReadPreview()
    {
        try
        {
            var preview = PreviewReport.Read(reader,settings);
            Counts.Text = preview.Counts;
            Note.Text = "同一分区按名称从上往下排。右侧分区从最右列向左排，左侧分区从最左列向右排。";
            Warnings.Text = string.Join(" ", preview.Warnings);
            Rows.ItemsSource = preview.Lines;
        }
        catch (Exception)
        {
            Rows.ItemsSource = null;
            Counts.Text = "无法生成预演";
            Note.Text = "";
            Warnings.Text = "请检查桌面图标是否可见，再重新预演。";
        }
        Warnings.Visibility = Warnings.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
