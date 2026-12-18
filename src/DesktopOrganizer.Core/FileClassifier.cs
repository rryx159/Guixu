using System.Collections.Immutable;

namespace DesktopOrganizer.Core;

public enum FileCategory { Document, Image, Video, Audio, Archive, Shortcut, Folder, Other }

public sealed class FileClassifier
{
    private readonly ImmutableDictionary<string, FileCategory> rules;
    private FileClassifier(ImmutableDictionary<string, FileCategory> rules) => this.rules = rules;

    public static FileClassifier Default { get; } = CreateDefault();

    private static FileClassifier CreateDefault()
    {
        var map = ImmutableDictionary.CreateBuilder<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory category, string extensions)
        {
            foreach (var ext in extensions.Split(' ')) map.Add("." + ext, category);
        }
        Add(FileCategory.Document, "txt md markdown log rtf doc docx docm dot dotx pdf xls xlsx xlsm csv tsv ppt pptx pptm odt ods odp wps et dps epub");
        Add(FileCategory.Image, "jpg jpeg jfif png webp bmp gif avif heic heif tif tiff svg ico psd raw");
        Add(FileCategory.Video, "mp4 mkv mov avi wmv m4v webm flv mpeg mpg ts 3gp rmvb");
        Add(FileCategory.Audio, "mp3 wav flac m4a ogg opus wma aac ape mid aiff");
        Add(FileCategory.Archive, "zip rar 7z tar gz tgz bz2 xz zst cab");
        Add(FileCategory.Shortcut, "lnk url website appref-ms");
        return new(map.ToImmutable());
    }

    public static string Normalize(string extension)
    {
        var value = extension.Trim().TrimStart('.').ToLowerInvariant();
        if (value.Length == 0 || value.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_' or '+')))
            throw new ArgumentException("请输入一个有效的文件后缀。");
        return "." + value;
    }

    public FileClassifier With(string extension, FileCategory category) =>
        category == FileCategory.Folder ? throw new ArgumentException("文件夹由属性识别。")
        : new(rules.SetItem(Normalize(extension), category));

    public FileClassifier Without(string extension) => new(rules.Remove(Normalize(extension)));
    public IEnumerable<string> Extensions(FileCategory category) =>
        rules.Where(r => r.Value == category).Select(r => r.Key).Order(StringComparer.Ordinal);

    public FileCategory Classify(DesktopIcon icon) => icon.Kind switch
    {
        IconKind.Folder => FileCategory.Folder,
        IconKind.File => rules.GetValueOrDefault(icon.Extension, FileCategory.Other),
        _ => FileCategory.Other
    };
}
