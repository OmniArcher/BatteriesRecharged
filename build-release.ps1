# Builds the release zip: release\BatteriesRecharged-<version>.zip, laid out to extract into the SPT folder.
# The build also deploys to the SPT folder, so close the game, launcher and server first.
param([string]$SptDir = "D:\Spt")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

foreach ($p in "BatteriesRecharged.Client", "BatteriesRecharged.Fika.Client", "BatteriesRecharged.Server") {
    # No debug info, and mapped source paths: the DLLs must not hold folder names from this computer.
    dotnet build $p -c Release --nologo -v quiet --no-incremental -p:SptDir="$SptDir" -p:DebugType=none -p:DebugSymbols=false -p:PathMap="$PSScriptRoot=/src"
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $p" }
}

$version = ([xml](Get-Content BatteriesRecharged.Client\BatteriesRecharged.Client.csproj)).Project.PropertyGroup.Version
$stage = "release\stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$plugin = New-Item -ItemType Directory -Force "$stage\BepInEx\plugins\BatteriesRecharged"
$server = New-Item -ItemType Directory -Force "$stage\SPT_Runtime\user\mods\BatteriesRecharged"

Copy-Item BatteriesRecharged.Client\bin\Release\netstandard2.1\BatteriesRecharged.Client.dll $plugin
Copy-Item BatteriesRecharged.Fika.Client\bin\Release\netstandard2.1\BatteriesRecharged.Fika.dll $plugin
Copy-Item Art\Unity\Bundles\batteriesrecharged.bundle $plugin
Copy-Item Art\Sound\beep2.mp3 $plugin
Copy-Item BatteriesRecharged.Server\bin\Release\net10.0\BatteriesRecharged.Server.dll $server
Copy-Item BatteriesRecharged.Server\config.json $server   # the source config, not the installed one with your values
Copy-Item LICENSE, README.md, CHANGELOG.md $server

$zip = "release\BatteriesRecharged-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
& "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $stage BepInEx SPT_Runtime
if ($LASTEXITCODE -ne 0) { throw "Zip failed" }
& "$env:SystemRoot\System32\tar.exe" -t -f $zip
Get-FileHash $zip -Algorithm SHA256 | ForEach-Object { "SHA256 $($_.Hash)  $zip" }
