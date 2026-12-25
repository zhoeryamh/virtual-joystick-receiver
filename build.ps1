# Builds the receiver with the C# compiler included in Windows.
# The first run downloads the ViGEm client library from nuget.org into .\lib.
$ErrorActionPreference = 'Stop'

$version = '1.21.256'
$sha256 = 'FF460031B33E0882CD1166FE2D072D0FE97578480C61ED85DCCFA6C930FDB55E'
$lib = Join-Path $PSScriptRoot 'lib'
$bin = Join-Path $PSScriptRoot 'bin'
$dll = Join-Path $lib 'Nefarius.ViGEm.Client.dll'
$exe = Join-Path $bin 'id.my.hzed-group.virtual-joystick-receiver.exe'

if (-not (Test-Path $dll)) {
    New-Item -ItemType Directory -Force $lib | Out-Null
    $package = Join-Path $lib 'vigem-client.zip'
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/nefarius.vigem.client/$version/nefarius.vigem.client.$version.nupkg" -OutFile $package
    if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $sha256) {
        Remove-Item $package
        throw 'The downloaded package does not match the expected checksum.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($package)
    try {
        $entry = $zip.GetEntry('lib/netstandard2.0/Nefarius.ViGEm.Client.dll')
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dll, $true)
    } finally {
        $zip.Dispose()
    }
    Remove-Item $package
}

$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$netstandard = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\netstandard" -Recurse -Filter netstandard.dll | Select-Object -First 1).FullName

New-Item -ItemType Directory -Force $bin | Out-Null
& "$framework\csc.exe" /nologo /warnaserror /platform:x64 /target:exe `
    "/out:$exe" "/win32icon:$PSScriptRoot\icon.ico" "/reference:$dll" "/reference:$netstandard" `
    "$PSScriptRoot\Receiver.cs" "$PSScriptRoot\UsbForwarding.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Copy-Item $dll $bin -Force
Write-Host "Built $exe"
