using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public interface IDesktopPositioner : IDesktopReader
{
    // True only for a backend that submits all targets in a single positioning call.
    bool PositionsTogether => false;

    // The callback runs against fresh identities while the Shell owns their PIDLs.
    // No positioning is allowed until the callback has durably saved the journal.
    void Position(Func<DesktopFrame, IReadOnlyDictionary<string, Pixel>> prepare);
}

public sealed record LayoutResult(int Changed, int Blocked, IconReview Review, bool Recovery)
{
    public string Summary => $"移动 {Changed} 个图标。{Review.Summary}" +
        (Blocked > 0 ? $"另有 {Blocked} 个位置不可用，已跳过。" : "");
}

public sealed class LayoutEngine(IDesktopPositioner desktop, ILayoutStore store, bool ordered = false)
{
    public LayoutState Status()
    {
        using var gate = store.Lock();
        return store.Load();
    }

    public static string? Warning(DesktopGeometry original, DesktopGeometry current)
    {
        static string Size(DesktopGeometry g) =>
            $"{g.Primary.Right - g.Primary.Left} × {g.Primary.Bottom - g.Primary.Top}、缩放 {g.Dpi * 100 / 96}%";
        if (original.Primary != current.Primary || original.Dpi != current.Dpi)
            return $"显示参数已改变。备份时为 {Size(original)}，现在为 {Size(current)}。备份已保留。改回原分辨率和缩放后，点击“重新检查”即可继续撤销。";
        if (current.AutoArrange) return "请先关闭桌面“自动排列图标”。";
        return original != current ? "工作区、网格或屏幕布局已变化。请恢复原显示设置后重试，备份已保留。" : null;
    }

    public LayoutResult Arrange(DesktopFrame start, IReadOnlyDictionary<string, Pixel> targets,
        Action<PlanRow[]>? beforeBatch = null)
    {
        using var gate = store.Lock();
        var state = store.Load();
        if (state.Interrupted) throw new InvalidOperationException("上次操作中断，请先恢复原布局。");
        return Execute(state, start, targets, undo: false, beforeBatch);
    }

    public LayoutResult Undo(DateTimeOffset? expected = null, Action<PlanRow[]>? beforeBatch = null)
    {
        using var gate = store.Lock();
        var state = store.Load();
        var saved = state.Restorable ?? throw new InvalidOperationException("没有可撤销的布局。");
        if (expected != null && saved.Created != expected)
            throw new InvalidOperationException("备份已更新，请确认当前布局后重试。");
        var original = saved.Before.Icons.Where(i => saved.Targets.ContainsKey(i.Id))
            .ToDictionary(i => i.Id, i => i.Position);
        return Execute(state, saved.Before, original, undo: true, beforeBatch);
    }

    private LayoutResult Execute(LayoutState state, DesktopFrame start,
        IReadOnlyDictionary<string, Pixel> requested, bool undo, Action<PlanRow[]>? beforeBatch)
    {
        var tracking = new IconTracking(start);
        var sources = start.Icons.Where(i=>requested.ContainsKey(i.Id)).GroupBy(i=>i.Id)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Position);
        LayoutBackup? journal = null;
        var sent = new Dictionary<string, Pixel>();
        int blocked = 0;
        bool retryUndo = false;
        IconReview Review(DesktopFrame frame)
        {
            if (Warning(start.Geometry, frame.Geometry) is string reason)
                throw new InvalidOperationException(reason);
            return tracking.Review(frame);
        }

        IReadOnlyDictionary<string, Pixel> Prepare(DesktopFrame live)
        {
            var review = Review(live);
            retryUndo = undo && live.SkippedDuringRead != 0;
            var candidates = review.Eligible.Where(i => requested.TryGetValue(i.Id, out var p) && p != i.Position)
                .ToDictionary(i => i.Id, i => requested[i.Id]);
            int proposed = candidates.Count;
            // Never drag an item back across a boundary after a manual move since preview.
            if (!undo)
                foreach (var icon in review.Eligible)
                    if (sources.TryGetValue(icon.Id,out var old) && old!=icon.Position) candidates.Remove(icon.Id);
            Filter(candidates, live);
            blocked = proposed - candidates.Count;
            if (candidates.Count == 0) return candidates;

            if (!undo)
            {
                journal = new(DateTimeOffset.Now, live, candidates.ToImmutableDictionary());
                store.Save(state with { Pending = journal });
            }
            else if (!state.Interrupted)
                store.Save(state with { Undoing = true });

            sent = candidates;
            return sent;
        }

        if (!ordered) desktop.Position(Prepare);
        else
        {
            // A single journal protects the entire operation. Free occupied destinations
            // before reusing them and send each cycle to Explorer as one batch.
            var live = desktop.Read();
            var prepared = Prepare(live);
            var rows = live.Icons.Where(i => prepared.ContainsKey(i.Id))
                .Select(i => new PlanRow(i,FileCategory.Other,"",prepared[i.Id],Placement.Reorder));
            var batches=LayoutPlanner.OrderMoves([..rows],live.Geometry.Spacing);
            // Preserve dependency order inside the native array, including swaps.
            // Animation and the last preflight then run once for the entire batch.
            if (desktop.PositionsTogether && batches.Length>1)
                batches=[[..batches.SelectMany(b=>b)]];
            for (int n=0;n<batches.Length;n++)
            {
                var batch=batches[n];
                // The journal is durable. Animate before the final Shell call, then
                // re-read identities and occupied positions in Position after the animation.
                if (beforeBatch!=null)
                {
                    try { beforeBatch(batch.ToArray()); }
                    catch (Exception) { beforeBatch=null; } // Visual effects cannot prevent recovery.
                }
                desktop.Position(current =>
                {
                    var review = Review(current);
                    var eligible = review.Eligible.ToDictionary(i=>i.Id,i=>i.Position);
                    var targets = batch.Where(r => eligible.TryGetValue(r.Icon.Id,out var p) && p==r.Icon.Position)
                        .ToDictionary(r => r.Icon.Id,r => r.Target);
                    Filter(targets,current);
                    foreach (var row in batch)
                        if (!targets.ContainsKey(row.Icon.Id))
                        {
                            sent.Remove(row.Icon.Id);
                            if (eligible.ContainsKey(row.Icon.Id)) blocked++;
                        }
                    return targets;
                });
                if (n==batches.Length-1) break; // The final read below already verifies this batch.
                var verified = Review(desktop.Read());
                foreach (var row in batch)
                    if (sent.ContainsKey(row.Icon.Id) && verified.Eligible.Any(i =>
                        i.Id == row.Icon.Id && i.Position != row.Target))
                        throw new InvalidOperationException("图标没有排到指定位置，请先恢复原布局。");
            }
        }

        var after = desktop.Read();
        // A transient Shell enumeration failure is not proof of disappearance.
        if (after.SkippedDuringRead != 0) after = desktop.Read();
        var check = Review(after);
        var changed = new Dictionary<string, Pixel>();
        foreach (var icon in check.Eligible)
        {
            if (!sent.TryGetValue(icon.Id, out var target)) continue;
            if (icon.Position != target)
                throw new InvalidOperationException("资源管理器返回的位置与目标不符，请恢复未完成的操作。");
            changed.Add(icon.Id, target);
        }
        if (sent.Count > changed.Count && (after.SkippedDuringRead != 0 ||
            after.Icons.Any(i => sent.ContainsKey(i.Id) && !changed.ContainsKey(i.Id))))
            throw new InvalidOperationException("部分图标的位置暂时无法核实，已保留恢复记录。");

        if (undo)
        {
            // Leave the backup available for retry when a newly arrived icon occupies an old slot.
            if (blocked == 0 && !retryUndo && after.SkippedDuringRead == 0)
                store.Save(state.Pop());
        }
        else if (journal != null)
        {
            // Only confirmed moves can replace a useful undo point.
            store.Save(changed.Count == 0 ? state :
                state.Push(journal with { Targets = changed.ToImmutableDictionary() }));
        }
        return new(changed.Count, blocked, check, state.Interrupted);
    }

    internal static void Filter(Dictionary<string, Pixel> moves, DesktopFrame live)
    {
        var g = live.Geometry;
        bool Overlap(Pixel a, Pixel b) => g.AlignToGrid ? g.SameSlot(a,b) : a==b;

        // Exclude all moving sources simultaneously so a swap is valid. If a
        // target becomes unsafe its source remains occupied on the next pass.
        var accepted = new List<Pixel>();
        foreach (var (id, p) in moves.ToArray())
        {
            if (!g.WorkArea.Contains(p) || !g.Primary.Contains(p) || accepted.Any(q => Overlap(p, q)))
                moves.Remove(id);
            else accepted.Add(p);
        }
        bool removed;
        do
        {
            removed = false;
            var fixedItems = live.Icons.Where(i => !moves.ContainsKey(i.Id)).ToArray();
            foreach (var (id, p) in moves.ToArray())
                // Reserve the whole system icon slot even in free positioning mode or old backups.
                if (fixedItems.Any(i => i.IsProtected ? g.SameSlot(i.Position,p) : Overlap(i.Position,p)))
                    removed |= moves.Remove(id);
        } while (removed);
    }
}
