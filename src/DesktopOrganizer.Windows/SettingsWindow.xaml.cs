using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class SettingsWindow : Window
{
    private readonly LayoutEngine? engine;
    private readonly IDesktopReader desktop;
    private readonly SettingsStore store;
    private readonly Stack<(OrganizerSettings Value,int Index)> history = new();
    private OrganizerSettings draft;
    private string saved;
    private int selected;
    private bool syncing, busy, invalidFile;
    private DateTimeOffset? undoStamp;
    private readonly CheckBox[] boxes = new CheckBox[8];
    private static readonly string[] Labels = [..Enum.GetValues<FileCategory>().Select(AutoPartitioner.Label)];
    private Zone Current => draft.Zones[selected];
    private bool Dirty => SettingsStore.Encode(draft) != saved || !string.IsNullOrWhiteSpace(Suffix.Text);
    private const string Resting = "只调整主屏图标位置，不改动文件。";
    private static SolidColorBrush Ink(string color) =>
        new((Color)ColorConverter.ConvertFromString(color));

    private readonly Func<bool,MessageBoxResult>? confirm;

    internal SettingsWindow(LayoutEngine? engine, IDesktopReader desktop, SettingsStore store,
        Func<bool,MessageBoxResult>? confirm = null)
    {
        this.engine = engine;
        this.desktop = desktop;
        this.store = store;
        this.confirm = confirm;
        try { draft = store.Load(); }
        catch { invalidFile = true; draft = OrganizerSettings.Preset(Split.Columns); }
        saved = SettingsStore.Encode(draft);
        InitializeComponent();
        FitWindow(this);
        AnimationEnabled.IsChecked=draft.AnimateMoves;
        var work = SystemParameters.WorkArea;
        if (work.Height > 0) aspect = work.Width/work.Height;
        foreach (var type in Enum.GetValues<FileCategory>())
        {
            var box = new CheckBox { Content = Labels[(int)type], Tag = type };
            box.Click += SetType;
            boxes[(int)type] = box;
            Types.Children.Add(box);
        }
        ShowZone();
        ColorsPanel.TypesChanged = types => { draft = draft with { ColorTypes=types }; Mark(); };
        ColorsPanel.PlanChanged = (frame,plan) => {
            if (draft.Mode == SortMode.ByColor) ShowPlan(frame,plan);
        };
        DisplayMode();
        if (draft.Mode==SortMode.ByType) RefreshPlan();
        else Loaded += (_,_) => { if (draft.Mode==SortMode.ByColor) RefreshPlan(); };
        UpdateUndo();
        Activated += (_,_) => { if (!busy) { UpdateUndo(); if (draft.Mode==SortMode.ByType) RefreshPlan(); } };
    }

    private void PlanAutomatically(object sender, RoutedEventArgs e)
    {
        if (busy || !ValidateDraft()) return;
        CancelDrag();
        RefreshPlan();
        if (currentFrame==null) return;
        var window=new AutoPlanWindow(this,currentFrame,draft);
        if (window.ShowDialog()==true && window.Proposal is { } proposal)
            ApplyProposal(proposal);
    }

    internal void ApplyProposal(PartitionProposal proposal)
    {
        Change(proposal.Settings,0);
        Notify("已采用规划草稿。可拖动调整或撤回编辑，保存后再整理。");
    }

    internal static void FitWindow(Window w)
    {
        var screen = SystemParameters.WorkArea;
        if (screen.Width < 1 || screen.Height < 1) return;
        w.MinWidth = Math.Min(w.MinWidth, screen.Width);
        w.MinHeight = Math.Min(w.MinHeight, screen.Height);
        w.Width = Math.Min(screen.Width - 12,w.Width);
        w.Height = Math.Min(screen.Height - 12,w.Height);
    }

    private void Notify(string text = Resting, bool warning = false)
    {
        Message.Text = text;
        Message.Foreground = Ink(warning ? "#A84A18" : "#475F80");
    }

    private void UpdateUndo()
    {
        PlayButton.IsEnabled=PreviewButton.IsEnabled && activePlan!=null;
        UndoButton.IsEnabled = false;
        if (engine == null)
        {
            ArrangeButton.IsEnabled = false;
            if (string.IsNullOrEmpty(Message.Text) || Message.Text == Resting)
                Notify("当前版本仅供预演，不会移动图标或改写布局备份。");
            return;
        }
        ArrangeButton.IsEnabled = !invalidFile && activePlan!=null && PreviewButton.IsEnabled && currentFrame?.Geometry.AutoArrange==false;
        try
        {
            var state = engine.Status();
            undoStamp = state.Restorable?.Created;
            UndoLabel.Text = state.Interrupted ? "恢复原布局" : state.UndoCount>1 ? $"撤销上一步 · {state.UndoCount}" : "撤销上次整理";
            if (state.Interrupted) ArrangeButton.IsEnabled = false;
            string? issue = null;
            if (state.Restorable is { } item)
            {
                var geometry = currentFrame?.Geometry ?? desktop.Read().Geometry;
                issue = LayoutEngine.Warning(item.Before.Geometry,geometry);
                UndoButton.IsEnabled = issue == null;
            }
            UndoButton.ToolTip = issue == null ? (state.Restorable == null ? "还没有可撤销的整理" :
                state.Interrupted ? "恢复未完成的操作" : $"还可撤销 {state.UndoCount} 次，最多保留 5 次。") : "改回原来的屏幕和图标排列设置后再撤销。";
            if (issue != null) Notify(issue.Contains("自动排列")
                ? "请先关闭桌面的“自动排列图标”，然后点击“重新检查”。"
                : "显示或排列设置已变化。备份已保留，改回后点击“重新检查”。",true);
            else if (state.Interrupted) Notify("上次操作没有完成。若原位被占用，请先移开占位图标或取消固定，再恢复布局。", true);
            else if (invalidFile) Notify("未能读取设置。请检查当前分区并重新保存，再整理。",true);
            else if (string.IsNullOrEmpty(Message.Text) || Message.Text.Contains("重新检查") ||
                Message.Text.Contains("上次操作没有完成")) Notify();
        }
        catch
        {
            ArrangeButton.IsEnabled = false;
            Notify("无法检查桌面或备份。请稍后点击“重新检查”。",true);
        }
    }

    private void CheckAgain(object sender, RoutedEventArgs e) { RefreshPlan(); UpdateUndo(); }

    private void Mark()
    {
        SaveState.Text = Dirty ? "有未保存的修改" : invalidFile ? "请重新保存" : "设置已就绪";
        StatusDot.Fill = Ink(Dirty || invalidFile ? "#E0902D" : "#249979");
        Back.IsEnabled = history.Count > 0;
        if (draft.Mode==SortMode.ByType && currentFrame!=null) Recalculate();
    }

    private void ShowZone()
    {
        syncing = true;
        ZoneName.Text = Current.Name;
        Fallback.IsChecked = Current.IsFallback;
        Outsiders.IsChecked = draft.MoveOutsiders;
        CompactLeft.IsChecked = draft.CompactLeft;
        var other = draft.Zones.FirstOrDefault(z => z.IsFallback);
        CompactLeft.IsEnabled = other==null;
        FallbackHint.Text = other==null ?
            (draft.CompactLeft ? "未启用“其他”区。左半屏未分配的图标按原顺序补齐空位，系统图标不动。" :
            "未启用“其他”区。未分配的类型默认留在原位。") :
            $"已启用“{other.Name}”，收纳所有未分配类型和其他区放不下的图标。";
        OutsiderHint.Text = draft.MoveOutsiders
            ? "已分配的去对应分区。未分配的优先去“其他”区，否则移到分区外空位。放不下就不动。"
            : "默认关闭。只按已选规则整理，不额外清空分区。";
        ColorMark.Fill = Ink(Palette(selected).Line);
        DeleteZone.IsEnabled = draft.Zones.Length>1;
        foreach (var box in boxes)
        {
            var category = (FileCategory)box.Tag;
            box.IsChecked = Current.Categories.Contains(category);
            var owner = draft.Zones.FirstOrDefault(z => z.Categories.Contains(category));
            box.ToolTip = category == FileCategory.Other ? "仅指内置分类未识别的后缀及无后缀文件" :
                owner != null && owner != Current ? $"勾选后从“{owner.Name}”转到这里" : null;
        }
        TypeHint.Text = "勾选已分配的类型会把它转到这里。“其他后缀”仅指未识别的文件类型。";
        foreach (var b in new[] { Columns, Rows, Four })
        {
            var preset = OrganizerSettings.Preset(Enum.Parse<Split>((string)b.Tag));
            bool on = preset.Zones.Select(z => z.Area).SequenceEqual(draft.Zones.Select(z => z.Area));
            b.Background = Ink(on ? "#EDF3FF" : "#FFFFFF");
            b.BorderBrush = Ink(on ? "#84A6FC" : "#D7DFEC");
            b.Foreground = Ink(on ? "#1F54CF" : "#31445E");
        }
        syncing = false;
        DrawBoard(draft,selected);
        ShowSuffixes();
        GuideText();
        Mark();
    }

    private void ShowSuffixes()
    {
        SuffixList.Children.Clear();
        foreach (string ext in draft.Suffixes(selected))
        {
            var chip = new Button { Content = ext + "  ×", ToolTip = "移除 " + ext, Height = 28,
                FontSize = 13, Padding = new Thickness(8,0,8,0), Margin = new Thickness(0,2,5,4),
                Background = Ink("#F3F6FC"), BorderBrush = Ink("#E2E9F5") };
            chip.Click += (_,_) =>
            {
                Change(draft.Suffix(selected,ext,false),selected);
                Notify($"已移除 {ext}，保存后生效。");
            };
            SuffixList.Children.Add(chip);
        }
    }

    private void Change(OrganizerSettings next, int i)
    {
        next = next with { Mode = draft.Mode, ColorTypes = draft.ColorTypes, AnimateMoves=draft.AnimateMoves };
        if (SettingsStore.Encode(next) != SettingsStore.Encode(draft)) history.Push((draft,selected));
        draft = next;
        selected = i;
        drawing = false;
        ShowZone();
        Notify();
    }

    private void Rename(object sender, TextChangedEventArgs e)
    {
        if (syncing) return;
        if (history.Count == 0 || history.Peek().Index != selected ||
            history.Peek().Value.Zones.Length != draft.Zones.Length ||
            history.Peek().Value.Zones[selected].Area != Current.Area ||
            history.Peek().Value.Zones[selected].Name == Current.Name)
            history.Push((draft,selected));
        draft = draft with { Zones = draft.Zones.SetItem(selected, Current with { Name = ZoneName.Text.Trim() }) };
        if (Current.IsFallback) FallbackHint.Text=$"已启用“{Current.Name}”，收纳所有未分配类型和其他区放不下的图标。";
        DrawBoard(draft,selected);
        Mark();
    }

    private void FallbackClick(object sender,RoutedEventArgs e) =>
        Change(draft.SetFallback(selected,Fallback.IsChecked==true),selected);

    private void CompactClick(object sender,RoutedEventArgs e) =>
        Change(draft with { CompactLeft=CompactLeft.IsChecked==true },selected);

    private void OutsidersClick(object sender,RoutedEventArgs e) =>
        Change(draft with { MoveOutsiders=Outsiders.IsChecked==true },selected);

    private void SetType(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var type = (FileCategory)box.Tag;
        var previous = draft.Zones.FirstOrDefault(z => z.Categories.Contains(type));
        Change(draft.Assign(selected,type,box.IsChecked == true), selected);
        if (previous != null && box.IsChecked == true)
            Notify($"“{Labels[(int)type]}”已从“{previous.Name}”转入“{Current.Name}”。");
    }

    private void SuffixTyping(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Placeholder.Visibility = string.IsNullOrEmpty(Suffix.Text) ? Visibility.Visible : Visibility.Collapsed;
        Mark();
    }

    private void SuffixKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; AddSuffix(sender,e); }
    }

    private void AddSuffix(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Suffix.Text)) { Notify("请输入要添加的文件后缀。",true); return; }
        FinishSuffix();
    }

    private bool FinishSuffix()
    {
        if (string.IsNullOrWhiteSpace(Suffix.Text)) return true;
        try
        {
            var changed = draft;
            var values = Suffix.Text.Split([' ', ',', '，', ';', '；', '、'],StringSplitOptions.RemoveEmptyEntries);
            if (values.Length == 0) throw new ArgumentException("请输入有效后缀。");
            foreach (var value in values) changed = changed.Suffix(selected,value,true);
            Suffix.Clear();
            Change(changed,selected);
            Notify("后缀已分配到当前分区，保存后生效。");
            return true;
        }
        catch (ArgumentException) { Notify("后缀格式不正确，请输入 txt 或 .pdf 这样的后缀。",true); return false; }
    }

    private void RevertEdit(object sender, RoutedEventArgs e)
    {
        if (!history.TryPop(out var previous)) return;
        draft = previous.Value with { Mode=draft.Mode, ColorTypes=draft.ColorTypes, AnimateMoves=draft.AnimateMoves };
        selected = previous.Index;
        Suffix.Clear();
        drawing = false;
        ShowZone();
        Notify("已撤回上一次编辑。");
    }

    private void UsePreset(object sender, RoutedEventArgs e)
    {
        var preset = OrganizerSettings.Preset(Enum.Parse<Split>((string)((Button)sender).Tag));
        if (draft.Zones.Length == preset.Zones.Length)
        {
            var zones = draft.Zones.Select((z,i) => z with { Area = preset.Zones[i].Area });
            preset = draft with { Zones = [.. zones] };
        }
        else if (SettingsStore.Encode(draft) != SettingsStore.Encode(OrganizerSettings.Preset(Split.Columns)) &&
            MessageBox.Show(this,"切换分区数量会使用预设的文件类型和后缀。可以用“撤回编辑”还原。要切换吗？",
                "切换预设",MessageBoxButton.OKCancel,MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Change(preset with { CompactLeft=draft.CompactLeft },0);
        Suffix.Clear();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (draft.Zones.Length==1) return;
        Suffix.Clear();
        Change(draft.Remove(selected),0);
        Notify("已移除分区。请检查下方预计移动数量。");
    }

    private bool ValidateDraft()
    {
        if (!FinishSuffix()) return false;
        if (draft.Zones.Any(z => string.IsNullOrWhiteSpace(z.Name)) ||
            draft.Zones.Select(z => z.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != draft.Zones.Length)
        { Notify("分区名称不能为空，也不能重名。",true); return false; }
        try { draft.Planner(); return true; }
        catch (ArgumentException e) { Notify(e.Message,true); return false; }
    }

    private bool SaveSettings()
    {
        if (!ValidateDraft()) return false;
        try
        {
            store.Save(draft);
            saved = SettingsStore.Encode(draft);
            invalidFile = false;
            Mark();
            SaveState.Text = "已保存";
            Notify("设置已保存，下次打开时仍会使用。");
            UpdateUndo();
            return true;
        }
        catch { Notify("未能保存设置。请检查磁盘空间或写入权限后重试。",true); return false; }
    }

    private void SaveClick(object sender, RoutedEventArgs e) => SaveSettings();

    private bool ConfirmDraft(bool closing)
    {
        if (!Dirty) return true;
        var choice = confirm?.Invoke(closing) ?? MessageBox.Show(this, closing
            ? "设置有未保存的修改。是否先保存再关闭？\n选择“否”将放弃这些修改。"
            : "设置有未保存的修改。是否保存当前设置并整理？\n选择“否”或“取消”将停止整理，保留当前草稿。",
            "保存修改",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
        return (closing && choice == MessageBoxResult.No) || (choice == MessageBoxResult.Yes && SaveSettings());
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (busy) { Notify("操作进行中，请等完成后再关闭。",true); e.Cancel = true; }
        else e.Cancel = !ConfirmDraft(true);
    }

    private void KeysPressed(object sender, KeyEventArgs e)
    {
        if (busy) return;
        if (e.Key == Key.Escape) { CancelDrag(); e.Handled = true; }
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        { e.Handled = true; SaveSettings(); }
    }

    private void ModeClick(object sender, RoutedEventArgs e)
    {
        var mode = sender == ColorMode ? SortMode.ByColor : SortMode.ByType;
        if (mode == draft.Mode || !ValidateDraft()) return;
        CancelDrag();
        draft = draft with { Mode=mode };
        DisplayMode();
        Mark();
        Notify();
        RefreshPlan();
        UpdateUndo();
    }

    private void DisplayMode()
    {
        bool color = draft.Mode == SortMode.ByColor;
        ZonesPanel.Visibility = color ? Visibility.Collapsed : Visibility.Visible;
        ColorsPanel.Visibility = color ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { TypeMode,ColorMode })
        {
            bool on = (button == ColorMode) == color;
            button.Background = Ink(on ? "#E8F0FF" : "#FFFFFF");
            button.BorderBrush = Ink(on ? "#7799EF" : "#DBE3EF");
            button.Foreground = Ink(on ? "#1D51D0" : "#43546E");
        }
    }

    private async void RefreshColors()
    {
        if (desktop is not IIconReader reader) return;
        PreviewButton.IsEnabled=false;
        ArrangeButton.IsEnabled=false;
        try { await ColorsPanel.Reload(reader,store.Choices,draft); }
        finally
        {
            if (!ColorsPanel.Loading)
            {
                PreviewButton.IsEnabled=true;
                if (draft.Mode==SortMode.ByColor && activePlan==null) ResetCount("预演未完成，请重试。");
                UpdateUndo();
            }
        }
    }

    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (draft.Mode == SortMode.ByColor) { RefreshPlan(); return; }
        if (ValidateDraft()) { new PreviewWindow(desktop,draft,Dirty) { Owner = this }.ShowDialog(); RefreshPlan(); }
    }

    private async void OpenLibrary(object sender,RoutedEventArgs e)
    {
        if (busy) return;
        bool pins=sender==PinsButton;
        if (!pins && (engine==null || invalidFile)) { Notify("请先检查并保存设置。",true); return; }
        busy=true;
        Page.IsEnabled=false;
        RestorePlan? restore=null;
        try
        {
            var snapshot=await Sta(()=>{
                var images=pins && desktop is IIconReader reader ? reader.ReadImages() : null;
                return (Frame:images?.Frame ?? desktop.Read(),Images:images);
            });
            var dialog=new LibraryWindow(this,store.Library,desktop,snapshot.Frame,snapshot.Images,pins);
            if (dialog.ShowDialog()==true)
            {
                restore=dialog.Requested;
                if (pins) Notify("固定名单已保存，右键整理也会使用。");
            }
        }
        catch { Notify("无法读取桌面或存档，请检查后重试。",true); }
        finally
        {
            busy=false;
            Page.IsEnabled=true;
            if (restore==null) { RefreshPlan(); UpdateUndo(); }
        }
        if (restore!=null) Run(false,restore);
    }

    private void OpenMenu(object sender,RoutedEventArgs e)
    {
        try
        {
            var menu=new ContextMenu { PlacementTarget=MenuButton,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void ActionItem(string label,bool install)
            {
                var item=new MenuItem { Header=label };
                item.Click+=(_,_)=>{
                    try
                    {
                        DesktopMenu.Set(install);
                        Notify(install ? "已添加“整理”，在桌面右键的“显示更多选项”中使用。" : "已从桌面右键菜单移除“整理”。");
                    }
                    catch { Notify("无法更改当前用户的桌面菜单，请检查权限或同名菜单。",true); }
                };
                menu.Items.Add(item);
            }
            bool installed=DesktopMenu.IsInstalled();
            ActionItem(installed ? "将桌面“整理”更新到此版本" : "添加桌面右键菜单“整理”",true);
            if (installed) ActionItem("移除桌面右键菜单“整理”",false);
            menu.IsOpen=true;
        }
        catch { Notify("无法读取当前用户的桌面菜单，请检查权限或同名菜单。",true); }
    }

    private void ToggleAnimation(object sender,RoutedEventArgs e)
    {
        draft=draft with { AnimateMoves=AnimationEnabled.IsChecked==true };
        Mark();
    }

    internal MotionPanel Motion { get; } = new();
    private DesktopOverlay? overlay;
    private bool hiddenForMotion;
    private bool animationUnavailable;

    private async Task<bool> BeginMotion(DesktopFrame frame,bool preview)
    {
        animationUnavailable=false;
        if (!preview && (!draft.AnimateMoves || !SystemParameters.ClientAreaAnimation)) return false;
        try
        {
            var scene=draft.Mode==SortMode.ByColor ? ColorsPanel.Scene : null;
            if (scene==null && desktop is IIconReader reader)
                scene=await Sta(reader.ReadImages);
            if (scene==null || scene.Frame.Geometry!=frame.Geometry)
                throw new InvalidOperationException("请先刷新桌面。");
            Motion.Begin(scene);
            // Off-screen tests exercise the same renderer without opening a native window.
            if (IsVisible)
            {
                overlay=new DesktopOverlay(Motion,frame.Geometry);
                overlay.Open(scene);
                hiddenForMotion=true;
                Hide();
                await Task.Delay(45);
            }
            return true;
        }
        catch { animationUnavailable=true; EndMotion(); return false; }
    }

    private void EndMotion()
    {
        Motion.Reset();
        try { overlay?.Dismiss(); }
        catch (InvalidOperationException) { animationUnavailable=true; }
        finally
        {
            overlay=null;
            if (hiddenForMotion)
            {
                hiddenForMotion=false;
                Show();
            }
        }
    }

    // Runs on the layout worker, never sleep on the UI thread. The overlay finishes
    // its landing fade during Explorer's existing position verification interval.
    private void AnimateBatch(PlanRow[] batch)
    {
        if (animationUnavailable) return;
        try
        {
            var operation=Dispatcher.InvokeAsync(()=>Motion.Fly(batch,false));
            if (!operation.Task.Wait(TimeSpan.FromSeconds(1)))
            {
                operation.Abort();
                animationUnavailable=true;
                return;
            }
            Thread.Sleep(MotionPanel.LandingDelay);
        }
        catch (Exception) { animationUnavailable=true; }
    }

    private async void PlayClick(object sender,RoutedEventArgs e)
    {
        if (busy || currentFrame==null || activePlan==null) return;
        var moves=activePlan.Rows.Where(r=>r.Moves).ToArray();
        if (moves.Length==0) { Notify("图标都已就位，没有需要演示的移动。"); return; }
        busy=true;
        Page.IsEnabled=false;
        try
        {
            if (!await BeginMotion(currentFrame,true))
            { Notify("暂时无法在桌面播放动画，请重新预演。",true); return; }
            Motion.Fly(moves,true);
            await Task.Delay(MotionPanel.PreviewDuration);
            Notify("预演结束，桌面图标未移动。");
        }
        catch { Notify("暂时无法播放动画。",true); }
        finally { EndMotion(); busy=false; Page.IsEnabled=true; }
    }

    private void ArrangeClick(object sender, RoutedEventArgs e)
    {
        if (busy || engine==null || !ArrangeButton.IsEnabled || !ConfirmDraft(false) || activePlan==null) return;
        Run(false);
    }
    private void UndoClick(object sender, RoutedEventArgs e) => Run(true);

    private async void Run(bool undo,RestorePlan? restore=null)
    {
        if (busy || engine == null) return;
        busy = true;
        Page.IsEnabled = false;
        Notify(undo || restore!=null ? "正在恢复布局，请稍候…" : "正在按已保存的设置整理，请稍候…");
        try
        {
            var stamp = undoStamp;
            var plan = activePlan;
            var frame = restore?.Frame ?? currentFrame;
            var expected = saved;
            animationUnavailable=false;
            Action<PlanRow[]>? beforeBatch=null;
            if (frame!=null && (undo || restore!=null || plan?.Targets.Count>0) && await BeginMotion(frame,false))
                beforeBatch=AnimateBatch;
            var message = await Sta(() =>
            {
                string extra = "";
                LayoutResult result;
                if (undo) result = engine.Undo(stamp,beforeBatch);
                else if (restore!=null)
                {
                    result=engine.Arrange(restore.Frame,restore.Targets,beforeBatch);
                    if (restore.Missing+restore.Blocked>0) extra=$"已跳过 {restore.Missing+restore.Blocked} 个缺失或位置被占用的图标。";
                }
                else
                {
                    if (frame==null || plan==null || SettingsStore.Encode(store.Load())!=expected)
                        return "设置已变化，请重新打开并核对后再整理。";
                    // Only the displayed targets are authorized. A newly arrived icon is never added here.
                    result = engine.Arrange(frame,plan.Targets,beforeBatch);
                    extra = string.Join(" ",plan.Warnings);
                }
                var review = result.Review;
                string summary = result.Changed == 0 ? "未移动图标。" :
                    undo || restore!=null ? $"已恢复 {result.Changed} 个图标。" : $"已整理 {result.Changed} 个图标。";
                if (review.Added.Length + review.Missing.Length + review.Unreadable > 0) summary += review.Summary;
                if (result.Blocked > 0) summary += $"有 {result.Blocked} 个位置被占用，已跳过。";
                return summary + extra;
            });
            Notify(message+(animationUnavailable ? "桌面动画不可用。" : ""));
        }
        catch (Exception ex)
        {
            Notify(ex switch
            {
                InvalidOperationException when ex.Message.Contains("系统应用") || ex.Message.Contains("系统图标") =>
                    "系统图标已变化，操作暂停。请重新预演，如有未完成的操作请先恢复。",
                InvalidOperationException when ex.Message.Contains("自动排列") => "请右键桌面，在“查看”中关闭“自动排列图标”，再试一次。",
                InvalidOperationException when ex.Message.Contains("显示") => "请检查显示和排列设置。原备份已保留。",
                InvalidOperationException when ex.Message.Contains("桌面图标") => "请先确认桌面图标可见，再试一次。",
                IOException or UnauthorizedAccessException => "无法读写备份。请检查磁盘空间或写入权限。",
                _ => "操作未完成。请检查桌面，再查看是否需要恢复原布局。"
            },true);
        }
        finally
        {
            if (overlay!=null) await Task.Delay(95);
            EndMotion();
            busy = false;
            Page.IsEnabled = true;
            RefreshPlan();
            UpdateUndo();
        }
    }

    internal static Task<T> Sta<T>(Func<T> operation)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(operation()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
