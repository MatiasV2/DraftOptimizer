[CmdletBinding()]
param(
    [string]$IdentityName = 'MattPublisher.DraftOptimizer',
    [string]$Publisher = 'CN=59AED0A7-0E86-4AD7-AC9B-E2A187A9F399',
    [string]$PublisherDisplayName = 'MattPublisher',
    [Parameter(Mandatory)][string]$PackageVersion,
    [string]$OutputDirectory,
    [switch]$ValidationOnly
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'artifacts/store' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($IdentityName -notmatch '^[a-zA-Z0-9.-]{3,50}$') { throw 'Invalid Package/Identity/Name.' }
if (!$Publisher.StartsWith('CN=') -or [string]::IsNullOrWhiteSpace($PublisherDisplayName)) { throw 'Use the exact Publisher and PublisherDisplayName from Partner Center.' }
if ($PackageVersion -notmatch '^\d+\.\d+\.\d+\.0$') { throw 'Store versions must have four components and end in .0, for example 0.2.0.0.' }
$version = [version]$PackageVersion
if ($version.Major -lt 1 -and $version.Minor -eq 0 -and $version.Build -eq 0) { throw 'Version must be greater than 0.0.0.0.' }
if (@($version.Major,$version.Minor,$version.Build) | Where-Object { $_ -gt 65535 }) { throw 'Version components cannot exceed 65535.' }
if (!$ValidationOnly -and ($IdentityName -eq 'DraftOptimizer.LocalValidation' -or $Publisher -eq 'CN=DraftOptimizerLocalValidation')) { throw 'Validation identity cannot be submitted to the Store.' }
$makeAppx = Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makeappx.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$makeAppx) { throw 'Install the Windows 10/11 SDK (MakeAppx x64).' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
# A fresh stage prevents obsolete binaries from entering later packages.
$stage = Join-Path $OutputDirectory ('stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
& dotnet publish (Join-Path $repoRoot 'DraftOptimizer.Wpf/DraftOptimizer.Wpf.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:PublishTrimmed=false "-p:Version=$($version.Major).$($version.Minor).$($version.Build)" -o $stage
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
foreach ($file in @('DraftOptimizer.exe','DraftOptimizer.dll','DraftOptimizer.Core.dll','coreclr.dll','Data/current-patch.json')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $file))) { throw "Missing file: $file" }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Assets') -Destination $stage -Recurse
[xml]$manifest = Get-Content (Join-Path $PSScriptRoot 'Package.appxmanifest') -Raw
$manifest.Package.Identity.SetAttribute('Name', $IdentityName)
$manifest.Package.Identity.SetAttribute('Publisher', $Publisher)
$manifest.Package.Identity.SetAttribute('Version', $PackageVersion)
$manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
$manifest.Save((Join-Path $stage 'AppxManifest.xml'))
$suffix = if ($ValidationOnly) { '-VALIDATION-ONLY' } else { '' }
$package = Join-Path $OutputDirectory "DraftOptimizer-$PackageVersion-x64$suffix.msix"
& $makeAppx.FullName pack /d $stage /p $package /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx validation/packaging failed.' }
$hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $([IO.Path]::GetFileName($package))" | Set-Content "$package.sha256" -Encoding ascii
Write-Host "Unsigned MSIX generated: $package"
Write-Host 'For Partner Center upload only. This package is not signed for direct installation.'
