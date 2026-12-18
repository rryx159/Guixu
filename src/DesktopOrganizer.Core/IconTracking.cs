using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public sealed record IconReview(
    ImmutableArray<DesktopIcon> Eligible,
    ImmutableArray<DesktopIcon> Reserved,
    ImmutableArray<string> Added,
    ImmutableArray<string> Missing,
    int Unreadable,
    string? BlockReason)
{
    public string Summary => $"新增 {Added.Length} 个保留原位，消失 {Missing.Length} 个已跳过，读取时跳过 {Unreadable} 个。";
}

// Use a new instance for each operation. Seed it with the pre-operation frame
// (or the saved frame for undo). Never admit a new identity to the original set.
public sealed class IconTracking
{
    private readonly DesktopGeometry geometry;
    private readonly HashSet<string> baseline;
    private readonly HashSet<string> remaining;
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);
    private readonly HashSet<string> added = new(StringComparer.Ordinal);

    public IconTracking(DesktopFrame start)
    {
        geometry = start.Geometry;
        baseline = start.Icons.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        remaining = start.Icons.GroupBy(i => i.Id, StringComparer.Ordinal)
            .Where(g => g.Count() == 1 && g.First().IsMovable(geometry))
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
    }

    public IconReview Review(DesktopFrame current)
    {
        var counts = current.Icons.CountBy(i => i.Id, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);
        foreach (var key in counts.Keys)
            if (!baseline.Contains(key)) added.Add(key);

        foreach (var key in remaining.ToArray())
            if (!counts.ContainsKey(key))
            {
                remaining.Remove(key);
                missing.Add(key);
            }

        // Fail closed on global state changes. Individual item changes only
        // reduce the set eligible for positioning and never invalidate siblings.
        string? reason = current.Geometry.AutoArrange ? "请先关闭桌面“自动排列图标”。" :
            current.Geometry != geometry ? "显示参数或网格状态发生变化，请重新读取桌面。" : null;
        var eligible = ImmutableArray.CreateBuilder<DesktopIcon>();
        var reserved = ImmutableArray.CreateBuilder<DesktopIcon>();
        foreach (var icon in current.Icons)
        {
            if (counts[icon.Id] != 1 || !icon.IsMovable(geometry))
                remaining.Remove(icon.Id);
            if (reason == null && remaining.Contains(icon.Id))
                eligible.Add(icon);
            else
                reserved.Add(icon);
        }
        return new(eligible.ToImmutable(), reserved.ToImmutable(), [.. added], [.. missing],
            current.SkippedDuringRead, reason);
    }
}
