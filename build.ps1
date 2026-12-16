$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$dll = Join-Path $dir "Nefarius.ViGEm.Client.dll"

if (-not (Test-Path $dll)) {
    Write-Host "Downloading Nefarius.ViGEm.Client 1.21.256..."
    $ProgressPreference = "SilentlyContinue"
    $nupkg = Join-Path $env:TEMP "nefarius.vigem.client.1.21.256.zip"
    Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/nefarius.vigem.client/1.21.256/nefarius.vigem.client.1.21.256.nupkg" -OutFile $nupkg -UseBasicParsing
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($nupkg)
    $entry = $zip.GetEntry("lib/netstandard2.0/Nefarius.ViGEm.Client.dll")
    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dll, $true)
    $zip.Dispose()
    Remove-Item $nupkg -Force -ErrorAction SilentlyContinue
}

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

& $csc /nologo /target:exe /platform:x64 /optimize+ `
    /out:"$dir\PhonePedals.exe" `
    /reference:"$dll" `
    /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\netstandard.dll" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Net.Http.dll `
    /resource:"$dir\index.html",index.html `
    /resource:"$dll",Nefarius.ViGEm.Client.dll `
    "$dir\Program.cs"

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Built standalone $dir\PhonePedals.exe"
