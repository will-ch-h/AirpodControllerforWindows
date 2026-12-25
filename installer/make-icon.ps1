# Draws src/App/Assets/app.ico: the headphones from Windows' icon font, on a transparent background.
# The blue can be seen on both light and dark. Run it again only to change the icon.
param([string] $Colour = '#1A86E0')

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$family = New-Object Drawing.FontFamily 'Segoe Fluent Icons'
$brush = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($Colour))
$images = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddString([string][char]0xE7F6, $family, 0, 1000, (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic)
    $box = $path.GetBounds()
    $scale = $size * 0.94 / [Math]::Max($box.Width, $box.Height)
    $move = New-Object Drawing.Drawing2D.Matrix
    $move.Translate($size / 2, $size / 2)
    $move.Scale($scale, $scale)
    $move.Translate(-($box.X + $box.Width / 2), -($box.Y + $box.Height / 2))
    $path.Transform($move)

    $bitmap = New-Object Drawing.Bitmap $size, $size
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $canvas.SmoothingMode = 'AntiAlias'
    $canvas.PixelOffsetMode = 'HighQuality'
    $canvas.FillPath($brush, $path)
    $canvas.Dispose()
    $png = New-Object IO.MemoryStream
    $bitmap.Save($png, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $size; Bytes = $png.ToArray() }
}

$file = [IO.File]::Create((Join-Path $PSScriptRoot '..\src\App\Assets\app.ico'))
$out = New-Object IO.BinaryWriter $file
foreach ($value in 0, 1, $images.Count) { $out.Write([uint16]$value) }
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    # 256 is written as 0.
    $out.Write([byte]($image.Size % 256)); $out.Write([byte]($image.Size % 256))
    $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]32)
    $out.Write([uint32]$image.Bytes.Length); $out.Write([uint32]$offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $out.Write([byte[]]$image.Bytes) }
$out.Dispose()
