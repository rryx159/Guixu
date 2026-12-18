using System.Text;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

internal sealed record PreviewLine(int Number, string Name, string Category, string Source, string Zone,
    string From, string To, string Action, string Stage);

internal sealed class PreviewReport
{
    private string Title { get; init; } = "";
    public required string Counts { get; init; }
    public required string Metrics { get; init; }
    public required string Note { get; init; }
    public required PreviewLine[] Lines { get; init; }
    public required string[] Warnings { get; init; }

    // This entry point deliberately takes only a reader. Never create or read an undo store.
    public static PreviewReport Read(IDesktopReader reader, OrganizerSettings? settings = null,
        IReadOnlyDictionary<string,IconTone>? choices = null)
    {
        var colors = settings?.Mode == SortMode.ByColor;
        var scene = colors ? ((IIconReader)reader).ReadImages() : null;
        var frame = scene?.Frame ?? reader.Read();
        var g = frame.Geometry;
        var zones = settings?.Zones ?? Zone.DocumentsLeft;
        var planner = settings?.Planner() ?? new LayoutPlanner(zones);
        var detected = scene?.Pictures.ToDictionary(x=>x.Key,x=>x.Value.Detected);
        LayoutPlan MakePlan(DesktopFrame input) => colors
            ? ColorPlanner.Plan(input,settings!,detected!,choices ?? new Dictionary<string,IconTone>())
            : planner.Plan(input);
        var plan = MakePlan(frame);
        var second = MakePlan(plan.Simulate(frame));
        int next = second.Moves.Count();
        var order = plan.Steps.SelectMany((batch,index) => batch.Select(r => (r.Icon.Id, index)))
            .ToDictionary(pair => pair.Id, pair => pair.index + 1);
        var rows = plan.Rows;
        var assigned = rows.Where(r => r.Status is Placement.CrossZone or Placement.MoveOutside or Placement.Reorder or Placement.InPlace).ToArray();
        var names = colors ? ColorPlanner.Names : zones.Select(z=>z.Name).Concat(rows.Any(r=>r.Status==Placement.MoveOutside) ? ["分区外空位"] : Array.Empty<string>());
        var counts = string.Join("    ·    ",names.Select(name =>
            $"{name.Replace(" · ","")} {assigned.Count(r => r.Zone == name)}"));
        int compacted=rows.Count(r=>r.Status==Placement.CompactLeft);
        if (compacted>0) counts+=$"    ·    左侧补位 {compacted}";
        int shared = rows.Count(r => r.Icon.FromPublicDesktop && r.Category == FileCategory.Shortcut);
        var area = g.WorkArea;
        var warnings = plan.Warnings.ToList();
        if (next != 0) warnings.Add("连续预演不一致，请勿执行整理。");
        return new()
        {
            Title = colors ? "桌面整理预演 · 按颜色" : settings == null ? "桌面整理预演 · 左文档，右其他" : "桌面整理预演 · 当前分区",
            Counts = $"{counts}    ·    保留原位 {rows.Length-assigned.Length-compacted}    ·    预计移动 {order.Count} / {rows.Length}",
            Metrics = $"主屏工作区 {area.Right-area.Left} × {area.Bottom-area.Top} px    ·    缩放 {g.Dpi*100/96}%    ·    " +
                $"网格间距 {g.Spacing.X} × {g.Spacing.Y} px    ·    公共桌面快捷方式 {shared} 个",
            Note = colors ? $"各区仅在原有位置按{string.Join("、",ColorPlanner.Names)}排列，同色按类型和名称排序。模拟再次整理需移动 {next} 个。" :
                $"跨区 {rows.Count(r => r.Status == Placement.CrossZone)} 个，区内排序 {rows.Count(r => r.Status == Placement.Reorder)} 个。先腾出目标位置，同一步的图标同时交换。模拟再次整理需移动 {next} 个。",
            Warnings = [.. warnings],
            Lines = rows.Select((r,index) => new PreviewLine(index+1,
                string.IsNullOrEmpty(r.Icon.Name) ? $"未命名项 {index+1}" : r.Icon.Name,
                TypeName(r), r.Icon.Kind == IconKind.System ? "系统" : r.Icon.FromPublicDesktop ? "公共桌面" : "当前用户",
                r.Region.Length>0 ? $"{r.Region} · {r.Zone}组" : r.Zone, Point(r.Icon.Position), Point(r.Target), ActionName(r),
                r.Moves ? order[r.Icon.Id].ToString() : "—")).ToArray()
        };
    }

    private static string Point(Pixel p) => $"({p.X}, {p.Y})";
    private static string TypeName(PlanRow row) => row.Icon.Kind switch
    {
        IconKind.System => "系统图标",
        IconKind.Unverified => "身份待确认",
        _ => row.Category switch
        {
            FileCategory.Document => "文档", FileCategory.Image => "图片",
            FileCategory.Video => "视频", FileCategory.Audio => "音频",
            FileCategory.Archive => "压缩包", FileCategory.Shortcut => "快捷方式",
            FileCategory.Folder => "文件夹", _ => "其他"
        }
    };

    private static string ActionName(PlanRow row) => (row.Overflow ? "溢出 · " : "") + (row.Status switch
    {
        Placement.CompactLeft => "左侧补位", Placement.MoveOutside => "移到分区外", Placement.CrossZone => "跨区归位", Placement.Reorder => "区内排序",
        Placement.InPlace => "已在目标位", Placement.System => "系统保护", Placement.Pinned => "手动固定",
        Placement.Secondary => "副屏保护", Placement.Full => "容量不足", Placement.Excluded => "未勾选", _ => "身份待确认"
    });

    public string Markdown()
    {
        static string Safe(string s) => System.Net.WebUtility.HtmlEncode(s)
            .Replace("|","&#124;").Replace("*","&#42;").Replace("_","&#95;")
            .Replace("[","&#91;").Replace("]","&#93;").Replace("\r"," ").Replace("\n"," ");
        var output = new StringBuilder();
        output.AppendLine("# " + Title).AppendLine()
            .AppendLine($"仅预演，未移动图标。生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}。").AppendLine()
            .AppendLine($"**{Counts}**").AppendLine()
            .AppendLine(Metrics).AppendLine().AppendLine(Note).AppendLine();
        foreach (var warning in Warnings) output.AppendLine("> " + warning).AppendLine();
        output.AppendLine("按分区排列顺序列出，右侧分区从右向左换列。坐标为屏幕物理像素。名称包含真实后缀。")
            .AppendLine().AppendLine("| 序号 | 图标名称 | 类型 | 来源 | 目标区域 | 当前位置 | 目标位置 | 处理方式 | 移动顺序 |")
            .AppendLine("|---:|---|---|---|---|---|---|---|---:|");
        foreach (var line in Lines)
            output.AppendLine($"| {line.Number} | {Safe(line.Name)} | {line.Category} | {line.Source} | {Safe(line.Zone)} | {line.From} | {line.To} | {line.Action} | {line.Stage} |");
        return output.ToString();
    }
}
