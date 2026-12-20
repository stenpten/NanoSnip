[CmdletBinding()]
param(
    [Alias('OutDir', 'Output')]
    [string]$OutputDir,
    [string]$Version = '1.2.0',
    [switch]$Package,
    [switch]$Test,
    [switch]$Offline,
    [switch]$Integration
)

$ErrorActionPreference = 'Stop'
$number = '(?:0|[1-9][0-9]*)'
$pre = "(?:$number|[0-9]*[A-Za-z-][A-Za-z0-9-]*)"
$meta = '[A-Za-z0-9-]+'
if ($Version -cnotmatch "^$number\.$number\.$number(?:-$pre(?:\.$pre)*)?(?:\+$meta(?:\.$meta)*)?\z") {
    throw 'Use a SemVer version without the v prefix, e.g. 1.2.0 or 1.2.0-rc.1.'
}
if (-not $OutputDir) { $OutputDir = Join-Path $PSScriptRoot 'dist' }
$OutputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
$go = 'C:\Program Files\Go\bin\go.exe'
if (-not (Test-Path -LiteralPath $go)) { $go = (Get-Command go.exe).Source }
function Assert-BuildSuccess([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed with exit code $LASTEXITCODE" }
}

$oldProfile = $env:APPDATA
$oldCache = $env:GOCACHE
$oldEditor = $env:NANOSNIP_TEST_EDITOR
Push-Location $PSScriptRoot
try {
    $env:GOCACHE = Join-Path $PSScriptRoot 'obj\go-cache'
    $common = @('-c','Release','-warnaserror','-p:TargetPlatformDisplayName=Windows',
        "-p:Version=$Version", "-p:InformationalVersion=$Version", '-p:IncludeSourceRevisionInInformationalVersion=false')
    # SDK single-file publishing only needs the matching ILLink pack here.
    if (-not $PSBoundParameters.ContainsKey('Offline')) {
        $packs = dotnet msbuild NanoSnip.csproj -p:TargetPlatformDisplayName=Windows -getItem:KnownILLinkPack
        Assert-BuildSuccess 'Locate SDK packs'
        $pack = ($packs | Out-String | ConvertFrom-Json).Items.KnownILLinkPack |
            Where-Object TargetFramework -eq 'net8.0' | Select-Object -First 1
        $cache = $env:NUGET_PACKAGES
        if (-not $cache) { $cache = Join-Path $HOME '.nuget\packages' }
        if ($pack) {
            $Offline = Test-Path -LiteralPath (Join-Path $cache "microsoft.net.illink.tasks\$($pack.ILLinkPackVersion)\.nupkg.metadata")
        }
    }
    if ($Offline) {
        $env:APPDATA = Join-Path $PSScriptRoot 'obj\profile'
        $offlineConfig = Join-Path $PSScriptRoot 'obj\offline.config'
        [IO.Directory]::CreateDirectory((Split-Path $offlineConfig)) | Out-Null
        [IO.File]::WriteAllText($offlineConfig, '<configuration><packageSources><clear /></packageSources></configuration>')
        $common += "-p:RestoreConfigFile=$offlineConfig"
    }
    if ($Test -or $Integration) {
        dotnet build tests\NanoSnip.Tests.csproj @common
        Assert-BuildSuccess 'Build tests'
        & .\tests\bin\Release\net8.0-windows\NanoSnip.Tests.exe
        Assert-BuildSuccess 'Editor tests'
    }
    dotnet publish NanoSnip.csproj @common -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o $OutputDir
    Assert-BuildSuccess 'Publish Editor'
    Set-Location (Join-Path $PSScriptRoot 'host')
    & $go build -trimpath "-ldflags=-H=windowsgui -s -w -X main.appVersion=$Version" -o (Join-Path $OutputDir 'NanoSnip.exe') .
    Assert-BuildSuccess 'Build Host'
    if ($Test -or $Integration) {
        & $go vet ./...
        Assert-BuildSuccess 'Go vet'
        if ($Integration) { $env:NANOSNIP_TEST_EDITOR = Join-Path $OutputDir 'NanoSnip.Editor.exe' }
        else { $env:NANOSNIP_TEST_EDITOR = $null }
        & $go test -count=1 -v ./...
        Assert-BuildSuccess 'Host tests'
    }
    Write-Host "Built $OutputDir\NanoSnip.exe and NanoSnip.Editor.exe"
    if ($Package) {
        $name = "NanoSnip-v$Version-win-x64.zip"
        $archive = Join-Path $OutputDir $name
        $files = @((Join-Path $OutputDir 'NanoSnip.exe'), (Join-Path $OutputDir 'NanoSnip.Editor.exe'))
        Compress-Archive -LiteralPath $files -DestinationPath $archive -Force
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText((Join-Path $OutputDir 'SHA256SUMS.txt'), "$hash  $name" + [Environment]::NewLine)
        Write-Host "Packaged $archive and SHA256SUMS.txt"
    }
}
finally {
    Pop-Location
    $env:APPDATA = $oldProfile
    $env:GOCACHE = $oldCache
    $env:NANOSNIP_TEST_EDITOR = $oldEditor
}
