using System.Collections.Immutable;
using System.Globalization;

namespace DesktopOrganizer.Core;

public readonly record struct Proportions(double Left, double Top, double Right, double Bottom)
{
    public Bounds Resolve(Bounds area)
    {
        if (!(0 <= Left && Left < Right && Right <= 1 && 0 <= Top && Top < Bottom && Bottom <= 1))
            throw new ArgumentException("分区比例须在 0 到 1 之间且面积大于零。");
        int X(double x) => area.Left + (int)Math.Round(x * (area.Right - area.Left));
        int Y(double y) => area.Top + (int)Math.Round(y * (area.Bottom - area.Top));
        return new(X(Left), Y(Top), X(Right), Y(Bottom));
    }
}

public sealed record Zone(string Name, Proportions Area, ImmutableArray<FileCategory> Categories,
    bool IsFallback = false, ImmutableArray<string> Extensions = default)
{
    public static ImmutableArray<Zone> DocumentsLeft { get; } =
    [
        new("左半区 · 文档", new(0,0,0.5,1), [FileCategory.Document]),
        new("右半区 · 其他", new(0.5,0,1,1), [], IsFallback: true)
    ];
}

public enum Placement { CrossZone, Reorder, InPlace, Full, System, Secondary, Unverified, Excluded, MoveOutside, CompactLeft, Pinned }
public sealed record PlanRow(DesktopIcon Icon, FileCategory Category, string Zone, Pixel Target,
    Placement Status, bool Overflow = false)
{
    public string Region { get; init; } = "";
    public bool Moves => Icon.Position != Target;
}

public sealed record LayoutPlan(ImmutableArray<PlanRow> Rows, ImmutableArray<string> Warnings,
    ImmutableArray<ImmutableArray<PlanRow>> Steps)
{
    public IEnumerable<PlanRow> Moves => Steps.SelectMany(step => step);
    public IReadOnlyDictionary<string, Pixel> Targets => Moves.ToDictionary(r => r.Icon.Id, r => r.Target);

    public DesktopFrame Simulate(DesktopFrame frame)
    {
        var targets = Targets;
        return frame with { Icons = [..frame.Icons.Select(i =>
            targets.TryGetValue(i.Id, out var p) ? i with { Position = p } : i)] };
    }
}

// Pure planning: no Shell access, storage or file operations.
public sealed class LayoutPlanner
{
    internal static readonly IComparer<string> Names = Comparer<string>.Create((a,b) =>
        CultureInfo.GetCultureInfo("zh-CN").CompareInfo.Compare(a,b,
            CompareOptions.IgnoreCase | CompareOptions.NumericOrdering));
    private readonly ImmutableArray<Zone> zones;
    private readonly int fallback;
    private readonly bool moveOutsiders;
    private readonly bool compactLeft;
    private readonly FileClassifier classifier;
    private readonly Dictionary<string,int> extensions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FileCategory,int> categories = new();

    public LayoutPlanner(IEnumerable<Zone> definitions, FileClassifier? classifier = null, bool moveOutsiders = false,
        bool compactLeft = true)
    {
        this.moveOutsiders = moveOutsiders;
        this.compactLeft = compactLeft;
        this.classifier = classifier ?? FileClassifier.Default;
        zones = [..definitions];
        if (zones.IsEmpty || zones.Count(z => z.IsFallback) > 1 ||
            zones.Any(z => string.IsNullOrWhiteSpace(z.Name)) || zones.Select(z => z.Name).Distinct().Count() != zones.Length)
            throw new ArgumentException("最多启用一个“其他”区，分区名称不能重复。");
        fallback = Array.FindIndex(zones.ToArray(),z => z.IsFallback);
        for (int i = 0; i < zones.Length; i++)
        {
            var zone = zones[i];
            if (!zone.Categories.IsDefault)
                foreach (var category in zone.Categories)
                    if (!categories.TryAdd(category,i)) throw new ArgumentException("同一类型不能分给多个区域。");
            if (!zone.Extensions.IsDefault)
                foreach (string ext in zone.Extensions)
                    if (!extensions.TryAdd(FileClassifier.Normalize(ext), i))
                        throw new ArgumentException("同一后缀不能分给多个区域。");
        }
    }

    internal int Match(DesktopIcon icon)
    {
        var type = classifier.Classify(icon);
        if (type == FileCategory.Other && FileClassifier.Default.Classify(icon) != type) return fallback;
        // A suffix can refine an assigned type, never re-enable a disabled known type.
        if (icon.Kind == IconKind.File && extensions.TryGetValue(icon.Extension, out int exact) &&
            categories.ContainsKey(type)) return exact;
        return categories.GetValueOrDefault(type, fallback);
    }

    public LayoutPlan Plan(DesktopFrame frame)
    {
        var g = frame.Geometry;
        var work = g.WorkArea;
        var step = g.Spacing;
        if (step.X <= 0 || step.Y <= 0 || work.Left >= work.Right || work.Top >= work.Bottom)
            throw new ArgumentException("桌面可用范围或图标间距无效。");
        var areas = zones.Select(z => z.Area.Resolve(work)).ToArray();
        for (int i = 0; i < areas.Length; i++)
        for (int j = 0; j < i; j++)
        {
            var a = areas[i]; var b = areas[j];
            if (a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom)
                throw new ArgumentException("分区不能相互重叠。");
        }
        var multiplicity = frame.Icons.CountBy(i => i.Id).ToDictionary();
        var fixedRows = new List<PlanRow>();
        var movable = new List<DesktopIcon>();
        var preferred = new Dictionary<string,int>();
        int outside = zones.Length;
        foreach (var icon in frame.Icons)
        {
            if (icon.IsMovable(g) && icon.Id.Length != 0 && multiplicity[icon.Id] == 1)
            {
                int match = Match(icon);
                if (match < 0 && moveOutsiders && areas.Any(a => a.Contains(icon.Position))) match = outside;
                if (match < 0)
                {
                    fixedRows.Add(new(icon,FileClassifier.Default.Classify(icon),"保留原位",icon.Position,Placement.Excluded));
                    continue;
                }
                preferred.Add(icon.Id,match);
                movable.Add(icon);
            }
            else
            {
                var reason = !g.Primary.Contains(icon.Position) ? Placement.Secondary :
                    icon.Kind == IconKind.System ? Placement.System : icon.IsPinned ? Placement.Pinned : Placement.Unverified;
                fixedRows.Add(new(icon, classifier.Classify(icon), "保留原位", icon.Position, reason));
            }
        }

        var ordered = movable.OrderBy(i => i.Name, Names).ThenBy(i => i.Name, StringComparer.Ordinal)
            .ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
        // The extra bucket is usable only for the explicit move-out option.
        var external = moveOutsiders ? Grid(g,frame,work).Where(p => !areas.Any(a =>
            p.X < a.Right && p.X+step.X > a.Left && p.Y < a.Bottom && p.Y+step.Y > a.Top)).ToList() : [];
        var slots = areas.Select(a => Grid(g, frame, a).ToList()).Append(external).ToArray();
        void Reserve(Pixel p)
        {
            foreach (var list in slots) list.RemoveAll(q =>
                Math.Abs((long)p.X - q.X) < step.X && Math.Abs((long)p.Y - q.Y) < step.Y);
        }
        foreach (var fixedRow in fixedRows) Reserve(fixedRow.Target);

        // Start with every movable source free. Each unplaced item is then pinned
        // at its original location, which may reduce either area's remaining capacity.
        var pinned = new HashSet<string>();
        var groups = slots.Select(_ => new List<DesktopIcon>()).ToArray();
        while (true)
        {
            foreach (var group in groups) group.Clear();
            var excess = new List<DesktopIcon>();
            foreach (var icon in ordered)
            {
                if (pinned.Contains(icon.Id)) continue;
                int index = preferred[icon.Id];
                if (groups[index].Count >= slots[index].Count && index!=outside && fallback>=0)
                    index = fallback;
                if (groups[index].Count < slots[index].Count) groups[index].Add(icon);
                else excess.Add(icon);
            }
            if (excess.Count == 0) break;
            foreach (var icon in excess)
            {
                pinned.Add(icon.Id);
                Reserve(icon.Position);
            }
        }

        var rows = ImmutableArray.CreateBuilder<PlanRow>();
        for (int i = 0; i < groups.Length; i++)
        for (int n = 0; n < groups[i].Count; n++)
        {
            var icon = groups[i][n];
            var target = slots[i][n];
            var action = i == outside ? Placement.MoveOutside : target == icon.Position ? Placement.InPlace :
                areas[i].Contains(icon.Position) ? Placement.Reorder : Placement.CrossZone;
            rows.Add(new(icon, FileClassifier.Default.Classify(icon), i==outside ? "分区外空位" : zones[i].Name, target, action, preferred[icon.Id] != i));
        }
        foreach (var icon in ordered.Where(i => pinned.Contains(i.Id)))
            rows.Add(new(icon, FileClassifier.Default.Classify(icon), "保留原位", icon.Position, Placement.Full));
        rows.AddRange(fixedRows.OrderBy(r => r.Icon.Position.X).ThenBy(r => r.Icon.Position.Y));
        if (compactLeft && fallback<0) CloseLeftGaps(frame,areas,rows);
        var warnings = ImmutableArray.CreateBuilder<string>();
        int overflow = rows.Count(r => r.Overflow);
        if (overflow != 0) warnings.Add($"分区容量不足，{overflow} 个图标转入“{zones[fallback].Name}”。");
        if (pinned.Count != 0) warnings.Add($"可用空位不足，{pinned.Count} 个图标保留原位。");
        if (g.AutoArrange) warnings.Add("自动排列已开启，实际整理前请先关闭。");
        if (frame.SkippedDuringRead != 0) warnings.Add($"有 {frame.SkippedDuringRead} 个图标未能完整读取，请刷新。");
        var result = rows.ToImmutable();
        return new(result, warnings.ToImmutable(), OrderMoves(result, step));
    }

    // Pack in visual order after allocating the requested zones. Only final destinations
    // are occupied, so an item sent to the right releases its old slot in this same plan.
    private void CloseLeftGaps(DesktopFrame frame, Bounds[] areas, ImmutableArray<PlanRow>.Builder rows)
    {
        var g=frame.Geometry;
        var work=g.WorkArea;
        var step=g.Spacing;
        var left=work with { Right=work.Left+(work.Right-work.Left)/2 };
        bool Overlaps(Pixel a,Pixel b) => Math.Abs((long)a.X-b.X)<step.X && Math.Abs((long)a.Y-b.Y)<step.Y;

        // An empty rectangle is just a guide. Don't pull icons across a configured zone.
        var boundaries=areas.Where((_,i)=>moveOutsiders || !zones[i].Categories.IsDefaultOrEmpty ||
            !zones[i].Extensions.IsDefaultOrEmpty).ToArray();
        int Region(Pixel p) => Array.FindIndex(boundaries,a=>a.Contains(p));
        bool Fits(Pixel p,int region) => region>=0
            ? p.X+step.X<=boundaries[region].Right && p.Y+step.Y<=boundaries[region].Bottom
            : !boundaries.Any(a=>p.X<a.Right && p.X+step.X>a.Left && p.Y<a.Bottom && p.Y+step.Y>a.Top);
        var packs = Enumerable.Range(0,rows.Count)
            .Where(i=>(rows[i].Status is Placement.Excluded or Placement.MoveOutside) &&
                left.Contains(rows[i].Target) && classifier.Classify(rows[i].Icon)==rows[i].Category)
            .OrderBy(i=>rows[i].Target.X).ThenBy(i=>rows[i].Target.Y)
            .GroupBy(i=>Region(rows[i].Target)).ToArray();
        if (packs.Length==0) return;
        var grid=Grid(g,frame,left).ToArray();
        foreach (var pack in packs)
        {
            var cells=grid.Where(p=>Region(p)==pack.Key && Fits(p,pack.Key)).ToArray();
            int next=0;
            foreach (int i in pack)
            {
                var row=rows[i];
                var current=row.Target;
                while (next<cells.Length)
                {
                    var slot=cells[next];
                    if (slot.X>current.X || slot.X==current.X && slot.Y>current.Y) break;
                    next++;
                    if (slot==current) break;
                    if (rows.Any(other=>other!=row && Overlaps(slot,other.Target))) continue;
                    rows[i]=row.Status==Placement.MoveOutside ? row with { Target=slot } :
                        row with { Target=slot, Zone="左侧空位", Status=Placement.CompactLeft };
                    break;
                }
            }
        }
    }

    // A target depends on its old occupants. Emit dependencies first. Mutual
    // dependencies form one simultaneous swap, without using any temporary slot.
    internal static ImmutableArray<ImmutableArray<PlanRow>> OrderMoves(ImmutableArray<PlanRow> rows, Pixel step)
    {
        var moves = rows.Where(r => r.Moves).OrderByDescending(r => r.Status == Placement.CrossZone).ToArray();
        var result = ImmutableArray.CreateBuilder<ImmutableArray<PlanRow>>();
        var active = new Stack<int>();
        var onStack = new bool[moves.Length];
        var index = new int[moves.Length];
        var low = new int[moves.Length];
        int next = 0;

        void Visit(int i)
        {
            index[i] = low[i] = ++next;
            active.Push(i);
            onStack[i] = true;
            var p = moves[i].Target;
            for (int j = 0; j < moves.Length; j++)
            {
                var q = moves[j].Icon.Position;
                if (i == j || Math.Abs((long)p.X-q.X) >= step.X || Math.Abs((long)p.Y-q.Y) >= step.Y)
                    continue;
                if (index[j] == 0)
                {
                    Visit(j);
                    low[i] = Math.Min(low[i], low[j]);
                }
                else if (onStack[j]) low[i] = Math.Min(low[i], index[j]);
            }
            if (low[i] != index[i]) return;
            var batch = ImmutableArray.CreateBuilder<PlanRow>();
            int member;
            do
            {
                member = active.Pop();
                onStack[member] = false;
                batch.Add(moves[member]);
            } while (member != i);
            result.Add(batch.ToImmutable());
        }

        for (int i = 0; i < moves.Length; i++)
            if (index[i] == 0) Visit(i);
        return result.ToImmutable();
    }

    internal static IEnumerable<Pixel> Grid(DesktopGeometry g, DesktopFrame frame, Bounds zone)
    {
        var work = g.WorkArea;
        var step = g.Spacing;
        var origin = new Pixel(work.Left,work.Top);
        // Use the most frequent Explorer grid offset, independent of enumeration order.
        var phase = g.AlignToGrid ? frame.PrimaryIcons.Where(i => work.Contains(i.Position))
            .Select(i => new Pixel((i.Position.X - origin.X) % step.X, (i.Position.Y - origin.Y) % step.Y))
            .GroupBy(p => p).OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.X).ThenBy(group => group.Key.Y)
            .Select(group => group.Key).FirstOrDefault() : default;
        origin += phase;
        // Keep the Explorer phase even when traversing the grid backwards.
        // A full pitch must fit inside the zone, including the icon's label.
        bool fromRight = zone.Left - work.Left > work.Right - zone.Right;
        int firstX = zone.Left, lastX = zone.Right-step.X, top = zone.Top;
        if (g.AlignToGrid)
        {
            static int AtOrAfter(int start,int edge,int pitch) =>
                start >= edge ? start : start + ((edge-start+pitch-1)/pitch)*pitch;
            firstX = AtOrAfter(origin.X,zone.Left,step.X);
            top = AtOrAfter(origin.Y,zone.Top,step.Y);
            if (firstX>lastX) yield break;
            lastX -= (lastX-firstX)%step.X;
        }
        int delta = fromRight ? -step.X : step.X;
        for (int x = fromRight ? lastX : firstX; x >= firstX && x <= lastX; x += delta)
            for (int y = top; y <= zone.Bottom - step.Y; y += step.Y)
                yield return new Pixel(x,y);
    }
}
