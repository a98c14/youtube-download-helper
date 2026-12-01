<#
.SYNOPSIS
    Regenerates src/YoutubeDownloadHelper.App/Resources/AppIcon.ico from its vector source, AppIcon.xaml (PLAN.md §9).

.DESCRIPTION
    Loads the AppIconDrawing from AppIcon.xaml with WPF and renders it at 16, 20, 24, 32, 40, 48, 64 and 256 px. The
    source sits on a 16-unit grid with whole-unit coordinates; every point is scaled about the centre and rounded to a
    whole pixel, so the edges stay crisp at the sizes that are not a multiple of 16. The sizes below 256 are 32-bit
    DIB entries (what every icon reader understands), the 256 px entry is PNG compressed.

    -PreviewPath also writes a preview PNG of the generated .ico: 16, 32 and 48 px at actual size and enlarged 4x,
    on a light and a dark taskbar-like background (the #105 screenshot, docs/screenshots/105/icon.png).

    Needs PowerShell 7 on Windows (WPF, STA thread). Run it after changing AppIcon.xaml and commit both files.

.EXAMPLE
    ./scripts/New-AppIcon.ps1 -PreviewPath docs/screenshots/105/icon.png
#>
param(
    [string] $PreviewPath
)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Run this script on an STA thread (pwsh -STA).' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$repo = Split-Path $PSScriptRoot -Parent
$resources = Join-Path $repo 'src/YoutubeDownloadHelper.App/Resources'
$sourcePath = Join-Path $resources 'AppIcon.xaml'
$icoPath = Join-Path $resources 'AppIcon.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$grid = 16.0

$stream = [IO.File]::OpenRead($sourcePath)
try { $dictionary = [Windows.Markup.XamlReader]::Load($stream) } finally { $stream.Dispose() }
$drawing = $dictionary['AppIconDrawing']

# Scales a source coordinate about the centre and rounds it away from it, so the shape stays symmetric.
function Get-Snapped([double] $value, [double] $scale) {
    $centre = $grid / 2
    $offset = [math]::Round(($value - $centre) * $scale, [MidpointRounding]::AwayFromZero)
    return $centre * $scale + $offset
}

function Get-SnappedPoint([Windows.Point] $point, [double] $scale) {
    [Windows.Point]::new((Get-Snapped $point.X $scale), (Get-Snapped $point.Y $scale))
}

# The geometry at the given scale with every point on a whole pixel (arc radii scale without rounding).
function Get-SnappedGeometry([Windows.Media.Geometry] $geometry, [double] $scale) {
    $source = [Windows.Media.PathGeometry]::CreateFromGeometry($geometry)
    $result = [Windows.Media.PathGeometry]::new()
    $result.FillRule = $source.FillRule
    foreach ($figure in $source.Figures) {
        $copy = [Windows.Media.PathFigure]::new()
        $copy.StartPoint = Get-SnappedPoint $figure.StartPoint $scale
        $copy.IsClosed = $figure.IsClosed
        $copy.IsFilled = $figure.IsFilled
        foreach ($segment in $figure.Segments) {
            $copy.Segments.Add($(switch ($segment.GetType().Name) {
                'LineSegment' { [Windows.Media.LineSegment]::new((Get-SnappedPoint $segment.Point $scale), $true) }
                'PolyLineSegment' {
                    [Windows.Media.PolyLineSegment]::new([Windows.Point[]] @($segment.Points | ForEach-Object { Get-SnappedPoint $_ $scale }), $true)
                }
                'ArcSegment' {
                    [Windows.Media.ArcSegment]::new((Get-SnappedPoint $segment.Point $scale),
                        [Windows.Size]::new($segment.Size.Width * $scale, $segment.Size.Height * $scale),
                        $segment.RotationAngle, $segment.IsLargeArc, $segment.SweepDirection, $true)
                }
                'BezierSegment' {
                    # Control points scale exactly, the end point snaps: a rounded corner between two snapped edges.
                    [Windows.Media.BezierSegment]::new(
                        [Windows.Point]::new($segment.Point1.X * $scale, $segment.Point1.Y * $scale),
                        [Windows.Point]::new($segment.Point2.X * $scale, $segment.Point2.Y * $scale),
                        (Get-SnappedPoint $segment.Point3 $scale), $true)
                }
                default { throw "Unsupported segment in AppIcon.xaml: $_" }
            }))
        }
        $result.Figures.Add($copy)
    }
    return $result
}

function Get-Frame([int] $size) {
    $scale = $size / $grid
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    foreach ($child in $drawing.Children) {
        $context.DrawGeometry($child.Brush, $null, (Get-SnappedGeometry $child.Geometry $scale))
    }
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $bitmap.Freeze()
    return $bitmap
}

function Get-PngBytes([Windows.Media.Imaging.BitmapSource] $bitmap) {
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $memory = [IO.MemoryStream]::new()
    $encoder.Save($memory)
    return $memory.ToArray()
}

# A 32-bit icon DIB: BITMAPINFOHEADER (double height), straight-alpha BGRA rows bottom-up, then the 1-bit AND mask.
function Get-DibBytes([Windows.Media.Imaging.BitmapSource] $bitmap) {
    $size = $bitmap.PixelWidth
    $straight = [Windows.Media.Imaging.FormatConvertedBitmap]::new($bitmap, [Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $stride = $size * 4
    $pixels = [byte[]]::new($stride * $size)
    $straight.CopyPixels($pixels, $stride, 0)
    $maskStride = [int]([math]::Ceiling($size / 32.0) * 4)

    $memory = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($memory)
    $writer.Write([int] 40); $writer.Write([int] $size); $writer.Write([int] ($size * 2))
    $writer.Write([int16] 1); $writer.Write([int16] 32); $writer.Write([int] 0)
    $writer.Write([int] ($stride * $size)); $writer.Write([int] 0); $writer.Write([int] 0)
    $writer.Write([int] 0); $writer.Write([int] 0)
    for ($row = $size - 1; $row -ge 0; $row--) { $writer.Write($pixels, $row * $stride, $stride) }
    for ($row = $size - 1; $row -ge 0; $row--) {
        $mask = [byte[]]::new($maskStride)
        for ($x = 0; $x -lt $size; $x++) {
            if ($pixels[$row * $stride + $x * 4 + 3] -eq 0) { $mask[[math]::Floor($x / 8)] = $mask[[math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
        }
        $writer.Write($mask)
    }
    $writer.Flush()
    return $memory.ToArray()
}

# ICONDIR, one ICONDIRENTRY per image, then the images.
$images = foreach ($size in $sizes) {
    $frame = Get-Frame $size
    [pscustomobject] @{ Size = $size; Bytes = if ($size -ge 256) { Get-PngBytes $frame } else { Get-DibBytes $frame } }
}
$memory = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($memory)
$writer.Write([int16] 0); $writer.Write([int16] 1); $writer.Write([int16] $images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dimension = [byte] ($image.Size % 256) # 0 means 256
    $writer.Write($dimension); $writer.Write($dimension); $writer.Write([byte] 0); $writer.Write([byte] 0)
    $writer.Write([int16] 1); $writer.Write([int16] 32); $writer.Write([int] $image.Bytes.Length); $writer.Write([int] $offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $writer.Write([byte[]] $image.Bytes) }
$writer.Flush()
[IO.File]::WriteAllBytes($icoPath, $memory.ToArray())
Write-Host "Wrote $icoPath ($($sizes -join ', ') px, $($memory.Length) bytes)."

if ($PreviewPath) {
    if (-not [IO.Path]::IsPathRooted($PreviewPath)) { $PreviewPath = Join-Path (Get-Location) $PreviewPath }
    # Read the frames back from the written .ico, so the preview shows the file itself.
    $icoStream = [IO.File]::OpenRead($icoPath)
    try {
        $decoder = [Windows.Media.Imaging.IconBitmapDecoder]::new($icoStream, 'PreservePixelFormat', 'OnLoad')
        $frames = @{}
        foreach ($frame in $decoder.Frames) { $frames[$frame.PixelWidth] = $frame }
    } finally { $icoStream.Dispose() }

    $shown = 16, 32, 48
    $zoom = 4
    $pad = 16
    $columnWidth = 48 * $zoom + $pad
    $bandHeight = $pad + 48 + $pad + 48 * $zoom + $pad
    $width = $pad + $shown.Count * $columnWidth
    $backgrounds = @(
        [pscustomobject] @{ Fill = '#F3F3F3'; Text = '#1E1E1E'; Label = 'light' },
        [pscustomobject] @{ Fill = '#202020'; Text = '#F3F3F3'; Label = 'dark' })
    $height = $backgrounds.Count * $bandHeight
    $converter = [Windows.Media.BrushConverter]::new()
    $typeface = [Windows.Media.Typeface]::new('Segoe UI')

    # Enlarged by repeating pixels, so the preview shows the real pixels rather than a smoothed upscale.
    function Get-Enlarged([Windows.Media.Imaging.BitmapSource] $bitmap, [int] $factor) {
        $source = [Windows.Media.Imaging.FormatConvertedBitmap]::new($bitmap, [Windows.Media.PixelFormats]::Pbgra32, $null, 0)
        $size = $source.PixelWidth
        $pixels = [int[]]::new($size * $size)
        $source.CopyPixels($pixels, $size * 4, 0)
        $large = $size * $factor
        $enlarged = [int[]]::new($large * $large)
        for ($y = 0; $y -lt $large; $y++) {
            for ($x = 0; $x -lt $large; $x++) { $enlarged[$y * $large + $x] = $pixels[[math]::Floor($y / $factor) * $size + [math]::Floor($x / $factor)] }
        }
        return [Windows.Media.Imaging.BitmapSource]::Create($large, $large, 96, 96, [Windows.Media.PixelFormats]::Pbgra32, $null, $enlarged, $large * 4)
    }

    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $top = 0
    foreach ($background in $backgrounds) {
        $textBrush = $converter.ConvertFromString($background.Text)
        $context.DrawRectangle($converter.ConvertFromString($background.Fill), $null, [Windows.Rect]::new(0, $top, $width, $bandHeight))
        $left = $pad
        foreach ($size in $shown) {
            $label = [Windows.Media.FormattedText]::new("$size px ($($background.Label))", [Globalization.CultureInfo]::InvariantCulture,
                'LeftToRight', $typeface, 11, $textBrush, 1.0)
            $context.DrawText($label, [Windows.Point]::new($left + 48 + 8, $top + $pad))
            $context.DrawImage($frames[$size], [Windows.Rect]::new($left, $top + $pad, $size, $size))
            $context.DrawImage((Get-Enlarged $frames[$size] $zoom), [Windows.Rect]::new($left, $top + $pad + 48 + $pad, $size * $zoom, $size * $zoom))
            $left += $columnWidth
        }
        $top += $bandHeight
    }
    $context.Close()
    $preview = [Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $preview.Render($visual)
    New-Item -ItemType Directory -Force (Split-Path $PreviewPath -Parent) | Out-Null
    [IO.File]::WriteAllBytes($PreviewPath, (Get-PngBytes $preview))
    Write-Host "Wrote $PreviewPath."
}
