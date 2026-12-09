# Headless UI render of the native screenshot overlay (verification only).
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\render-ui.ps1
# Renders the overlay's own paint code into PNGs under %TEMP%: the whole overlay,
# plus 1:1 crops of the tool row and of the selection's top-left corner.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$overlaySource = Join-Path (Split-Path -Parent $PSScriptRoot) 'overlay.cs'
$frame = Join-Path $env:TEMP 'dsh-ui-frame.png'
$render = Join-Path $env:TEMP 'dsh-ui-render.png'
$barShot = Join-Path $env:TEMP 'dsh-ui-bar.png'
$cornerShot = Join-Path $env:TEMP 'dsh-ui-corner.png'
foreach ($p in @($frame, $render, $barShot, $cornerShot)) { Remove-Item $p -ErrorAction SilentlyContinue }

# 1. Freeze the real screen.
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class UiProbeDpi {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[UiProbeDpi]::SetProcessDPIAware() | Out-Null
$bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bitmap = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)
$graphics.Dispose()
$bitmap.Save($frame, [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
"frame=$((Get-Item $frame).Length) bytes"

# 2. Compile the overlay and render it headlessly.
$source = [System.IO.File]::ReadAllText($overlaySource, [System.Text.Encoding]::UTF8)
$sw = [Diagnostics.Stopwatch]::StartNew()
Add-Type -TypeDefinition $source -ReferencedAssemblies 'System.Windows.Forms', 'System.Drawing'
$sw.Stop()
"compile=$($sw.ElapsedMilliseconds)ms"

$sw = [Diagnostics.Stopwatch]::StartNew()
[void][DshShot.Entry]::RenderUI($frame, $render, $true)
$sw.Stop()
"render=$($sw.ElapsedMilliseconds)ms"

$img = [System.Drawing.Image]::FromFile($render)
"render size=$($img.Width)x$($img.Height)"
$img.Dispose()

# 3. Crop the toolbar strip and the selection's top-left corner at 1:1 for inspection.
$canvas = [System.Drawing.Image]::FromFile($render)
$w = $canvas.Width
$h = $canvas.Height
$selLeft = [int]($w / 6)
$selTop = [int]($h / 5)
$selRight = $selLeft + [int]($w / 2)
$selBottom = $selTop + [int]($h / 2)

$barRect = New-Object System.Drawing.Rectangle (($selRight - 1060), ($selBottom + 4), 1080, 150)
$cornerRect = New-Object System.Drawing.Rectangle (($selLeft - 60), ($selTop - 60), 760, 240)
foreach ($spec in @(@($barRect, $barShot), @($cornerRect, $cornerShot))) {
  $rect = $spec[0]
  $out = $spec[1]
  $crop = New-Object System.Drawing.Bitmap $rect.Width, $rect.Height
  $g = [System.Drawing.Graphics]::FromImage($crop)
  $g.DrawImage($canvas, (New-Object System.Drawing.Rectangle 0, 0, $rect.Width, $rect.Height), $rect, [System.Drawing.GraphicsUnit]::Pixel)
  $g.Dispose()
  $crop.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $crop.Dispose()
  "$out = $((Get-Item $out).Length) bytes"
}
$canvas.Dispose()
