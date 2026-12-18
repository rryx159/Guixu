using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopOrganizer.Core;
using Microsoft.Win32;

namespace DesktopOrganizer.Windows;

internal interface IIconReader { IconScene ReadImages(); }
internal sealed record IconPicture(BitmapSource? Image, IconTone? Detected);
internal sealed record IconScene(DesktopFrame Frame, IReadOnlyDictionary<string,IconPicture> Pictures,
    nint DesktopHost=0, int IconPixels=0);

internal sealed class ShellImages(int size)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        internal nint Icon;
        internal int Index;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=80)] internal string Type;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ImageFactory
    {
        [PreserveSig] int GetImage(Point32 requested, uint flags, out nint bitmap);
    }

    [ComImport,Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ImageList
    {
        void Add(); void ReplaceIcon(); void SetOverlayImage(); void Replace();
        void AddMasked(); void Draw(); void Remove();
        [PreserveSig] int GetIcon(int index,uint flags,out nint icon);
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nuint SHGetFileInfoW(nint item,uint attrs,out FileInfo info,uint cb,uint flags);
    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern int SHGetImageList(int size,ref Guid iid,out ImageList list);
    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern int SHCreateItemFromIDList(nint item,ref Guid iid,out ImageFactory factory);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint bitmap);

    private readonly bool thumbnails = Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","IconsOnly",0) is not 1;

    private BitmapSource? FromFactory(nint item,uint flags)
    {
        var iid=typeof(ImageFactory).GUID;
        if (SHCreateItemFromIDList(item,ref iid,out var source)<0) return null;
        nint handle=0;
        try
        {
            if (source.GetImage(new Point32 { X=size,Y=size },flags,out handle)<0 || handle==0) return null;
            return Imaging.CreateBitmapSourceFromHBitmap(handle,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            if (handle!=0) DeleteObject(handle);
            Marshal.ReleaseComObject(source);
        }
    }

    private BitmapSource? BaseIcon(nint item)
    {
        const uint Pidl=8, SysIconIndex=0x4000;
        if (SHGetFileInfoW(item,0,out var info,(uint)Marshal.SizeOf<FileInfo>(),Pidl|SysIconIndex)==0)
            return null;
        Guid iid=typeof(ImageList).GUID;
        // Ask the system image list for the per-item base layer, with no overlay mask.
        int imageList = size<=24 ? 1 : size<=48 ? 0 : size<=96 ? 2 : 4;
        if (SHGetImageList(imageList,ref iid,out var images)<0) return null;
        nint icon=0;
        try
        {
            if (images.GetIcon(info.Index & 0x00ffffff,1,out icon)<0 || icon==0) return null;
            return Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            if (icon!=0) DestroyIcon(icon);
            Marshal.ReleaseComObject(images);
        }
    }

    internal IconPicture Read(nint item,DesktopIcon icon)
    {
        try
        {
            const uint ThumbnailOnly=8, InCacheOnly=16, IconOnly=4;
            bool link=FileClassifier.Default.Classify(icon)==FileCategory.Shortcut;
            BitmapSource? image=null;
            if (thumbnails && !link && size>=32 && icon.Kind is IconKind.File or IconKind.Folder)
                image=FromFactory(item,ThumbnailOnly|InCacheOnly);
            image ??= BaseIcon(item) ?? FromFactory(item,IconOnly);
            if (image == null) return new(null,null);
            var converted = new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
            converted.Freeze();
            if (icon.IsProtected) return new(converted,null);
            int w=converted.PixelWidth,h=converted.PixelHeight;
            var pixels=new byte[checked(w*h*4)];
            converted.CopyPixels(pixels,w*4,0);
            return new(converted,ColorAnalysis.Dominant(pixels,w,h,link));
        }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException
            or NotSupportedException or System.IO.IOException or System.ComponentModel.Win32Exception)
        { return new(null,null); }
    }
}
