using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public static class ColorPlanner
{
    // IconTone values are persisted in manual corrections. Keep display order independent.
    public static ImmutableArray<IconTone> Order { get; } =
        [IconTone.Blue, IconTone.Red, IconTone.Orange, IconTone.Yellow, IconTone.Green, IconTone.Purple, IconTone.Neutral];
    private static readonly string[] Labels = ["红","橙","黄","绿","蓝","紫","黑白灰"];
    public static string Label(IconTone? tone) => tone.HasValue ? Labels[(int)tone.Value] : "未识别";
    public static IEnumerable<string> Names => Order.Select(t=>Label(t));

    public static LayoutPlan Plan(DesktopFrame frame,OrganizerSettings settings,
        IReadOnlyDictionary<string,IconTone?> detected, IReadOnlyDictionary<string,IconTone> overrides)
    {
        var g=frame.Geometry;
        if (g.Spacing.X<=0 || g.Spacing.Y<=0) throw new ArgumentException("无法确定图标间距。");
        var known = frame.Icons.CountBy(i=>i.Id).ToDictionary();
        var rows=ImmutableArray.CreateBuilder<PlanRow>();
        var warnings=ImmutableArray.CreateBuilder<string>();
        var area=g.WorkArea;
        var zones=settings.Zones.Select(z=>z.Area.Resolve(area)).ToArray();
        var middle=area.Left+(area.Right-area.Left)/2;
        // Membership comes from the current position, never the file extension.
        // Keep the two unzoned margins separate as well.
        int Region(Pixel p)
        {
            int zone=Array.FindIndex(zones,z=>z.Contains(p));
            return zone>=0 ? zone : p.X<middle ? -1 : -2;
        }
        var items=new List<(DesktopIcon Icon,IconTone Tone)>();
        var occupied=frame.Icons.CountBy(i=>i.Position).ToDictionary();
        int unknown=0, unsafeSlots=0;
        var rules=FileClassifier.Default;
        void Reserve(DesktopIcon icon,Placement why) =>
            rows.Add(new(icon,rules.Classify(icon),"保留原位",icon.Position,why));
        foreach (var icon in frame.Icons)
        {
            if (!g.Primary.Contains(icon.Position)) { Reserve(icon,Placement.Secondary); continue; }
            if (icon.Kind==IconKind.System) { Reserve(icon,Placement.System); continue; }
            if (icon.IsPinned) { Reserve(icon,Placement.Pinned); continue; }
            if (!icon.IsMovable(g) || known[icon.Id]!=1 || icon.Id.Length==0)
            { Reserve(icon,Placement.Unverified); continue; }
            if (!settings.ColorTypes.Contains(rules.Classify(icon)))
            { Reserve(icon,Placement.Excluded); continue; }
            IconTone? tone=overrides.TryGetValue(icon.Id,out var chosen) ? chosen : detected.GetValueOrDefault(icon.Id);
            if (tone == null) { unknown++; Reserve(icon,Placement.Unverified); continue; }
            if (!area.Contains(icon.Position) || occupied[icon.Position]!=1 ||
                frame.PrimaryIcons.Any(other=>other.Id!=icon.Id && (g.AlignToGrid || other.IsProtected)
                    && g.SameSlot(icon.Position,other.Position)))
            { unsafeSlots++; Reserve(icon,Placement.Unverified); continue; }
            items.Add((icon,tone.Value));
        }
        if (unsafeSlots>0) warnings.Add($"{unsafeSlots} 个图标的位置重叠或超出工作区，已保留原位。");
        if (unknown>0) warnings.Add($"{unknown} 个图标未识别出颜色，可手动选择。");
        if (g.AutoArrange) warnings.Add("自动排列已开启，实际整理前请先关闭。");
        if (frame.SkippedDuringRead>0) warnings.Add("有图标未能完整读取，请重新预演。");
        var pinned=rows.ToImmutable();
        rows.Clear();
        foreach (var group in items.GroupBy(item=>Region(item.Icon.Position)).OrderBy(g=>g.Key))
        {
            int index=group.Key;
            bool right=index>=0 ? zones[index].Left-area.Left>area.Right-zones[index].Right : index==-2;
            string region=index>=0 ? settings.Zones[index].Name : right ? "右侧空白区" : "左侧空白区";
            // A permutation of occupied slots preserves gaps and the shape of each block.
            var slots=group.Select(i=>i.Icon.Position)
                .OrderBy(p=>right ? -(long)p.X : p.X).ThenBy(p=>p.Y).ToArray();
            int n=0;
            foreach (var (icon,tone) in group.OrderBy(i=>Order.IndexOf(i.Tone))
                .ThenBy(i=>rules.Classify(i.Icon)).ThenBy(i=>i.Icon.Name,LayoutPlanner.Names)
                .ThenBy(i=>i.Icon.Id,StringComparer.Ordinal))
            {
                var target=slots[n++];
                rows.Add(new PlanRow(icon,rules.Classify(icon),Label(tone),target,
                    icon.Position==target ? Placement.InPlace : Placement.Reorder) { Region=region });
            }
        }
        rows.AddRange(pinned);
        var result=rows.ToImmutable();
        return new(result,warnings.ToImmutable(),LayoutPlanner.OrderMoves(result,g.Spacing));
    }
}
