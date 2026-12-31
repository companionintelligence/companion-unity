<#
.SYNOPSIS
  Puts the apps' screenshots on contact sheets, for development.

.DESCRIPTION
  Reads every PNG under -Root laid out as <app>/<device>/<NN-name>.png, which is what the screenshot tests write when
  their folder variable is set (Scan: SCAN_SCREENSHOT_DIR, Compass: COMPASS_SCREENSHOT_DIR, Avatar: AVATAR_SCREENSHOT_DIR,
  each pointed at <Root>/<app>). Draws them in a grid with a heading for each app and device, each picture fitted into a
  cell and captioned with its file name, and writes <Root>/contact-sheet.png (every app) and contact-sheet-<app>.png
  (one app each). Windows (System.Drawing).

  To make the pictures (PlayMode, in a batch-mode Editor; nothing is sent anywhere: the tests use fakes):
    $env:SCAN_SCREENSHOT_DIR = "$root\scan"; unity test . --mode PlayMode --filter ScanScreenshotTests
    $env:COMPASS_SCREENSHOT_DIR = "$root\compass"; unity test . --mode PlayMode --filter CompassScreenshotTests
    $env:AVATAR_SCREENSHOT_DIR = "$root\avatar"; unity test . --mode PlayMode --filter AvatarScreenshotTests

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/contact-sheet.ps1 -Root C:\screens -Title "Companion apps, main 854d062"
#>
param(
  [Parameter(Mandatory = $true)][string]$Root,
  [string]$Title = 'Companion apps: every screen',
  # The square each picture is fitted into, pixels.
  [int]$Cell = 300,
  [int]$Columns = 8
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$Root = (Resolve-Path $Root).Path

function Get-Section {
  param([string]$Folder)
  $found = @()
  foreach ($app in Get-ChildItem $Folder -Directory | Sort-Object Name) {
    foreach ($device in Get-ChildItem $app.FullName -Directory | Sort-Object Name) {
      $pictures = @(Get-ChildItem $device.FullName -Filter *.png | Sort-Object Name)
      if ($pictures.Count -gt 0) { $found += [pscustomobject]@{ App = $app.Name; Device = $device.Name; Pictures = $pictures } }
    }
  }
  return , $found
}

function New-ContactSheet {
  param($Sections, [string]$Path, [string]$Heading)
  $margin = 40; $gap = 20; $titleHeight = 84; $headingHeight = 56; $captionHeight = 34
  $width = $margin * 2 + $Columns * $Cell + ($Columns - 1) * $gap
  $height = $margin + $titleHeight
  foreach ($s in $Sections) {
    $rows = [math]::Ceiling($s.Pictures.Count / $Columns)
    $height += $headingHeight + $rows * ($Cell + $captionHeight + $gap)
  }
  $height += $margin

  $sheet = New-Object System.Drawing.Bitmap -ArgumentList $width, $height
  $g = [System.Drawing.Graphics]::FromImage($sheet)
  $titleFont = $null; $smallFont = $null; $headingFont = $null; $captionFont = $null
  try {
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear([System.Drawing.Color]::FromArgb(255, 30, 32, 36))
    $pixel = [System.Drawing.GraphicsUnit]::Pixel
    $titleFont = New-Object System.Drawing.Font -ArgumentList 'Segoe UI', 30, ([System.Drawing.FontStyle]::Bold), $pixel
    $smallFont = New-Object System.Drawing.Font -ArgumentList 'Segoe UI', 16, ([System.Drawing.FontStyle]::Regular), $pixel
    $headingFont = New-Object System.Drawing.Font -ArgumentList 'Segoe UI', 22, ([System.Drawing.FontStyle]::Bold), $pixel
    $captionFont = New-Object System.Drawing.Font -ArgumentList 'Segoe UI', 15, ([System.Drawing.FontStyle]::Regular), $pixel
    $white = New-Object System.Drawing.SolidBrush -ArgumentList ([System.Drawing.Color]::FromArgb(255, 236, 239, 243))
    $grey = New-Object System.Drawing.SolidBrush -ArgumentList ([System.Drawing.Color]::FromArgb(255, 160, 166, 176))
    $accent = New-Object System.Drawing.SolidBrush -ArgumentList ([System.Drawing.Color]::FromArgb(255, 125, 196, 255))
    $cellFill = New-Object System.Drawing.SolidBrush -ArgumentList ([System.Drawing.Color]::FromArgb(255, 22, 24, 27))
    $border = New-Object System.Drawing.Pen -ArgumentList ([System.Drawing.Color]::FromArgb(255, 58, 62, 70)), 1
    $caption = New-Object System.Drawing.StringFormat
    $caption.Alignment = [System.Drawing.StringAlignment]::Center
    $caption.Trimming = [System.Drawing.StringTrimming]::EllipsisCharacter
    $caption.FormatFlags = [System.Drawing.StringFormatFlags]::NoWrap

    $count = ($Sections | ForEach-Object { $_.Pictures.Count } | Measure-Object -Sum).Sum
    $where = ($Sections | ForEach-Object { $_.App + '/' + $_.Device } | Select-Object -Unique) -join ', '
    $g.DrawString($Heading, $titleFont, $white, [single]$margin, [single]$margin)
    $g.DrawString(("{0} screens | {1} | made {2:yyyy-MM-dd HH:mm}" -f $count, $where, (Get-Date)), $smallFont, $grey, [single]$margin, [single]($margin + 42))

    $y = $margin + $titleHeight
    foreach ($s in $Sections) {
      $g.DrawString(("{0} - {1} ({2})" -f $s.App, $s.Device, $s.Pictures.Count), $headingFont, $accent, [single]$margin, [single]($y + 14))
      $y += $headingHeight
      for ($i = 0; $i -lt $s.Pictures.Count; $i++) {
        $column = $i % $Columns
        $row = [math]::Floor($i / $Columns)
        $x = $margin + $column * ($Cell + $gap)
        $top = $y + $row * ($Cell + $captionHeight + $gap)
        $g.FillRectangle($cellFill, $x, $top, $Cell, $Cell)
        $image = [System.Drawing.Image]::FromFile($s.Pictures[$i].FullName)
        try {
          $scale = [math]::Min($Cell / $image.Width, $Cell / $image.Height)
          $w = [int]($image.Width * $scale); $h = [int]($image.Height * $scale)
          $g.DrawImage($image, [int]($x + ($Cell - $w) / 2), [int]($top + ($Cell - $h) / 2), $w, $h)
        }
        finally {
          $image.Dispose()
        }
        $g.DrawRectangle($border, $x, $top, $Cell - 1, $Cell - 1)
        $name = [System.IO.Path]::GetFileNameWithoutExtension($s.Pictures[$i].Name)
        $box = New-Object System.Drawing.RectangleF -ArgumentList ([single]$x), ([single]($top + $Cell + 6)), ([single]$Cell), ([single]($captionHeight - 6))
        $g.DrawString($name, $captionFont, $white, $box, $caption)
      }
      $y += [math]::Ceiling($s.Pictures.Count / $Columns) * ($Cell + $captionHeight + $gap)
    }
    $sheet.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
  }
  finally {
    foreach ($font in @($titleFont, $smallFont, $headingFont, $captionFont)) { if ($font) { $font.Dispose() } }
    $g.Dispose()
    $sheet.Dispose()
  }
  return $count
}

$all = Get-Section $Root
if ($all.Count -eq 0) { throw "no pictures under $Root (expected <app>/<device>/*.png)" }

$total = New-ContactSheet -Sections $all -Path (Join-Path $Root 'contact-sheet.png') -Heading $Title
Write-Output ("contact-sheet.png: {0} screens" -f $total)
foreach ($app in ($all | ForEach-Object { $_.App } | Select-Object -Unique)) {
  $mine = @($all | Where-Object { $_.App -eq $app })
  $n = New-ContactSheet -Sections $mine -Path (Join-Path $Root ("contact-sheet-{0}.png" -f $app)) -Heading ("{0}: {1}" -f $Title, $app)
  Write-Output ("contact-sheet-{0}.png: {1} screens" -f $app, $n)
}
