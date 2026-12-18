$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

$projectRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$assetDirectory = Join-Path $projectRoot 'src\CanStudio.App\Assets'
$pngPath = Join-Path $assetDirectory 'CanStudioLogo.png'
$icoPath = Join-Path $assetDirectory 'CanStudio.ico'
[IO.Directory]::CreateDirectory($assetDirectory) | Out-Null

function New-LogoBitmap([int]$size) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $graphics.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
    $scale = $size / 1024.0
    $graphics.ScaleTransform($scale, $scale)

    $outlinePen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(210, 139, 205, 255), 7)
    $outlinePen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $whiteBrush = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(0, 90, 1024, 850),
        [Drawing.Color]::White,
        [Drawing.Color]::FromArgb(255, 220, 239, 255),
        90.0)

    $top = [Drawing.Drawing2D.GraphicsPath]::new()
    $top.AddBezier(132, 444, 161, 219, 351, 82, 574, 104)
    $top.AddBezier(574, 104, 692, 115, 790, 166, 858, 242)
    $top.AddLine(858, 242, 726, 365)
    $top.AddBezier(726, 365, 686, 323, 634, 298, 573, 291)
    $top.AddBezier(573, 291, 453, 278, 342, 343, 303, 444)
    $top.CloseFigure()

    $bottom = [Drawing.Drawing2D.GraphicsPath]::new()
    $bottom.AddLine(132, 580, 303, 580)
    $bottom.AddBezier(303, 580, 342, 681, 453, 746, 573, 733)
    $bottom.AddBezier(573, 733, 634, 726, 686, 701, 726, 659)
    $bottom.AddLine(726, 659, 858, 782)
    $bottom.AddBezier(858, 782, 790, 858, 692, 909, 574, 920)
    $bottom.AddBezier(574, 920, 351, 942, 161, 805, 132, 580)
    $bottom.CloseFigure()

    $graphics.FillPath($whiteBrush, $top)
    $graphics.DrawPath($outlinePen, $top)
    $graphics.FillPath($whiteBrush, $bottom)
    $graphics.DrawPath($outlinePen, $bottom)

    $arrowBrush = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(100, 350, 824, 320),
        [Drawing.Color]::FromArgb(255, 40, 222, 247),
        [Drawing.Color]::FromArgb(255, 42, 127, 255),
        0.0)
    $arrowOutline = [Drawing.Pen]::new([Drawing.Color]::FromArgb(230, 110, 238, 255), 5)
    $arrowOutline.LineJoin = [Drawing.Drawing2D.LineJoin]::Round

    $rightArrow = [Drawing.Drawing2D.GraphicsPath]::new()
    $rightArrow.AddPolygon([Drawing.PointF[]]@(
        [Drawing.PointF]::new(108, 414), [Drawing.PointF]::new(657, 414),
        [Drawing.PointF]::new(657, 354), [Drawing.PointF]::new(830, 463),
        [Drawing.PointF]::new(657, 572), [Drawing.PointF]::new(657, 512),
        [Drawing.PointF]::new(108, 512)))
    $graphics.FillPath($arrowBrush, $rightArrow)
    $graphics.DrawPath($arrowOutline, $rightArrow)

    $leftArrow = [Drawing.Drawing2D.GraphicsPath]::new()
    $leftArrow.AddPolygon([Drawing.PointF[]]@(
        [Drawing.PointF]::new(916, 512), [Drawing.PointF]::new(367, 512),
        [Drawing.PointF]::new(367, 452), [Drawing.PointF]::new(194, 561),
        [Drawing.PointF]::new(367, 670), [Drawing.PointF]::new(367, 610),
        [Drawing.PointF]::new(916, 610)))
    $graphics.FillPath($arrowBrush, $leftArrow)
    $graphics.DrawPath($arrowOutline, $leftArrow)

    foreach ($centerX in @(108, 916)) {
        $ring = [Drawing.Drawing2D.GraphicsPath]::new([Drawing.Drawing2D.FillMode]::Alternate)
        $ring.AddEllipse($centerX - 68, 444, 136, 136)
        $ring.AddEllipse($centerX - 31, 481, 62, 62)
        $graphics.FillPath($arrowBrush, $ring)
        $graphics.DrawEllipse($arrowOutline, $centerX - 68, 444, 136, 136)
        $ring.Dispose()
    }
    $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
    $transparentBrush = [Drawing.SolidBrush]::new([Drawing.Color]::Transparent)
    foreach ($centerX in @(108, 916)) { $graphics.FillEllipse($transparentBrush, $centerX - 31, 481, 62, 62) }
    $transparentBrush.Dispose()
    $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceOver

    $top.Dispose()
    $bottom.Dispose()
    $rightArrow.Dispose()
    $leftArrow.Dispose()
    $arrowOutline.Dispose()
    $arrowBrush.Dispose()
    $outlinePen.Dispose()
    $whiteBrush.Dispose()
    $graphics.Dispose()
    return $bitmap
}

$master = New-LogoBitmap 1024
$master.Save($pngPath, [Drawing.Imaging.ImageFormat]::Png)

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$pngFrames = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $frame = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $frameGraphics = [Drawing.Graphics]::FromImage($frame)
    $frameGraphics.Clear([Drawing.Color]::Transparent)
    $frameGraphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $frameGraphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $frameGraphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $frameGraphics.DrawImage($master, [Drawing.Rectangle]::new(0, 0, $size, $size))
    $stream = [IO.MemoryStream]::new()
    $frame.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
    $pngFrames.Add($stream.ToArray())
    $stream.Dispose()
    $frameGraphics.Dispose()
    $frame.Dispose()
}

$fileStream = [IO.File]::Create($icoPath)
$writer = [IO.BinaryWriter]::new($fileStream)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$offset = 6 + (16 * $sizes.Count)
for ($index = 0; $index -lt $sizes.Count; $index++) {
    $sizeByte = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
    $writer.Write([byte]$sizeByte)
    $writer.Write([byte]$sizeByte)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$pngFrames[$index].Length)
    $writer.Write([uint32]$offset)
    $offset += $pngFrames[$index].Length
}
foreach ($frameBytes in $pngFrames) { $writer.Write($frameBytes) }
$writer.Dispose()
$fileStream.Dispose()
$master.Dispose()

Write-Host "Generated $pngPath"
Write-Host "Generated $icoPath"
