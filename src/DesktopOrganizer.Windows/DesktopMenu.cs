using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DesktopOrganizer.Windows;

internal static class DesktopMenu
{
    private const string Parent=@"Software\Classes\DesktopBackground\shell";
    private const string Verb="DesktopOrganizer.Arrange";
    private const string Owner="DesktopOrganizer.Menu.v1";
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint change,uint flags,nint first,nint second);

    private static string Command
    {
        get
        {
            var exe=Environment.ProcessPath;
            if (exe==null || !Path.IsPathFullyQualified(exe) ||
                !Path.GetFileName(exe).Equals("归序.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请从归序的发布目录运行。");
            return $"\"{exe}\" --arrange";
        }
    }

    internal static bool IsInstalled()
    {
        using var key=Registry.CurrentUser.OpenSubKey(Parent+"\\"+Verb);
        if (key==null) return false;
        if (key.GetValue("Owner") as string!=Owner)
            throw new InvalidOperationException("存在同名菜单，未改动它。");
        return true;
    }

    internal static void Set(bool install)
    {
        bool installed=IsInstalled();
        if (install)
        {
            string command=Command;
            using var key=Registry.CurrentUser.CreateSubKey(Parent+"\\"+Verb);
            if (!installed && (key.ValueCount!=0 || key.SubKeyCount!=0))
                throw new InvalidOperationException("已存在其他菜单。");
            key.SetValue("Owner",Owner);
            using var action=key.CreateSubKey("command");
            action.SetValue("",command,RegistryValueKind.String);
            key.SetValue("","整理");
            key.SetValue("Icon",$"\"{Environment.ProcessPath}\",0");
            if ((string?)action.GetValue("")!=command) throw new IOException("无法核对菜单命令。");
        }
        else if (installed)
        {
            // Remove only our own verb and its command. Never delete the parent shell key.
            using var parent=Registry.CurrentUser.OpenSubKey(Parent,true) ?? throw new IOException();
            using (var key=parent.OpenSubKey(Verb,true) ?? throw new IOException())
            {
                if ((string?)key.GetValue("Owner")!=Owner || key.GetSubKeyNames().Any(k=>k!="command"))
                    throw new InvalidOperationException("菜单已被其他程序更改。");
                key.DeleteSubKey("command",false);
            }
            parent.DeleteSubKey(Verb,false);
        }
        if (IsInstalled()!=install) throw new IOException("菜单状态未能更新。");
        SHChangeNotify(0x08000000,0,0,0); // SHCNE_ASSOCCHANGED
    }
}
