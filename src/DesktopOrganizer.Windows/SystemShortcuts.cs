using System.IO;
using System.Runtime.InteropServices;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

// Read only the desktop item's metadata. Do not launch, resolve, repair or save a link.
internal static class SystemShortcuts
{
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    [ComImport,Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler(); void GetParent(); void GetDisplayName(); void GetAttributes(); void Compare();
        void GetPropertyStore(); void GetPropertyStoreWithCreateObject(); void GetPropertyStoreForKeys();
        void GetPropertyDescriptionList(); void Update(); void GetProperty(); void GetCLSID();
        void GetFileTime(); void GetInt32();
        [PreserveSig] int GetString(in PropertyKey key,[MarshalAs(UnmanagedType.LPWStr)] out string? value);
    }

    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern int SHCreateItemFromIDList(nint item,ref Guid iid,out IShellItem2 shellItem);
    [DllImport("propsys.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int PSGetPropertyKeyFromName(string name,out PropertyKey key);
    private static PropertyKey Key(string name) =>
        PSGetPropertyKeyFromName(name,out var key)>=0 ? key : default;

    private static readonly PropertyKey Target=Key("System.Link.TargetParsingPath");
    private static readonly PropertyKey Url=Key("System.Link.TargetUrl");
    private static readonly PropertyKey AppId=Key("System.AppUserModel.ID");

    internal static IconKind Read(nint pidl)
    {
        var iid=typeof(IShellItem2).GUID;
        if (SHCreateItemFromIDList(pidl,ref iid,out var item)<0) return IconKind.Unverified;
        try
        {
            string Get(PropertyKey key) =>
                key.Format!=Guid.Empty && item.GetString(in key,out var value)>=0 ? value ?? "" : "";
            var target=Get(Target);
            if (string.IsNullOrWhiteSpace(target)) target=Get(Url);
            return Classify(target,Get(AppId));
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static readonly string Windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string[] Programs=[Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
    private static readonly HashSet<string> Packages=new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.WindowsStore","Microsoft.WindowsCalculator","Microsoft.WindowsNotepad",
        "Microsoft.Windows.Photos","Microsoft.WindowsCamera","Microsoft.WindowsAlarms",
        "Microsoft.WindowsSoundRecorder","Microsoft.WindowsTerminal","Microsoft.Paint","Microsoft.MSPaint",
        "Microsoft.ScreenSketch","Microsoft.SecHealthUI","Microsoft.WindowsFeedbackHub",
        "Microsoft.ZuneMusic","Microsoft.ZuneVideo","Microsoft.MicrosoftStickyNotes","Microsoft.MicrosoftEdge",
        "Microsoft.GetHelp","Microsoft.Getstarted","Microsoft.WindowsMaps","Microsoft.WindowsScan",
        "Microsoft.WindowsVoiceRecorder","Microsoft.YourPhone","Microsoft.Windows.DevHome",
        "Microsoft.DesktopAppInstaller","Microsoft.BingWeather","MicrosoftCorporationII.QuickAssist",
        "windows.immersivecontrolpanel","MicrosoftWindows.Client.WebExperience"
    };
    private static readonly HashSet<string> Schemes=new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-settings","ms-windows-store","ms-photos","ms-screenclip","ms-screensketch","ms-clock",
        "ms-calculator","calculator","ms-paint","ms-camera","microsoft.windows.camera","ms-windows-camera",
        "microsoft-edge","windowsdefender","ms-windows-defender","ms-windows-feedback","ms-contact-support",
        "ms-windows-maps","ms-windows-search","ms-get-started","ms-windows-terminal","ms-windows-update"
    };

    private static bool BuiltInId(string value)
    {
        if (value.Equals("MSEdge",StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("Microsoft.Windows.",StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("Windows.System.",StringComparison.OrdinalIgnoreCase)) return true;
        int separator=value.IndexOfAny(['_', '!']);
        return Packages.Contains(separator<0 ? value : value[..separator]);
    }

    internal static IconKind Classify(string target,string appId)
    {
        const StringComparison ignore=StringComparison.OrdinalIgnoreCase;
        target=target.Trim().Trim('"');
        if (BuiltInId(appId) || BuiltInId(target)) return IconKind.System;
        if (target.Length==0)
            return string.IsNullOrWhiteSpace(appId) ? IconKind.Unverified : IconKind.File;
        // AppsFolder also contains third-party packaged programs.
        foreach (var prefix in new[]{@"shell:AppsFolder\",@"::{4234D49B-0245-4DF3-B780-3893943456E1}\"})
            if (target.StartsWith(prefix,ignore))
                return BuiltInId(target[prefix.Length..]) ? IconKind.System : IconKind.File;
        if (target.StartsWith("::",ignore) || target.StartsWith("shell:",ignore)) return IconKind.System;
        int colon=target.IndexOf(':');
        if (colon>1 && Schemes.Contains(target[..colon])) return IconKind.System;
        if (target.StartsWith("file:",ignore) && Uri.TryCreate(target,UriKind.Absolute,out var uri) && uri.IsFile)
            target=uri.LocalPath;
        if (target.StartsWith(@"%SystemRoot%\",ignore) || target.StartsWith(@"%windir%\",ignore))
            target=Windows+target[target.IndexOf('\\')..];
        if (!Path.IsPathFullyQualified(target)) return IconKind.File;
        var path=Path.GetFullPath(target);
        if (Windows.Length!=0 && path.StartsWith(Windows+"\\",ignore) &&
            Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".msc" or ".cpl" or ".com")
            return IconKind.System;
        foreach (var root in Programs)
        {
            if (root.Length==0 || !path.StartsWith(root+"\\",ignore)) continue;
            string relative=path[(root.Length+1)..];
            if (relative.Equals(@"Microsoft\Edge\Application\msedge.exe",ignore) ||
                relative.Equals(@"Microsoft\Edge\Application\msedge_proxy.exe",ignore) ||
                relative.StartsWith(@"WindowsApps\",ignore) && BuiltInId(relative[@"WindowsApps\".Length..]))
                return IconKind.System;
        }
        return IconKind.File;
    }
}
