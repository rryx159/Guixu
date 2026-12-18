using System.Security.Cryptography;
using System.Text;

namespace DesktopOrganizer.Core;

public static class IconIdentity
{
    public static bool IsFilesystemPath(string path) =>
        !path.StartsWith("::", StringComparison.Ordinal) && Path.IsPathFullyQualified(path);

    public static string Anonymous(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));

    // Composite key separates hard links and treats rename/replacement as a new entry.
    public static string File(string path, uint volume, ulong fileIndex, ulong created) =>
        Anonymous($"{path}\0{volume:X8}{fileIndex:X16}{created:X16}");
}
