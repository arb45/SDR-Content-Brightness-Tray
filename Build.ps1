# Compile SDR Content Brightness Tray App
$csc = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) "csc.exe"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$ico = "$dir\assets\icon.ico"

# Generate brightness sun icon (32x32 white sun on transparent background)
Write-Host "Generating assets\icon.ico..." -ForegroundColor Cyan
Add-Type -AssemblyName System.Drawing

function New-SunBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $brush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $half = $size / 2.0
    $circleR = $size * 0.1875
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1.0, $size * 0.08))

    $g.FillEllipse($brush, [float]($half - $circleR), [float]($half - $circleR), [float]($circleR * 2), [float]($circleR * 2))

    for ($i = 0; $i -lt 8; $i++) {
        $angle = $i * [Math]::PI / 4
        $r1 = $half * 0.6
        $r2 = $half * 0.88
        $x1 = $half + [Math]::Cos($angle) * $r1
        $y1 = $half + [Math]::Sin($angle) * $r1
        $x2 = $half + [Math]::Cos($angle) * $r2
        $y2 = $half + [Math]::Sin($angle) * $r2
        $g.DrawLine($pen, [float]$x1, [float]$y1, [float]$x2, [float]$y2)
    }

    $pen.Dispose()
    $brush.Dispose()
    $g.Dispose()
    return $bmp
}

# Build .ico with 16x16 and 32x32 images
$bmp16 = New-SunBitmap 16
$bmp32 = New-SunBitmap 32

$ms16 = New-Object System.IO.MemoryStream
$bmp16.Save($ms16, [System.Drawing.Imaging.ImageFormat]::Png)
$ms32 = New-Object System.IO.MemoryStream
$bmp32.Save($ms32, [System.Drawing.Imaging.ImageFormat]::Png)

$png16 = $ms16.ToArray()
$png32 = $ms32.ToArray()

# ICO format: header (6 bytes) + 2 entries (16 bytes each) + image data
$fs = [System.IO.File]::Create($ico)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICO header
$bw.Write([UInt16]0)  # reserved
$bw.Write([UInt16]1)  # type = icon
$bw.Write([UInt16]2)  # 2 images

$dataOffset = 6 + 2 * 16  # header + 2 directory entries

# Entry 1: 16x16
$bw.Write([byte]16)          # width
$bw.Write([byte]16)          # height
$bw.Write([byte]0)           # color palette
$bw.Write([byte]0)           # reserved
$bw.Write([UInt16]1)         # color planes
$bw.Write([UInt16]32)        # bits per pixel
$bw.Write([UInt32]$png16.Length)  # size
$bw.Write([UInt32]$dataOffset)    # offset

# Entry 2: 32x32
$bw.Write([byte]32)
$bw.Write([byte]32)
$bw.Write([byte]0)
$bw.Write([byte]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]32)
$bw.Write([UInt32]$png32.Length)
$bw.Write([UInt32]($dataOffset + $png16.Length))

# Image data
$bw.Write($png16)
$bw.Write($png32)

$bw.Close()
$fs.Close()

$bmp16.Dispose()
$bmp32.Dispose()
$ms16.Dispose()
$ms32.Dispose()

Write-Host "Compiling SDRContentBrightnessTray.exe..." -ForegroundColor Cyan
& $csc /nologo /target:winexe /win32icon:"$ico" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:"$dir\dist\SDRContentBrightnessTray.exe" "$dir\SDRContentBrightnessTray.cs"

if ($LASTEXITCODE -eq 0) {
    Write-Host "Success." -ForegroundColor Green
} else {
    Write-Host "Compilation failed." -ForegroundColor Red
}