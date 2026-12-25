# Render the same vector artwork for Windows Explorer and the dashboard.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$art = [Windows.Markup.XamlReader]::Parse(@'
<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="256" Height="256">
  <Canvas.RenderTransform><ScaleTransform ScaleX="1.12" ScaleY="1.12" CenterX="128" CenterY="128"/></Canvas.RenderTransform>
  <Path Data="M 75,45 Q 128,5 181,45 M 95,62 Q 128,37 161,62" Stroke="#68F8DB" StrokeThickness="12" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/>
  <Path Data="M 44,130 C 21,117 30,88 53,89 C 53,65 88,59 96,87 C 105,59 146,59 154,85 C 165,60 199,67 201,93 C 229,85 237,123 211,130 Z">
    <Path.Fill><LinearGradientBrush StartPoint="0,0" EndPoint="0,1">
      <GradientStop Color="#FFFDE4" Offset=".1"/><GradientStop Color="#FFCF53" Offset=".9"/>
    </LinearGradientBrush></Path.Fill>
  </Path>
  <Path Data="M 62,126 C 49,104 80,81 96,105 C 109,89 133,90 136,112 C 139,86 173,84 181,106 C 202,101 212,121 200,130 Z" Fill="#FFF6C5"/>
  <Path Data="M 42,120 L 214,120 L 194,218 Q 192,229 181,229 L 75,229 Q 64,229 62,218 Z">
    <Path.Fill><LinearGradientBrush StartPoint=".2,0" EndPoint=".8,1">
      <GradientStop Color="#FF6746" Offset="0"/><GradientStop Color="#EE2551" Offset=".72"/><GradientStop Color="#B8184F" Offset="1"/>
    </LinearGradientBrush></Path.Fill>
  </Path>
  <Path Fill="#FFF6DC" Data="M 62,123 L 82,123 L 94,229 L 79,229 Z M 174,123 L 194,123 L 177,229 L 162,229 Z"/>
  <Rectangle Canvas.Left="34" Canvas.Top="117" Width="188" Height="15" RadiusX="7" RadiusY="7" Fill="#FF6248"/>
  <Path Fill="White" Data="M 109,152 Q 109,144 117,148 L 156,172 Q 164,177 156,182 L 117,206 Q 109,210 109,202 Z"/>
</Canvas>
'@)
$art.Measure([Windows.Size]::new(256,256))
$art.Arrange([Windows.Rect]::new(0,0,256,256))
$outDir = Join-Path $PSScriptRoot '../PopCornAirplay/Resources'
$sizes = @(16,20,24,32,40,48,64,96,128,256)
$frames = foreach ($size in $sizes) {
    $raster = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96*$size/256,96*$size/256,[Windows.Media.PixelFormats]::Pbgra32)
    $raster.Render($art)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($raster))
    $buffer = [IO.MemoryStream]::new()
    $png.Save($buffer)
    [pscustomobject]@{ Size = $size; Bytes = $buffer.ToArray() }
    $buffer.Dispose()
}
[IO.File]::WriteAllBytes((Join-Path $outDir 'PopCornAirplay.png'), $frames[-1].Bytes)
$ico = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $outDir 'PopCornAirplay.ico')))
try {
    $ico.Write([uint16]0)
    $ico.Write([uint16]1)
    $ico.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $ico.Write([byte]($frame.Size % 256))
        $ico.Write([byte]($frame.Size % 256))
        $ico.Write([uint16]0)
        $ico.Write([uint16]1)
        $ico.Write([uint16]32)
        $ico.Write([int]$frame.Bytes.Length)
        $ico.Write([int]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $ico.Write($frame.Bytes) }
} finally { $ico.Dispose() }
