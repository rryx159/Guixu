using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public sealed record ZoneLoad(string Name,int Count,int Capacity);
public sealed record PartitionProposal(OrganizerSettings Settings,ImmutableArray<ZoneLoad> Loads,LayoutPlan Preview);

// Search edge-aligned strips. Each strip may contain one or more stacked zones.
// Costs always prefer fitting the icons over the aesthetic size target.
public static class AutoPartitioner
{
    private static readonly string[] Names=["文档","图片","视频","音频","压缩包","快捷方式","文件夹","其他后缀"];
    public static string Label(FileCategory type) => Names[(int)type];
    private sealed record Block(Zone Zone,bool Right,int Count);
    private sealed record Piece(Block Item,Proportions Area,Piece? Previous);
    private sealed record Choice(int Missing,double Cost,Piece? Tail)
    {
        public bool Beats(Choice? other) => other==null || Missing<other.Missing ||
            (Missing==other.Missing && Cost<other.Cost-1e-8);
    }

    public static IEnumerable<DesktopIcon> Eligible(DesktopFrame frame)
    {
        var ids=frame.Icons.CountBy(i=>i.Id).ToDictionary();
        return frame.Icons.Where(i=>i.Id.Length>0 && ids[i.Id]==1 && i.IsMovable(frame.Geometry));
    }

    private static Zone[] Rules(OrganizerSettings settings,HashSet<FileCategory> selected,bool keepGroups)
    {
        if (keepGroups) return settings.Zones.ToArray();
        var result=new List<Zone>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Zone zone)
        {
            string name=zone.Name;
            for (int n=2; !names.Add(name); n++)
                name=zone.Name[..Math.Min(zone.Name.Length,16)]+" "+n;
            result.Add(zone with { Name=name });
        }
        foreach (var z in settings.Zones)
        {
            // Keep custom suffix destinations and the optional catch-all as explicit blocks.
            if (z.IsFallback || z.Extensions.Length>0)
            {
                if (z.Categories.Length==1 && selected.Remove(z.Categories[0])) { Add(z); continue; }
                Add(z with { Categories=[] });
            }
            foreach (var category in z.Categories)
            {
                if (!selected.Remove(category)) continue;
                string name=z.Categories.Length==1 ? z.Name : Label(category)+"区";
                Add(new Zone(name,z.Area,[category],false,[]));
            }
        }
        foreach (var category in selected.Order())
        {
            var anchor=category is FileCategory.Shortcut or FileCategory.Other ?
                new Proportions(0,0,.5,1) : new Proportions(.5,0,1,1);
            Add(new Zone(Label(category)+"区",anchor,[category],false,[]));
        }
        return result.ToArray();
    }

    public static PartitionProposal Generate(DesktopFrame frame, OrganizerSettings source,
        IEnumerable<FileCategory> selected,bool keepGroups=false,bool fillScreen=false)
    {
        source.Planner();
        var g=frame.Geometry;
        var work=g.WorkArea;
        int width=work.Right-work.Left,height=work.Bottom-work.Top;
        if (width<=0 || height<=0 || g.Spacing.X<=0 || g.Spacing.Y<=0)
            throw new ArgumentException("无法读取主屏可用范围。");
        var zones=Rules(source,selected.ToHashSet(),keepGroups);
        if (zones.Length==0) throw new ArgumentException("请至少勾选一种文件类型。");
        var classifier=source.Excluded.Aggregate(FileClassifier.Default,(r,ext)=>r.Without(ext));
        var matcher=new LayoutPlanner(zones,classifier);
        var candidates=Eligible(frame).Select(icon=>(icon.Id,zone:matcher.Match(icon))).Where(x=>x.zone>=0).ToArray();
        if (candidates.Length==0) throw new ArgumentException("主屏没有符合这些规则的图标。请调整勾选，原分区会保留。");
        var movable=candidates.Select(x=>x.Id).ToHashSet();
        var reserved=frame.Icons.Where(i=>!movable.Contains(i.Id)).Select(i=>i.Position).ToArray();
        bool Free(Pixel p) => !reserved.Any(q=>Math.Abs((long)q.X-p.X)<g.Spacing.X &&
            Math.Abs((long)q.Y-p.Y)<g.Spacing.Y);
        var blocks=zones.Select((z,i)=>new Block(z,z.Area.Left>1-z.Area.Right+1e-8,
            candidates.Count(x=>x.zone==i))).ToArray();
        var grid=LayoutPlanner.Grid(g,frame,work).ToArray();
        int[] xs=grid.Select(p=>p.X).Distinct().Order().ToArray();
        int[] ys=grid.Select(p=>p.Y).Distinct().Order().ToArray();
        int cols=xs.Length,rows=ys.Length;
        if (cols==0 || rows==0) throw new ArgumentException("主屏没有足够的图标位置。");
        // Prefix sums count usable slots in any candidate rectangle, including holes
        // left by protected desktop items. A moving icon's own slot is available.
        int[,] Prefix(int offset)
        {
            var free=new int[cols+1,rows+1];
            for (int x=0;x<cols;x++)
            for (int y=0;y<rows;y++)
                free[x+1,y+1]=free[x,y+1]+free[x+1,y]-free[x,y]+(Free(new(xs[x]+offset,ys[y])) ? 1 : 0);
            return free;
        }
        var normal=Prefix(0);
        // With snapping off, only a strip ending at the right screen edge has
        // a non-integral pitch remainder. Its slots start flush against that edge.
        var shifted=g.AlignToGrid || width%g.Spacing.X==0 ? normal : Prefix(width%g.Spacing.X);
        int Capacity(int l,int t,int r,int b)
        {
            var free=r==cols && l>0 ? shifted : normal;
            return free[r,b]-free[l,b]-free[r,t]+free[l,t];
        }
        double X(int n)=>n==0 ? 0 : n==cols ? 1 : (xs[n]-work.Left)/(double)width;
        double Y(int n)=>n==0 ? 0 : n==rows ? 1 : (ys[n]-work.Top)/(double)height;
        int weight=blocks.Sum(b=>Math.Max(1,b.Count));
        double scale=Math.Max(1,Math.Min(fillScreen ? double.MaxValue : 3,cols*rows/(double)weight));

        // Keep planning interactive on very fine grids. Cut points always land on
        // actual grid lines, while slot counts still use every row and column.
        static int[] Cuts(int size,int limit) => Enumerable.Range(0,Math.Min(size,limit)+1)
            .Select(i=>(int)Math.Round(i*(double)size/Math.Min(size,limit))).ToArray();
        var stops=Cuts(cols,40);
        var cuts=Cuts(rows,24);
        // Each state remembers the best way to place the first k blocks in n columns.
        // Grow one strip at a time, trying each horizontal cut inside that strip.
        Choice?[] Side(bool right)
        {
            var list=blocks.Where(b=>b.Right==right).OrderByDescending(b=>b.Count)
                .ThenBy(b=>b.Zone.Name,StringComparer.Ordinal).ToArray();
            int n=list.Length;
            var best=new Choice?[n+1,cols+1];
            best[0,0]=new(0,0,null);
            for (int start=0;start<n;start++)
            for (int used=0;used<cols;used++)
            {
                if (best[start,used] is not { } seed) continue;
                foreach (int stop in stops)
                {
                    if (stop<=used) continue;
                    int l=right ? cols-stop : used,r=right ? cols-used : stop;
                    if (X(r)-X(l)<.07999) continue;
                    var levels=new Choice?[rows+1];
                    levels[0]=seed;
                    for (int k=start;k<n && k-start<8;k++)
                    {
                        var block=list[k];
                        var next=new Choice?[rows+1];
                        bool more=false;
                        double target=scale*Math.Max(1,block.Count);
                        for (int top=0;top<rows;top++)
                        {
                            if (levels[top] is not { } prefix) continue;
                            foreach (int bottom in cuts)
                            {
                                if (bottom<=top || Y(bottom)-Y(top)<.11999) continue;
                                int capacity=Capacity(l,top,r,bottom);
                                int missing=prefix.Missing+Math.Max(0,block.Count-capacity);
                                double cells=(r-l)*(bottom-top);
                                double aspect=(r-l)*g.Spacing.X/(double)((bottom-top)*g.Spacing.Y);
                                double cost=prefix.Cost+(cells-target)*(cells-target)/target+
                                    .28*Math.Abs(Math.Log(aspect))+.4*(cells-capacity)+
                                    (capacity==0 && block.Count==0 ? 10 : 0);
                                var prior=next[bottom];
                                if (prior!=null && (prior.Missing<missing ||
                                    prior.Missing==missing && prior.Cost<=cost)) continue;
                                var rect=new Proportions(X(l),Y(top),X(r),Y(bottom));
                                next[bottom]=new(missing,cost,new(block,rect,prefix.Tail));
                                if (bottom<rows) more=true;
                            }
                        }
                        // Compact layouts may stop above the bottom edge. Penalize
                        // extra width so a small group needn't occupy a full column.
                        foreach (int bottom in cuts)
                        {
                            if (next[bottom] is not { } piece || (fillScreen && bottom!=rows)) continue;
                            double penalty=fillScreen ? 0 : (r-l)*.6+(rows-bottom)*(r-l)*.025;
                            var complete=piece with { Cost=piece.Cost+penalty };
                            if (complete.Beats(best[k+1,stop])) best[k+1,stop]=complete;
                        }
                        if (!more) break;
                        levels=next;
                    }
                }
            }
            return Enumerable.Range(0,cols+1).Select(x=>best[n,x]).ToArray();
        }

        var left=Side(false);
        var right=Side(true);
        Choice? winner=null;
        Piece? second=null;
        for (int a=0;a<=cols;a++)
        for (int b=0;b<=cols-a;b++)
        {
            if (left[a] is not { } first || right[b] is not { } last || (fillScreen && a+b!=cols)) continue;
            var pair=new Choice(first.Missing+last.Missing,first.Cost+last.Cost,first.Tail);
            if (pair.Beats(winner)) { winner=pair; second=last.Tail; }
        }
        if (winner==null) throw new ArgumentException("当前网格放不下这些分区。请减少类型，或选择保留现有分组。");
        var parts=new Dictionary<string,Proportions>();
        foreach (var tail in new[]{winner.Tail,second})
            for (var p=tail;p!=null;p=p.Previous) parts.Add(p.Item.Zone.Name,p.Area);
        var result=source with { Zones=[..zones.Select(z=>z with { Area=parts[z.Name] })] };
        var preview=result.Planner().Plan(frame);
        // Some protected positions may change when the user requests left-side
        // packing or moving outsiders. Display capacity against that final layout.
        reserved=preview.Rows.Where(r=>!movable.Contains(r.Icon.Id)).Select(r=>r.Target).ToArray();
        var loads=result.Zones.Select((z,i)=>new ZoneLoad(z.Name,blocks[i].Count,
            LayoutPlanner.Grid(g,frame,z.Area.Resolve(work)).Count(Free)));
        return new(result,[..loads],preview);
    }
}
