using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public sealed record SavedLayout(string Name,DateTimeOffset Created,DesktopGeometry Geometry,
    ImmutableDictionary<string,Pixel> Positions)
{
    public RestorePlan Preview(DesktopFrame frame)
    {
        // A saved arrangement can be captured with automatic ordering enabled,
        // but restoration requires it to be turned off at execution time.
        string? issue=LayoutEngine.Warning(Geometry with {AutoArrange=false},frame.Geometry);
        var candidates=AutoPartitioner.Eligible(frame).Where(i=>Positions.TryGetValue(i.Id,out var p) && p!=i.Position)
            .ToDictionary(i=>i.Id,i=>Positions[i.Id]);
        int count=candidates.Count;
        LayoutEngine.Filter(candidates,frame);
        var present=frame.Icons.Select(i=>i.Id).ToHashSet();
        int missing=Positions.Keys.Count(k=>!present.Contains(k));
        int locked=frame.PrimaryIcons.Count(i=>i.IsProtected);
        int added=AutoPartitioner.Eligible(frame).Count(i=>!Positions.ContainsKey(i.Id));
        int blocked=count-candidates.Count;
        if (issue!=null) candidates.Clear();
        return new(frame,candidates.ToImmutableDictionary(),missing,added,locked,blocked,issue);
    }
}

public sealed record RestorePlan(DesktopFrame Frame,ImmutableDictionary<string,Pixel> Targets,
    int Missing,int Added,int Locked,int Blocked,string? Warning)
{
    public string Summary => Warning ?? $"将移动 {Targets.Count} 个，固定 {Locked} 个。新增 {Added} 个保留原位，缺少 {Missing} 个，位置被占用 {Blocked} 个。";
}

// Pins and archives use stable identities, never paths or filenames. Coordinate
// writes with the same lock as menu arrangement, including the animation interval.
public sealed class LayoutLibrary(string directory)
{
    private readonly LayoutStore journal=new(directory);
    private readonly string pins=Path.Combine(directory,"pins-v1.json");
    private readonly string layouts=Path.Combine(directory,"archives-v1.json");

    private static void ValidatePins(ImmutableHashSet<string> ids)
    {
        if (ids.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("固定名单无效。");
    }

    public ImmutableHashSet<string> Pins() => CheckedFile.Read(pins,ImmutableHashSet<string>.Empty,ValidatePins);

    public void SetPins(ImmutableHashSet<string> expected,ImmutableHashSet<string> value)
    {
        using var gate=journal.Lock();
        if (!Pins().SetEquals(expected)) throw new InvalidOperationException("固定名单已更新，请重新打开。");
        CheckedFile.Write(pins,value,ValidatePins);
    }

    public DesktopFrame Protect(DesktopFrame frame)
    {
        var ids=Pins();
        if (ids.IsEmpty && !frame.Icons.Any(i=>i.IsPinned)) return frame;
        return frame with { Icons=[..frame.Icons.Select(i=>i with {
            IsPinned=(i.Kind is IconKind.File or IconKind.Folder) && ids.Contains(i.Id)
        })] };
    }

    private static void ValidateLayouts(ImmutableArray<SavedLayout> all)
    {
        if (all.IsDefault || all.Any(x=>x==null || string.IsNullOrWhiteSpace(x.Name) || x.Geometry==null ||
            x.Positions==null || x.Positions.Count==0 || x.Positions.Any(p=>string.IsNullOrWhiteSpace(p.Key) ||
                !x.Geometry.WorkArea.Contains(p.Value))) ||
            all.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=all.Length)
            throw new InvalidDataException("布局存档无效。");
    }

    public ImmutableArray<SavedLayout> All() => CheckedFile.Read(layouts,ImmutableArray<SavedLayout>.Empty,ValidateLayouts);

    public SavedLayout Capture(string name,DesktopFrame frame)
    {
        name=name.Trim();
        if (name.Length is 0 or >32 || name.Any(char.IsControl)) throw new ArgumentException("请输入 1 到 32 个字的存档名称。");
        if (frame.SkippedDuringRead!=0) throw new InvalidOperationException("图标没有读取完整，请重新打开存档窗口。");
        var positions=frame.PrimaryIcons.Where(i=>(i.Kind is IconKind.File or IconKind.Folder) &&
            i.Id.Length>0 && frame.Geometry.WorkArea.Contains(i.Position)).GroupBy(i=>i.Id)
            .Where(g=>g.Count()==1).ToImmutableDictionary(g=>g.Key,g=>g.Single().Position);
        if (positions.Count==0) throw new InvalidOperationException("没有可存档的主屏图标。");
        using var gate=journal.Lock();
        if (journal.Load().Interrupted) throw new InvalidOperationException("请先恢复上次未完成的布局。");
        var old=All();
        if (old.Any(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("已有同名存档，请换个名字。");
        var item=new SavedLayout(name,DateTimeOffset.Now,frame.Geometry,positions);
        CheckedFile.Write(layouts,old.Insert(0,item),ValidateLayouts);
        return item;
    }

    public void Remove(SavedLayout selected)
    {
        using var gate=journal.Lock();
        var old=All();
        var next=old.RemoveAll(x=>x.Name==selected.Name && x.Created==selected.Created);
        if (next.Length==old.Length) throw new InvalidOperationException("存档已变化，请重新打开。");
        CheckedFile.Write(layouts,next,ValidateLayouts);
    }
}
