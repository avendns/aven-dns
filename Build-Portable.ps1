[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RuntimeRoot,
    [Parameter(Mandatory)][string]$Destination,
    [string]$PackageSource
)

$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath $RuntimeRoot).Path
$destinationPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $destinationPath) {
    throw 'Choose a new destination directory.'
}

$version = '10.0.16'
$core = Join-Path $runtime "shared/Microsoft.NETCore.App/$version"
$desktop = Join-Path $runtime "shared/Microsoft.WindowsDesktop.App/$version"
$hostRuntime = Join-Path $runtime "host/fxr/$version"
$license = Join-Path $runtime 'LICENSE.txt'
$notices = Join-Path $runtime 'ThirdPartyNotices.txt'
foreach ($file in @(($core + '/coreclr.dll'), ($desktop + '/PresentationFramework.dll'),
        ($hostRuntime + '/hostfxr.dll'), $license, $notices)) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "The x64 Microsoft runtime layout must include $file"
    }
}
$project = Join-Path $PSScriptRoot 'Nexus.Dns.csproj'
$config = Join-Path $PSScriptRoot 'NuGet.Config'
Push-Location -LiteralPath $PSScriptRoot
try {
    $restore = @('restore', $project, '--configfile', $config, '--locked-mode')
    if ($PackageSource) { $restore += @('--source', $PackageSource) }
    dotnet @restore
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet publish $project -c Release --no-restore -o $destinationPath -p:DebugType=None -p:AppHostRelativeDotNet=runtime
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $root = Join-Path $destinationPath 'runtime'
    $hostFolder = New-Item -ItemType Directory -Path (Join-Path $root 'host/fxr') -Force
    $coreFolder = New-Item -ItemType Directory -Path (Join-Path $root 'shared/Microsoft.NETCore.App') -Force
    $desktopFolder = New-Item -ItemType Directory -Path (Join-Path $root 'shared/Microsoft.WindowsDesktop.App') -Force
    Copy-Item -LiteralPath $hostRuntime -Destination $hostFolder.FullName -Recurse
    Copy-Item -LiteralPath $core -Destination $coreFolder.FullName -Recurse
    Copy-Item -LiteralPath $desktop -Destination $desktopFolder.FullName -Recurse
    Copy-Item -LiteralPath $license, $notices -Destination $root
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Network-Usage.md'), (Join-Path $PSScriptRoot 'THIRD-PARTY-MIT.txt') -Destination $destinationPath
}
finally { Pop-Location }
