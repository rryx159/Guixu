# Render the application mark at each native icon size using WPF.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
function New-GuixuIconFrame([int]$pixels) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $ctx = $visual.RenderOpen()
    $ctx.PushTransform([Windows.Media.ScaleTransform]::new($pixels/64.0,$pixels/64.0))
    $blue = [Windows.Media.LinearGradientBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#4883FF'),[Windows.Media.ColorConverter]::ConvertFromString('#253CCE'),65.0)
    $mint = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#6EFFE1'))
    $white = [Windows.Media.Brushes]::White
    $ctx.DrawRoundedRectangle($blue,$null,[Windows.Rect]::new(1,1,62,62),15,15)
    $ctx.DrawRoundedRectangle($white,$null,[Windows.Rect]::new(12,12,16,24),4,4)
    $ctx.DrawRoundedRectangle($white,$null,[Windows.Rect]::new(12,40,16,12),4,4)
    $ctx.DrawRoundedRectangle($white,$null,[Windows.Rect]::new(32,12,20,13),4,4)
    $pen = [Windows.Media.Pen]::new($mint,6.5)
    $pen.StartLineCap=$pen.EndLineCap=[Windows.Media.PenLineCap]::Round
    $pen.LineJoin=[Windows.Media.PenLineJoin]::Round
    $ctx.DrawGeometry($null,$pen,[Windows.Media.Geometry]::Parse('M34,42 L40,48 L53,33'))
    $ctx.Pop()
    $ctx.Close()
    $bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new($pixels,$pixels,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms=[IO.MemoryStream]::new()
    $png.Save($ms)
    return ,$ms.ToArray()
}
$sizes=16,20,24,32,40,48,64,96,128,256
$frames=foreach ($size in $sizes) {New-GuixuIconFrame $size}
$out=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($out)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Length)
$offset=6+16*$sizes.Length
for ($i=0;$i -lt $sizes.Length;$i++) {
    $size=[byte]($sizes[$i]%256)
    $writer.Write([byte[]]@($size,$size,0,0))
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([int]$frames[$i].Length)
    $writer.Write([int]$offset)
    $offset+=$frames[$i].Length
}
foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
$writer.Flush()
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\src\DesktopOrganizer.Windows\Guixu.ico'),$out.ToArray())
$writer.Dispose()
