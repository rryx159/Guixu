# PowerShell 7. Build from installed SDK packs. Include no user data.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $out=Join-Path $root '归序 V1.0'
    $archive=Join-Path $root 'Guixu-v1.0.0-win-x64.zip'
    $exe=Join-Path $out '归序.exe'
    $guide=Join-Path $out '使用说明.txt'
    dotnet publish .\src\DesktopOrganizer.Windows\DesktopOrganizer.Windows.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:NuGetAudit=false --source "$root" -p:DebugType=none -p:DebugSymbols=false -o "$out" -m:1 --disable-build-servers --artifacts-path .\发布打包\out
    if ($LASTEXITCODE -ne 0) { throw '发布失败' }
    if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -ne '1.0.0.0') {throw '版本错误'}
    Copy-Item -LiteralPath .\使用说明.txt -Destination $guide
    Copy-Item -LiteralPath .\LICENSE,.\NOTICE.txt -Destination $out
    $files=@($exe,$guide,(Join-Path $out 'LICENSE'),(Join-Path $out 'NOTICE.txt'))
    Compress-Archive -LiteralPath $files -DestinationPath $archive -Force
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if ($zip.Entries.Count -ne $files.Length) {throw '压缩包内容异常'}
        foreach ($file in $files) {
            $stream=$zip.GetEntry([IO.Path]::GetFileName($file)).Open()
            try {
                if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $file).Hash) {throw '压缩包校验失败'}
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    Get-Item -LiteralPath $exe,$archive | Select-Object FullName,Length
    Get-FileHash -LiteralPath $archive | Format-List
} finally { Pop-Location }
