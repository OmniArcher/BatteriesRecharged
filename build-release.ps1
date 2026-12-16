# Builds the release zips, laid out to extract into the SPT folder:
#   release\BatteriesRecharged-<version>-SPT4.1.x.zip
#   release\BatteriesRecharged-<version>-SPT4.0.x.zip   (no Fika DLL)
# The builds also deploy to both SPT folders, so close the game, launcher and server first.
# -Spt40Dir "" builds only the 4.1 zip.
param([string]$SptDir = "D:\Spt", [string]$Spt40Dir = "D:\SPT4.0")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$version = ([xml](Get-Content BatteriesRecharged.Client\BatteriesRecharged.Client.csproj)).Project.PropertyGroup.Version

function Build-Zip([string]$Label, [string]$Dir, [string]$BinName, [string]$ServerFramework, [string]$ServerRoot, [string[]]$Projects, [string[]]$Extra) {
    foreach ($p in $Projects) {
        # No debug info, and mapped source paths: the DLLs must not hold folder names from this computer.
        dotnet build $p -c Release --nologo -v quiet --no-incremental -p:SptDir="$Dir" -p:DebugType=none -p:DebugSymbols=false -p:PathMap="$PSScriptRoot=/src" @Extra | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $p ($Label)" }
    }

    $stage = "release\stage"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    $plugin = New-Item -ItemType Directory -Force "$stage\BepInEx\plugins\BatteriesRecharged"
    $server = New-Item -ItemType Directory -Force "$stage\$ServerRoot\user\mods\BatteriesRecharged"

    Copy-Item "BatteriesRecharged.Client\$BinName\Release\netstandard2.1\BatteriesRecharged.Client.dll" $plugin
    if ($Projects -contains "BatteriesRecharged.Fika.Client") {
        Copy-Item "BatteriesRecharged.Fika.Client\$BinName\Release\netstandard2.1\BatteriesRecharged.Fika.dll" $plugin
    }
    if ($Projects -contains "BatteriesRecharged.ThatsLit.Client") {
        Copy-Item "BatteriesRecharged.ThatsLit.Client\$BinName\Release\netstandard2.1\BatteriesRecharged.ThatsLit.dll" $plugin
    }
    Copy-Item Art\Unity\Bundles\batteriesrecharged.bundle $plugin
    Copy-Item Art\Sound\beep2.mp3 $plugin
    Copy-Item "BatteriesRecharged.Server\$BinName\Release\$ServerFramework\BatteriesRecharged.Server.dll" $server
    Copy-Item BatteriesRecharged.Server\config.json $server   # the source config, not the installed one with your values
    Copy-Item BatteriesRecharged.Server\devices.json $server
    Copy-Item LICENSE, README.md, CHANGELOG.md $server

    $zip = "release\BatteriesRecharged-$version-SPT$Label.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    & "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $stage BepInEx $ServerRoot
    if ($LASTEXITCODE -ne 0) { throw "Zip failed ($Label)" }
    & "$env:SystemRoot\System32\tar.exe" -t -f $zip | Out-Host
    Get-FileHash $zip -Algorithm SHA256 | ForEach-Object { "SHA256 $($_.Hash)  $zip" } | Out-Host
}

Build-Zip "4.1.x" $SptDir "bin" "net10.0" "SPT_Runtime" @("BatteriesRecharged.Client", "BatteriesRecharged.Fika.Client", "BatteriesRecharged.ThatsLit.Client", "BatteriesRecharged.Server") @()
if ($Spt40Dir) {
    Build-Zip "4.0.x" $Spt40Dir "bin40" "net9.0" "SPT" @("BatteriesRecharged.Client", "BatteriesRecharged.Server") @("-p:Spt40=true")
}
