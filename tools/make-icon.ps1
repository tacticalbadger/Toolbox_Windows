<#
.SYNOPSIS
    Makes the app icon again, from the Mac app's picture of it.

.DESCRIPTION
        tools\make-icon.ps1 [-Sheet <png>]

    The icon is the Mac app's: a blue plate holding a terminal window split
    in two, a prompt on the left and lines of text on the right. There it is
    drawn by bridge/make-icon.swift. The picture that draws, 1024 pixels
    square, is kept here as app\Toolbox\Icon\AppIcon-1024.png: the Mac
    repository's App/Resources/Assets.xcassets/AppIcon.appiconset/
    icon_512x512@2x.png, unchanged. To take a newer drawing, copy that file
    over it and run this script.

    A Mac icon stands in a clear margin, a tenth of the picture on every
    side, with a shadow below it. Windows draws an icon to the edges of its
    square and next to icons that fill theirs, so this script takes the plate
    alone, cut along its round corners, and scales it to every size Windows
    asks an icon for.

    It writes app\Toolbox\Icon\Toolbox.ico: the icon of the program file, and
    so of its windows, the taskbar, the Start menu and the installer. Ten
    sizes, 16 to 256 pixels. The file is kept in the repository, so building
    the app does not need this script.

    -Sheet also writes every size side by side, on white and on black, to
    the file named: something to look at.
#>
[CmdletBinding()]
param(
    [string]$Sheet
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase, System.Xaml

$Root = Split-Path -Parent $PSScriptRoot
$Icon = Join-Path $Root 'app\Toolbox\Icon'
$Source = Join-Path $Icon 'AppIcon-1024.png'
$Sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

# The plate on the Mac's grid, as bridge/make-icon.swift draws it: 824 wide
# in a picture of 1024, so 100 from every edge, with corners of radius 186.
# Two pixels are left off all round, where the plate's edge is mixed with
# the shadow behind it.
$Canvas = 1024
$Margin = 100.0
$Plate = 824.0
$Radius = 186.0
$Trim = 2.0

if (-not (Test-Path $Source)) { throw "there is no ${Source}: it is the Mac app's icon_512x512@2x.png" }
$stream = [System.IO.File]::OpenRead($Source)
try {
    $decoder = New-Object System.Windows.Media.Imaging.PngBitmapDecoder $stream,
        ([System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat),
        ([System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
    $Picture = $decoder.Frames[0]
}
finally { $stream.Dispose() }
if ($Picture.PixelWidth -ne $Canvas -or $Picture.PixelHeight -ne $Canvas) {
    throw "$Source is $($Picture.PixelWidth) by $($Picture.PixelHeight) pixels; the Mac's drawing is $Canvas square"
}

function Get-Pixels($bitmap) {
    $stride = $bitmap.PixelWidth * 4
    $pixels = New-Object byte[] ($stride * $bitmap.PixelHeight)
    $bitmap.CopyPixels($pixels, $stride, 0)
    return , $pixels
}

# Making a picture smaller. WPF's own scaling, asked for its best, leaves a
# picture made twenty times smaller ragged (the three dots of the title bar
# came out as a bar, a blob and a corner), so this does the sum itself: every
# pixel of the small picture is the average of the part of the large one it
# covers, with a pixel on the border counted for the share of it inside.
# The average is taken of light, not of the numbers a picture file holds for
# it: averaged as numbers, a thin bright line on a dark ground (the prompt,
# the lines of text) comes out dimmer than it looks in the large picture.
Add-Type -TypeDefinition @'
using System;

public static class ToolboxIconScale
{
    // A square picture of "from" pixels a side, four bytes a pixel (blue,
    // green, red, alpha; the colours already multiplied by alpha), made
    // "to" pixels a side in the same form.
    public static byte[] Shrink(byte[] source, int from, int to)
    {
        var toLight = new double[256];
        for (var value = 0; value < 256; value++)
        {
            var part = value / 255.0;
            toLight[value] = part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }

        // Light, multiplied by alpha, and alpha itself.
        var light = new double[from * from * 4];
        for (var index = 0; index < from * from; index++)
        {
            var alpha = source[index * 4 + 3];
            if (alpha == 0) continue;
            for (var channel = 0; channel < 3; channel++)
            {
                var straight = Math.Min(255, (int)Math.Round(source[index * 4 + channel] * 255.0 / alpha));
                light[index * 4 + channel] = toLight[straight] * alpha / 255.0;
            }
            light[index * 4 + 3] = alpha / 255.0;
        }

        var ratio = (double)from / to;
        // Across first: "from" rows of "to" pixels.
        var across = new double[from * to * 4];
        for (var x = 0; x < to; x++)
        {
            double start = x * ratio, end = (x + 1) * ratio;
            int first = (int)Math.Floor(start), last = Math.Min(from - 1, (int)Math.Ceiling(end) - 1);
            for (var y = 0; y < from; y++)
            {
                for (var channel = 0; channel < 4; channel++)
                {
                    var sum = 0.0;
                    for (var column = first; column <= last; column++)
                    {
                        sum += light[(y * from + column) * 4 + channel] * (Math.Min(end, column + 1) - Math.Max(start, column));
                    }
                    across[(y * to + x) * 4 + channel] = sum / ratio;
                }
            }
        }

        var result = new byte[to * to * 4];
        for (var y = 0; y < to; y++)
        {
            double start = y * ratio, end = (y + 1) * ratio;
            int first = (int)Math.Floor(start), last = Math.Min(from - 1, (int)Math.Ceiling(end) - 1);
            for (var x = 0; x < to; x++)
            {
                var sums = new double[4];
                for (var channel = 0; channel < 4; channel++)
                {
                    for (var row = first; row <= last; row++)
                    {
                        sums[channel] += across[(row * to + x) * 4 + channel] * (Math.Min(end, row + 1) - Math.Max(start, row));
                    }
                    sums[channel] /= ratio;
                }
                var alpha = Math.Min(1.0, sums[3]);
                var at = (y * to + x) * 4;
                result[at + 3] = (byte)Math.Round(alpha * 255.0);
                if (result[at + 3] == 0) continue;
                for (var channel = 0; channel < 3; channel++)
                {
                    var straight = Math.Max(0.0, Math.Min(1.0, sums[channel] / alpha));
                    var stored = straight <= 0.0031308 ? straight * 12.92 : 1.055 * Math.Pow(straight, 1 / 2.4) - 0.055;
                    // Multiplied by alpha again, as it came.
                    result[at + channel] = (byte)Math.Round(stored * result[at + 3]);
                }
            }
        }
        return result;
    }
}
'@

# The plate alone at the size the Mac drew it, cut along its round corners:
# nothing is scaled here, so every pixel is the Mac's.
$Side = [int]($Plate - 2 * $Trim)
$cut = New-Object System.Windows.Media.DrawingVisual
$context = $cut.RenderOpen()
$context.PushClip((New-Object System.Windows.Media.RectangleGeometry (New-Object System.Windows.Rect 0, 0, $Side, $Side), ($Radius - $Trim), ($Radius - $Trim)))
$context.DrawImage($Picture, (New-Object System.Windows.Rect (-($Margin + $Trim)), (-($Margin + $Trim)), $Canvas, $Canvas))
$context.Pop()
$context.Close()
$whole = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $Side, $Side, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
$whole.Render($cut)
$PlatePixels = Get-Pixels $whole

# The icon at one size, as a bitmap with straight (not premultiplied) alpha:
# the plate, to the edges of the square.
function New-IconBitmap([int]$size) {
    $pixels = [ToolboxIconScale]::Shrink($PlatePixels, $Side, $size)
    $small = [System.Windows.Media.Imaging.BitmapSource]::Create($size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32), $null, $pixels, $size * 4)
    $straight = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap $small, ([System.Windows.Media.PixelFormats]::Bgra32), $null, 0
    $straight.Freeze()
    return $straight
}

function Get-PngBytes($bitmap) {
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return , $stream.ToArray()
}

# One picture of an .ico file below 256 pixels: a bitmap header, the pixels
# from the bottom row up, and a mask of one bit a pixel that says which are
# see-through, for whatever still reads it.
function Get-IconBitmapBytes($bitmap) {
    $size = $bitmap.PixelWidth
    $pixels = Get-Pixels $bitmap
    $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter $stream
    $writer.Write([int]40)
    $writer.Write([int]$size)
    $writer.Write([int]($size * 2))
    $writer.Write([int16]1)
    $writer.Write([int16]32)
    $writer.Write([int]0)
    $writer.Write([int]($size * $size * 4 + $maskStride * $size))
    $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0)
    for ($row = $size - 1; $row -ge 0; $row--) { $writer.Write($pixels, $row * $size * 4, $size * 4) }
    for ($row = $size - 1; $row -ge 0; $row--) {
        $line = New-Object byte[] $maskStride
        for ($column = 0; $column -lt $size; $column++) {
            if ($pixels[($row * $size + $column) * 4 + 3] -eq 0) { $line[[int][Math]::Floor($column / 8)] = $line[[int][Math]::Floor($column / 8)] -bor (0x80 -shr ($column % 8)) }
        }
        $writer.Write($line)
    }
    $writer.Flush()
    return , $stream.ToArray()
}

$bitmaps = @{}
foreach ($size in $Sizes) { $bitmaps[$size] = New-IconBitmap $size }

# The .ico: a directory of the pictures, then the pictures. The largest is
# kept as a PNG, as Windows expects of it; the rest as plain bitmaps.
$images = @()
foreach ($size in $Sizes) {
    if ($size -ge 256) { $images += , (Get-PngBytes $bitmaps[$size]) }
    else { $images += , (Get-IconBitmapBytes $bitmaps[$size]) }
}
$ico = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $ico
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$Sizes.Count)
$offset = 6 + 16 * $Sizes.Count
for ($index = 0; $index -lt $Sizes.Count; $index++) {
    $size = $Sizes[$index]
    # 256 is written as 0: the field is one byte.
    $writer.Write([byte]($size % 256)); $writer.Write([byte]($size % 256))
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([int16]1); $writer.Write([int16]32)
    $writer.Write([int]$images[$index].Length)
    $writer.Write([int]$offset)
    $offset += $images[$index].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $Icon 'Toolbox.ico'), $ico.ToArray())
Write-Host "ok: $(Join-Path $Icon 'Toolbox.ico') ($($Sizes -join ', ') pixels; $($ico.Length) bytes)"

if ($Sheet) {
    # Every size in a row, on white and on black.
    $gap = 16
    $width = $gap
    foreach ($size in $Sizes) { $width += $size + $gap }
    $height = 256 + 2 * $gap
    $visual = New-Object System.Windows.Media.DrawingVisual
    [System.Windows.Media.RenderOptions]::SetBitmapScalingMode($visual, [System.Windows.Media.BitmapScalingMode]::NearestNeighbor)
    $context = $visual.RenderOpen()
    $context.DrawRectangle([System.Windows.Media.Brushes]::White, $null, (New-Object System.Windows.Rect 0, 0, $width, $height))
    $context.DrawRectangle([System.Windows.Media.Brushes]::Black, $null, (New-Object System.Windows.Rect 0, $height, $width, $height))
    foreach ($band in 0, 1) {
        $x = $gap
        foreach ($size in $Sizes) {
            $context.DrawImage($bitmaps[$size], (New-Object System.Windows.Rect $x, ($band * $height + $gap + 256 - $size), $size, $size))
            $x += $size + $gap
        }
    }
    $context.Close()
    $picture = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $width, ($height * 2), 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $picture.Render($visual)
    $Sheet = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine((Get-Location).Path, $Sheet))
    [System.IO.File]::WriteAllBytes($Sheet, (Get-PngBytes $picture))
    Write-Host "ok: $Sheet"
}
