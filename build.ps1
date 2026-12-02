# Builds ChargeTray.exe with the C# compiler (Visual Studio Build Tools or .NET Framework).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$out  = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $out | Out-Null

# --- find a compiler (Roslyn preferred, it understands modern C#)
$csc = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio", "$env:ProgramFiles\Microsoft Visual Studio" `
        -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
       Where-Object { $_.FullName -match 'Roslyn' } | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { throw "Roslyn csc.exe not found. Install 'Visual Studio Build Tools' (C# workload)." }

# --- app icon (battery glyph on an accent tile), written as a PNG-based .ico
Add-Type -AssemblyName System.Drawing
$ico = Join-Path $out 'app.ico'
$sizes = 16, 24, 32, 48, 64, 256
$pngs = foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $sz, $sz
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $r = [single]($sz * 0.22); $d = 2 * $r; $w = [single]($sz - 1)
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, $d, $d, 180, 90); $p.AddArc($w - $d, 0, $d, $d, 270, 90)
    $p.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $p.AddArc(0, $w - $d, $d, $d, 90, 90); $p.CloseFigure()
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Point]::new(0, 0)), ([System.Drawing.Point]::new($sz, $sz)), ([System.Drawing.Color]::FromArgb(58, 200, 120)), ([System.Drawing.Color]::FromArgb(20, 140, 220))
    $g.FillPath($br, $p)
    $f = New-Object System.Drawing.Font 'Segoe Fluent Icons', ([single]($sz * 0.62)), ([System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString([string][char]0xEBB5, $f, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, ([single]($sz * 0.03)), $sz, $sz), $sf)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create($ico); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $b = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Close()

# --- compile
$fw = [System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Management.dll', 'System.Runtime.Serialization.dll', 'System.Xml.dll', 'System.Web.Extensions.dll' |
        ForEach-Object { "/r:" + (Join-Path $fw $_) }
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
# device icons: Material Icons by Google (Apache 2.0, see res\MaterialIcons-LICENSE.txt), embedded in the exe
$res = "/resource:$root\res\MaterialIcons-Regular.ttf,ChargeTray.MaterialIcons.ttf"
& $csc /nologo /target:winexe /optimize+ /langversion:latest /platform:anycpu "/out:$out\ChargeTray.exe" "/win32icon:$ico" "/win32manifest:$root\app.manifest" $res @refs @src
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "OK -> $out\ChargeTray.exe"
