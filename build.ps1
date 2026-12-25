# Membuat PengukurSize.exe dan PengukurSize-Setup.exe (installer) memakai compiler C# bawaan Windows (tidak perlu instal apa pun).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$ico = Join-Path $src 'app.ico'

if (-not (Test-Path $ico)) {
    # Ikon: folder dengan tiga batang ukuran, digambar per resolusi lalu digabung jadi .ico
    Add-Type -AssemblyName System.Drawing
    $images = foreach ($s in 16, 24, 32, 48, 256) {
        $bmp = New-Object System.Drawing.Bitmap $s, $s
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $u = $s / 16.0
        $back = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(217, 154, 32))
        $front = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 206, 84))
        $ink = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(74, 48, 0))
        $g.FillRectangle($back, [single]($u * 1), [single]($u * 2), [single]($u * 6), [single]($u * 3))
        $g.FillRectangle($front, [single]($u * 1), [single]($u * 4), [single]($u * 14), [single]($u * 10))
        $g.FillRectangle($ink, [single]($u * 3), [single]($u * 6), [single]($u * 10), [single]($u * 1.4))
        $g.FillRectangle($ink, [single]($u * 3), [single]($u * 8.5), [single]($u * 6.5), [single]($u * 1.4))
        $g.FillRectangle($ink, [single]($u * 3), [single]($u * 11), [single]($u * 3.5), [single]($u * 1.4))
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
    }
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($i in $images) {
        $dim = [byte]($i.Size % 256)
        $w.Write($dim); $w.Write($dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i.Data.Length); $w.Write([uint32]$offset)
        $offset += $i.Data.Length
    }
    foreach ($i in $images) { $w.Write([byte[]]$i.Data) }
    [System.IO.File]::WriteAllBytes($ico, $out.ToArray())
}

$net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe = Join-Path $root 'PengukurSize.exe'
$running = Get-Process PengukurSize -ErrorAction SilentlyContinue
if ($running) { & $exe --keluar; $running | Wait-Process -Timeout 10 } # file .exe terkunci selama aplikasi berjalan
$common = '/nologo', '/codepage:65001', '/target:winexe', '/platform:x64', '/unsafe', '/optimize', '/warn:4',
    "/win32icon:$ico", "/win32manifest:$src\app.manifest",
    '/r:System.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    "/r:$net\System.Xaml.dll", "/r:$net\WPF\WindowsBase.dll", "/r:$net\WPF\PresentationCore.dll", "/r:$net\WPF\PresentationFramework.dll"

& "$net\csc.exe" $common "/out:$exe" "/resource:$src\ui.xaml,ui.xaml" "/resource:$ico,app.ico" `
    "$src\Product.cs" "$src\Scanner.cs" "$src\Shell.cs" "$src\App.cs" "$src\Tray.cs" "$src\Uninstall.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build aplikasi gagal.' }

$setup = Join-Path $root 'PengukurSize-Setup.exe'
& "$net\csc.exe" $common "/out:$setup" "/resource:$src\setup.xaml,setup.xaml" "/resource:$exe,PengukurSize.exe" `
    "$src\Product.cs" "$src\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build installer gagal.' }
Write-Host "Jadi: $exe"
Write-Host "Jadi: $setup"
