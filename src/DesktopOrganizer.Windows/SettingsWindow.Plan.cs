using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

public partial class SettingsWindow
{
    private DesktopFrame? currentFrame;
    private LayoutPlan? activePlan;

    private void ResetCount(string text)
    {
        activePlan = null;
        MoveCount.Text = text;
        SystemCount.Visibility = System.Windows.Visibility.Collapsed;
        SystemCount.ToolTip = null;
        Transfers.Text = PlanWarning.Text = "";
        PlayButton.IsEnabled = false;
        ArrangeButton.IsEnabled = false;
    }

    private void RefreshPlan()
    {
        ResetCount("正在统计…");
        currentFrame = null;
        if (draft.Mode == SortMode.ByColor) { RefreshColors(); return; }
        try { currentFrame = desktop.Read(); }
        catch { ResetCount("无法读取桌面，请重新检查。"); return; }
        Recalculate();
    }

    private void Recalculate()
    {
        if (currentFrame==null) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(Suffix.Text))
            {
                ResetCount("请先添加或清空输入的后缀。");
                return;
            }
            ShowPlan(currentFrame,draft.Planner().Plan(currentFrame));
        }
        catch (ArgumentException) { ResetCount("请先检查分区设置。"); }
    }

    private void ShowPlan(DesktopFrame frame, LayoutPlan plan)
    {
        currentFrame = frame;
        activePlan = plan;
        var counts = plan.Moves.GroupBy(r=>r.Category).OrderBy(g=>g.Key)
            .Select(g=>$"{Labels[(int)g.Key]} {g.Count()} 个");
        MoveCount.Text = plan.Targets.Count==0 ? "将移动：0 个" : "将移动："+string.Join("、",counts);
        var pinned=plan.Rows.Where(r=>r.Status is Placement.System or Placement.Pinned).Select(r=>r.Icon.Name).ToArray();
        int manual=plan.Rows.Count(r=>r.Status==Placement.Pinned);
        SystemCount.Text=manual==0 ? $"系统图标固定 {pinned.Length} 个" : $"已固定 {pinned.Length} 个 · 手动 {manual} 个";
        SystemCount.Visibility=pinned.Length==0 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        SystemCount.ToolTip="始终保留原位，包括补位和撤销时。\n"+string.Join("\n",pinned);
        int compacted = plan.Rows.Count(r=>r.Status==Placement.CompactLeft);
        PlanWarning.Text = string.Join(" ",plan.Warnings);
        if (compacted>0) PlanWarning.Text = $"其中 {compacted} 个图标将按原顺序补齐左侧空位。" + PlanWarning.Text;
        Transfers.Text = "";
        if (draft.Mode==SortMode.ByType && draft.MoveOutsiders)
        {
            var zones = draft.Zones.Select(z=>z.Area.Resolve(frame.Geometry.WorkArea)).ToArray();
            var entries = plan.Rows.Where(r=>r.Moves && zones.Any(a=>a.Contains(r.Icon.Position)
                && !a.Contains(r.Target))).Select(r=>$"{r.Icon.Name} → {r.Zone}").ToArray();
            Transfers.Text = entries.Length==0 ? "本次没有需要移出的图标。" : string.Join("\n",entries);
        }
        UpdateUndo();
    }
}
