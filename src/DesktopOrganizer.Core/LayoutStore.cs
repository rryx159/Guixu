using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOrganizer.Core;

public sealed record LayoutBackup(DateTimeOffset Created, DesktopFrame Before,
    ImmutableDictionary<string, Pixel> Targets);

public sealed record LayoutState(LayoutBackup? Last = null, LayoutBackup? Pending = null, bool Undoing = false)
{
    // Older journals have only Last. Pending never consumes an undo slot.
    public ImmutableArray<LayoutBackup> Earlier { get; init; } = [];
    [JsonIgnore] public int UndoCount => Earlier.Length+(Last==null ? 0 : 1);
    internal LayoutState Push(LayoutBackup entry) => new(entry) {
        Earlier=Last==null ? [] : [Last,..Earlier.Take(3)]
    };
    internal LayoutState Pop() => Pending!=null ? this with { Pending=null } :
        Earlier.IsEmpty ? new() : new(Earlier[0]) { Earlier=Earlier.RemoveAt(0) };

    [JsonIgnore] public LayoutBackup? Restorable => Pending ?? Last;
    [JsonIgnore] public bool Interrupted => Pending != null || Undoing;
}

public interface ILayoutStore
{
    IDisposable Lock();
    LayoutState Load();
    void Save(LayoutState state);
}

// One atomic publication keeps the last successful action and the recovery journal
// consistent even if the process dies between Explorer calls.
public sealed class LayoutStore(string directory) : ILayoutStore
{
    private readonly string path = Path.Combine(directory, "layout-v1.json");

    public IDisposable Lock()
    {
        Directory.CreateDirectory(directory);
        try { return new FileStream(Path.Combine(directory, "layout.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new IOException("无法锁定布局，可能有另一个操作正在进行。", e); }
    }

    public LayoutState Load()
    {
        return CheckedFile.Read(path,new LayoutState(),Validate);
    }

    private static void Validate(LayoutState state)
    {
        if (state.Earlier.IsDefault || state.Earlier.Length>4 || state.Earlier.Any(e=>e==null) ||
            (state.Last==null && !state.Earlier.IsEmpty) || state.Undoing && (state.Last == null || state.Pending != null))
            throw new InvalidDataException("备份状态无效。");
        foreach (var entry in state.Earlier.Append(state.Last).Append(state.Pending))
        {
            if (entry == null) continue;
            if (entry.Before?.Geometry == null || entry.Before.Icons.IsDefault || entry.Targets is not { Count: > 0 })
                throw new InvalidDataException("布局备份不完整。");
            var available=entry.Before.Icons.Where(i=>i.IsMovable(entry.Before.Geometry))
                .CountBy(i=>i.Id).ToDictionary();
            if (entry.Targets.Keys.Any(id=>available.GetValueOrDefault(id)!=1))
                throw new InvalidDataException("布局备份不完整。");
        }
    }

    public void Save(LayoutState state) => CheckedFile.Write(path,state,Validate);
}

internal static class CheckedFile
{
    private sealed record Envelope(int Version, string Hash, JsonElement Data);
    internal static T Read<T>(string path,T empty,Action<T> validate)
    {
        try { return Decode<T>(File.ReadAllBytes(path),validate); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return empty; }
    }
    private static T Decode<T>(byte[] bytes,Action<T> validate)
    {
        var envelope=JsonSerializer.Deserialize<Envelope>(bytes);
        if (envelope is not { Version: 1 } ||
            envelope.Hash != Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(envelope.Data))))
            throw new InvalidDataException("记录校验失败，已停止操作并保留原文件。");
        var value=envelope.Data.Deserialize<T>() ?? throw new InvalidDataException("记录为空。");
        validate(value);
        return value;
    }
    internal static void Write<T>(string path,T state,Action<T> validate)
    {
        validate(state);
        var data = JsonSerializer.SerializeToElement(state);
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, hash, data));
        string temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        var readback = File.ReadAllBytes(temp);
        if (!bytes.AsSpan().SequenceEqual(readback)) throw new IOException("备份写入校验失败。");
        Decode(readback,validate);
        File.Move(temp, path, overwrite: true);
    }
}
