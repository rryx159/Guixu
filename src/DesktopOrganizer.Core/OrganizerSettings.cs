using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOrganizer.Core;

public enum Split { Columns, Rows, Four }
public enum SortMode { ByType, ByColor }

public sealed record OrganizerSettings(ImmutableArray<Zone> Zones, ImmutableArray<string> Excluded)
{
    public bool AnimateMoves { get; init; } = true;
    public bool CompactLeft { get; init; } = true;
    public bool MoveOutsiders { get; init; }
    public SortMode Mode { get; init; } = SortMode.ByType;
    public ImmutableArray<FileCategory> ColorTypes { get; init; } = [.. Enum.GetValues<FileCategory>()];
    public static OrganizerSettings Preset(Split split)
    {
        static Zone Make(string name, Proportions rect, params FileCategory[] types) =>
            new(name, rect, [.. types], false, []);
        return new(split switch
        {
            Split.Columns => [Make("文档区",new(0,0,.5,1),FileCategory.Document), Make("文件夹区",new(.5,0,1,1),FileCategory.Folder)],
            Split.Rows => [Make("文档区",new(0,0,1,.5),FileCategory.Document), Make("文件夹区",new(0,.5,1,1),FileCategory.Folder)],
            Split.Four => [Make("文档区",new(0,0,.5,.5),FileCategory.Document),
                Make("图片区",new(.5,0,1,.5),FileCategory.Image),
                Make("快捷方式区",new(0,.5,.5,1),FileCategory.Shortcut), Make("文件夹区",new(.5,.5,1,1),FileCategory.Folder)],
            _ => throw new ArgumentOutOfRangeException(nameof(split))
        }, []);
    }

    public LayoutPlanner Planner()
    {
        if (!Enum.IsDefined(Mode) || ColorTypes.IsDefault || ColorTypes.Any(t => !Enum.IsDefined(t)) ||
            Zones.IsDefaultOrEmpty || Excluded.IsDefault || Zones.Any(z => z is null ||
            z.Categories.IsDefault || z.Extensions.IsDefault || string.IsNullOrWhiteSpace(z.Name) ||
            z.Name.Trim() != z.Name || z.Name.Length > 20 ||
            z.Categories.Any(c => !Enum.IsDefined(c))))
            throw new ArgumentException("请检查分区名称和勾选的类型。");
        for (int i = 0; i < Zones.Length; ++i)
            if (!Fits(Zones[i].Area,i)) throw new ArgumentException("分区太小、超出桌面或与其他分区重叠。");
        var rules = Excluded.Aggregate(FileClassifier.Default,(rules,ext) => rules.Without(ext));
        return new LayoutPlanner(Zones,rules,MoveOutsiders,CompactLeft);
    }

    public bool Fits(Proportions p, int ignore = -1) =>
        p.Left >= 0 && p.Top >= 0 && p.Right <= 1 && p.Bottom <= 1 &&
        p.Right-p.Left >= .07999 && p.Bottom-p.Top >= .11999 &&
        !Zones.Where((_,i) => i != ignore).Any(z => Overlaps(z.Area,p));

    public static bool Overlaps(Proportions a, Proportions b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    public OrganizerSettings SetArea(int i, Proportions p)
    {
        if (!Fits(p,i)) throw new ArgumentException("分区不能重叠或超出主屏。");
        return this with { Zones = Zones.SetItem(i,Zones[i] with { Area = p }) };
    }

    public OrganizerSettings Add(Proportions p)
    {
        // Cut a rectangle from a single existing zone when there is no blank
        // area. Keep the largest usable remainder for its original rules.
        if (!Fits(p))
        {
            int parent = Array.FindIndex(Zones.ToArray(),z => z.Area.Left <= p.Left && z.Area.Top <= p.Top &&
                z.Area.Right >= p.Right && z.Area.Bottom >= p.Bottom);
            if (parent >= 0 && Fits(p,parent))
            {
                var r = Zones[parent].Area;
                var options = new[] {r with { Right=p.Left },r with { Left=p.Right },
                    r with { Bottom=p.Top },r with { Top=p.Bottom }};
                var kept = options.Where(q => Fits(q,parent))
                    .OrderByDescending(q => (q.Right-q.Left)*(q.Bottom-q.Top)).FirstOrDefault();
                if (kept != default) return SetArea(parent,kept).Add(p);
            }
        }
        if (!Fits(p)) throw new ArgumentException("请在空白处画一个更大的分区，避免重叠。");
        int n = 1;
        while (Zones.Any(z => z.Name == $"分区 {n}")) ++n;
        return this with { Zones = Zones.Add(new($"分区 {n}",p,[],false,[])) };
    }

    public OrganizerSettings Remove(int index)
    {
        if (Zones.Length == 1) throw new ArgumentException("请保留至少一个分区。");
        return this with { Zones = Zones.RemoveAt(index) };
    }

    public OrganizerSettings SetFallback(int index, bool enabled) =>
        this with { Zones = [..Zones.Select((z,i) => z with { IsFallback = enabled && i == index })] };

    public OrganizerSettings Assign(int index, FileCategory type, bool enabled)
    {
        return this with { Zones = [.. Zones.Select((z,i) => z with {
            Categories = enabled && i == index ? [.. z.Categories.Remove(type).Append(type).Order()] :
                enabled || i == index ? z.Categories.Remove(type) : z.Categories })] };
    }

    private IEnumerable<string> Defaults(int index) =>
        Zones[index].Categories.SelectMany(FileClassifier.Default.Extensions);

    public IEnumerable<string> Suffixes(int index)
    {
        var explicitRules = Zones.SelectMany(z => z.Extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Zones[index].Extensions.Concat(Defaults(index)
            .Where(ext => !explicitRules.Contains(ext) && !Excluded.Contains(ext))).Distinct();
    }

    // Explicit suffixes route selected types. An excluded suffix loses its inherited assignment.
    public OrganizerSettings Suffix(int index, string value, bool add)
    {
        var ext = FileClassifier.Normalize(value);
        var inherited = Defaults(index).Contains(ext);
        var blocked = Excluded.Remove(ext);
        if (!add && inherited) blocked = blocked.Add(ext);
        return this with {
            Excluded = blocked,
            Zones = [.. Zones.Select((z,i) => z with {
                Extensions = add && i == index && !inherited
                    ? z.Extensions.Remove(ext).Insert(0,ext) : z.Extensions.Remove(ext) })]
        };
    }
}

public sealed class SettingsStore(string directory)
{
    private readonly string path = Path.Combine(directory,"settings-v3.json");
    public ColorChoices Choices { get; } = new(directory);
    public LayoutLibrary Library { get; } = new(directory);
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter<FileCategory>(),new JsonStringEnumConverter<SortMode>() }
    };
    public static string Encode(OrganizerSettings settings) => JsonSerializer.Serialize(settings, Json);

    public OrganizerSettings Load() => LoadSaved() ?? OrganizerSettings.Preset(Split.Columns);

    // A background command must never silently arrange using a new editor's defaults.
    public OrganizerSettings? LoadSaved()
    {
        try
        {
            if (File.Exists(path)) return Decode(File.ReadAllText(path));
            var v2 = Path.Combine(directory,"settings-v2.json");
            bool hasMode = File.Exists(v2);
            var old = Decode(File.ReadAllText(hasMode ? v2 : Path.Combine(directory,"settings-v1.json")));
            // The old mandatory fallback never represented consent to collect all types.
            var migrated = old with {
                Zones = [..old.Zones.Select(z => z with { IsFallback=false })],
                MoveOutsiders=false,
                ColorTypes=hasMode ? old.ColorTypes : [..old.Zones.SelectMany(z=>z.Categories).Distinct().Order()]
            };
            migrated.Planner();
            return migrated;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return null; }
    }

    private static OrganizerSettings Decode(string text)
    {
        var value = JsonSerializer.Deserialize<OrganizerSettings>(text,Json)
            ?? throw new InvalidDataException("没有可用的设置。");
        value.Planner();
        return value;
    }

    public void Save(OrganizerSettings value)
    {
        value.Planner();
        var text = Encode(value);
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory,$"settings-{Guid.NewGuid():N}.tmp");
        using (var file = new FileStream(temp, FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            file.Write(System.Text.Encoding.UTF8.GetBytes(text));
            file.Flush(true);
        }
        if (Encode(Decode(File.ReadAllText(temp))) != text)
            throw new IOException("未能完整保存设置。");
        File.Move(temp,path,true);
    }
}
