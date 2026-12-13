using namespace System.Drawing
using namespace System.Drawing.Drawing2D
using namespace System.Drawing.Imaging

# A fictitious Italian warehouse pick list, drawn locally from a fixed seed.
[CmdletBinding()]
param(
    [switch] $Damaged,
    [switch] $LargePage,
    [string] $OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
if (-not $OutputPath) {
    $fileName = if ($LargePage) { 'warehouse-large.png' } elseif ($Damaged) { 'warehouse-damaged.png' } else { 'warehouse-scan.png' }
    $OutputPath = Join-Path $PSScriptRoot "..\artifacts\samples\$fileName"
}

function Write-SampleText {
    param(
        [string] $Text, [int] $X, [int] $Y, [int] $Size,
        [string] $Family = 'Arial', [switch] $Bold, [int] $Gray = 36
    )
    $style = if ($Bold) { [FontStyle]::Bold } else { [FontStyle]::Regular }
    $font = [Font]::new($Family, $Size, $style, [GraphicsUnit]::Pixel)
    $ink = [SolidBrush]::new([Color]::FromArgb($Gray, $Gray, $Gray))
    try {
        $page.DrawString($Text, $font, $ink, [PointF]::new($X, $Y), $format)
    } finally {
        $ink.Dispose()
        $font.Dispose()
    }
}

function Add-SampleShade {
    param([int] $X, [int] $Y, [int] $Width, [int] $Height, [int] $Opacity)
    $ink = [SolidBrush]::new([Color]::FromArgb($Opacity, 0, 0, 0))
    try { $page.FillRectangle($ink, $X, $Y, $Width, $Height) }
    finally { $ink.Dispose() }
}

function Add-SampleGradient {
    param(
        [int] $X, [int] $Y, [int] $Width, [int] $Height,
        [Color] $From, [Color] $To, [single] $Angle
    )
    $area = [Rectangle]::new($X, $Y, $Width, $Height)
    $wash = [LinearGradientBrush]::new($area, $From, $To, $Angle)
    try { $page.FillRectangle($wash, $area) }
    finally { $wash.Dispose() }
}

function Add-SampleGrain {
    # Tile a small transparent texture instead of processing every page pixel.
    $tile = [Bitmap]::new(257, 211)
    $texture = [Graphics]::FromImage($tile)
    $fleck = [SolidBrush]::new([Color]::FromArgb(9, 0, 0, 0))
    try {
        for ($i = 0; $i -lt 2400; $i++) {
            $texture.FillRectangle($fleck, $random.Next(257), $random.Next(211), 2, 1)
        }
        $texture.Flush()
        $grain = [TextureBrush]::new($tile)
        try { $page.FillRectangle($grain, 0, 0, 1510, 2010) }
        finally { $grain.Dispose() }
    } finally {
        $fleck.Dispose()
        $texture.Dispose()
        $tile.Dispose()
    }
}

# Keep the printable fields in a standard PNG text chunk. The browser can
# reprint the warehouse sheet from scratch, including after another edit.
function Save-PickList {
    param([Bitmap]$Bitmap, [string]$Destination)
    $fields = [ordered]@{ version = 1; worn = $Damaged.IsPresent; operator = $operatorName; rows = $items }
    $json = ConvertTo-Json -InputObject $fields -Compress -Depth 4
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $chunk = [Text.Encoding]::ASCII.GetBytes('tEXtPortablePickList' + [char]0 + $encoded)
    $crc = 4294967295L
    foreach ($octet in $chunk) {
        $crc = $crc -bxor $octet
        for ($bit = 0; $bit -lt 8; $bit++) {
            if ($crc -band 1) { $crc = ($crc -shr 1) -bxor 3988292384L }
            else { $crc = $crc -shr 1 }
        }
    }
    $length = [BitConverter]::GetBytes([int]($chunk.Length - 4))
    $checksum = [BitConverter]::GetBytes([uint32]($crc -bxor 4294967295L))
    [Array]::Reverse($length)
    [Array]::Reverse($checksum)
    $png = [IO.MemoryStream]::new()
    try {
        $Bitmap.Save($png, [ImageFormat]::Png)
        $source = $png.ToArray()
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
        $outFile = [IO.File]::Create($Destination)
        try {
            # Signature and IHDR occupy the first 33 bytes.
            $outFile.Write($source, 0, 33)
            $outFile.Write($length, 0, 4)
            $outFile.Write($chunk, 0, $chunk.Length)
            $outFile.Write($checksum, 0, 4)
            $outFile.Write($source, 33, $source.Length - 33)
        } finally { $outFile.Dispose() }
    } finally { $png.Dispose() }
    Write-Output $Destination
}

$random = [Random]::new(472)
$image = [Bitmap]::new(1600, 2100, [PixelFormat]::Format24bppRgb)
$image.SetResolution(200, 200)
$page = [Graphics]::FromImage($image)
$format = [StringFormat]::GenericTypographic
try {
    $page.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $page.SmoothingMode = [SmoothingMode]::AntiAlias
    $page.Clear([Color]::FromArgb(217, 218, 217))
    $page.TranslateTransform(800, 1050)
    $page.RotateTransform($(if ($Damaged) { -1.7 } else { -0.6 }))
    $page.TranslateTransform(-755, -1005)

    # Paper edges, scanner shading and a small shadow on the backing surface.
    for ($i = 12; $i -ge 0; $i -= 2) {
        Add-SampleShade (5 - $i) (8 - $i) (1510 + 2 * $i) (2010 + 2 * $i) 8
    }
    Add-SampleGradient 0 0 1510 2010 ([Color]::FromArgb(247, 247, 245)) ([Color]::White) 8
    $clear = [Color]::FromArgb(0, 0, 0, 0)
    Add-SampleGradient 0 0 64 2010 ([Color]::FromArgb(23, 0, 0, 0)) $clear 0
    Add-SampleGradient 0 1930 1510 80 $clear ([Color]::FromArgb(13, 0, 0, 0)) 90

    Write-SampleText 'CAMPIONE SINTETICO' 108 98 31 -Bold -Gray 72
    Write-SampleText 'MAGAZZINO 04' 1160 98 31 -Bold -Gray 72
    Write-SampleText 'Distinta di prelievo' 104 169 96 -Family 'Georgia' -Bold
    Add-SampleShade 108 313 1294 5 205

    Write-SampleText 'Numero lista' 108 365 33 -Gray 75
    Write-SampleText 'Data' 605 365 33 -Gray 75
    Write-SampleText 'Zona' 1060 365 33 -Gray 75
    Write-SampleText 'DP-0472' 108 425 43 -Bold
    Write-SampleText '12/03/2026' 605 425 43 -Bold
    Write-SampleText 'Settore B' 1060 425 43 -Bold
    Add-SampleShade 108 526 1294 2 85

    Write-SampleText 'Operatore' 108 579 36 -Gray 70
    $operatorName = 'UMBERTO ROSSI'
    Write-SampleText $operatorName 108 650 64 -Bold

    Add-SampleShade 108 813 1294 104 30
    Add-SampleShade 108 813 1294 3 160
    $columns = @(148, 609, 916, 1184)
    $headers = @('Articolo', 'Codice', 'Quantita', 'Scaffale')
    $items = @(
        @('Carta',  'CA104', '12', 'A12'),
        @('Nastro', 'NA208', '6',  'B07'),
        @('Buste',  'BU315', '8',  'C03')
    )
    for ($col = 0; $col -lt $columns.Count; $col++) {
        Write-SampleText $headers[$col] $columns[$col] 843 37 -Bold
    }
    for ($row = 0; $row -lt $items.Count; $row++) {
        $top = 917 + 141 * $row
        Add-SampleShade 108 $top 1294 2 105
        for ($col = 0; $col -lt $columns.Count; $col++) {
            Write-SampleText $items[$row][$col] $columns[$col] ($top + 45) 43
        }
    }
    Add-SampleShade 108 1340 1294 3 160

    Write-SampleText 'Note di prelievo' 108 1456 40 -Bold
    Write-SampleText 'Riunire i materiali in un solo collo.' 108 1540 38
    Add-SampleShade 108 1610 1294 2 56
    Add-SampleShade 108 1710 1294 2 56
    Add-SampleShade 108 1836 1294 3 120
    Write-SampleText 'Uso dimostrativo' 108 1876 31 -Gray 75
    Write-SampleText 'Pagina 1 di 1' 1212 1876 31 -Gray 75

    # A shallow fold runs through the middle row. Fine streaks cross ink and paper.
    Add-SampleGradient 0 1074 1510 46 $clear ([Color]::FromArgb(26, 0, 0, 0)) 90
    Add-SampleShade 0 1120 1510 2 38
    Add-SampleGradient 0 1122 1510 27 ([Color]::FromArgb(33, 255, 255, 255)) ([Color]::FromArgb(0, 255, 255, 255)) 90
    Add-SampleShade 417 126 2 1615 14
    Add-SampleShade 1148 340 1 1522 19
    Add-SampleGrain
    for ($i = 0; $i -lt 125; $i++) {
        Add-SampleShade ($random.Next(1506)) ($random.Next(2006)) ($random.Next(1, 4)) ($random.Next(1, 4)) ($random.Next(22, 84))
    }

    if ($Damaged) {
        # Simulate a used sheet with an uneven lamp, scanner streaks and a second fold.
        Add-SampleGradient 0 0 1510 2010 ([Color]::FromArgb(74, 73, 65, 53)) $clear 33
        Add-SampleGradient 0 0 130 2010 ([Color]::FromArgb(105, 49, 38, 24)) $clear 0
        Add-SampleGradient 1220 0 290 2010 $clear ([Color]::FromArgb(47, 55, 42, 30)) 0
        Add-SampleGradient 0 650 1510 40 $clear ([Color]::FromArgb(56, 0, 0, 0)) 90
        Add-SampleGradient 0 690 1510 32 ([Color]::FromArgb(126, 255, 255, 255)) ([Color]::FromArgb(0, 255, 255, 255)) 90
        Add-SampleGradient 0 1160 1510 160 ([Color]::FromArgb(80, 240, 237, 230)) $clear 0
        foreach ($x in 250, 422, 663, 940, 1220) { Add-SampleShade $x 52 2 1910 38 }
        for ($i = 0; $i -lt 1600; $i++) {
            Add-SampleShade ($random.Next(1500)) ($random.Next(2000)) ($random.Next(1, 7)) ($random.Next(1, 5)) ($random.Next(10, 91))
        }
    }
    $destination = [IO.Path]::GetFullPath($OutputPath)
    if ($LargePage) {
        # A small slip on a 35.8 MP flatbed. No embedded fields or template.
        $copy = [Bitmap]::new(5100, 7020, [PixelFormat]::Format24bppRgb)
        $scanner = [Graphics]::FromImage($copy)
        try {
            $page.Flush()
            $scanner.Clear([Color]::FromArgb(218, 220, 217))
            $scanner.DrawImageUnscaled($image, 2160, 3150)
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
            $copy.Save($destination, [ImageFormat]::Png)
            Write-Output $destination
        } finally {
            $scanner.Dispose()
            $copy.Dispose()
        }
        return
    }
    if ($Damaged) {
        $copy = [Bitmap]::new(960, 1260)
        $scanner = [Graphics]::FromImage($copy)
        try {
            $scanner.InterpolationMode = [InterpolationMode]::HighQualityBicubic
            $scanner.DrawImage($image, 0, 0, 960, 1260)
            Save-PickList $copy $destination
        } finally {
            $scanner.Dispose()
            $copy.Dispose()
        }
        return
    }
    Save-PickList $image $destination
} finally {
    $format.Dispose()
    $page.Dispose()
    $image.Dispose()
}
