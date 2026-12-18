using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace DesktopOrganizer.Core;

public readonly record struct Pixel(int X, int Y)
{
    public static Pixel operator +(Pixel a, Pixel b) => new(a.X + b.X, a.Y + b.Y);
    public static Pixel operator -(Pixel a, Pixel b) => new(a.X - b.X, a.Y - b.Y);
}

public readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
{
    public bool Contains(Pixel p) =>
        p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
}

public sealed record DesktopGeometry(
    Bounds Primary, Bounds WorkArea, Pixel ViewOrigin, Pixel Spacing,
    uint Dpi, bool AutoArrange, bool AlignToGrid)
{
    public bool SameSlot(Pixel a,Pixel b) =>
        Math.Abs((long)a.X-b.X)<Spacing.X && Math.Abs((long)a.Y-b.Y)<Spacing.Y;

    public Pixel ToScreen(Pixel view) => view + ViewOrigin;
    public Pixel ToView(Pixel screen) => screen - ViewOrigin;
}

public enum IconKind { File, Folder, System, Unverified }

// Coordinates are physical screen pixels, including negative virtual screen coordinates.
public sealed record DesktopIcon(string Id, Pixel Position, IconKind Kind, string Extension = "",
    bool IsRegularFile = false)
{
    // Presentation metadata stays in memory. Do not put names in the undo journal.
    [JsonIgnore] public string Name { get; init; } = "";
    [JsonIgnore] public bool FromPublicDesktop { get; init; }
    [JsonIgnore] public bool IsPinned { get; init; }
    [JsonIgnore] public bool IsProtected => IsPinned || Kind==IconKind.System;

    public bool IsMovable(DesktopGeometry geometry) =>
        !IsPinned && (Kind is IconKind.File or IconKind.Folder) && geometry.Primary.Contains(Position);
}

public sealed record DesktopFrame(DesktopGeometry Geometry, ImmutableArray<DesktopIcon> Icons,
    int SkippedDuringRead = 0)
{
    [JsonIgnore]
    public IEnumerable<DesktopIcon> PrimaryIcons => Icons.Where(i => Geometry.Primary.Contains(i.Position));
}

public interface IDesktopReader
{
    DesktopFrame Read();
}
