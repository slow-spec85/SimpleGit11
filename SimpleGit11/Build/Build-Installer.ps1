#Requires -Version 5.1

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CoreDirectory,
    [Parameter(Mandatory)][string]$ReleaseVersion,
    [string]$InstallerVersion,
    [switch]$AcceptWixEula
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')

if (-not $AcceptWixEula) {
    throw 'Read https://docs.firegiant.com/wix/osmf/ and explicitly pass -AcceptWixEula.'
}
[string]$version = Get-InstallerVersion -ReleaseVersion $ReleaseVersion -Override $InstallerVersion
$CoreDirectory = [IO.Path]::GetFullPath($CoreDirectory)
[string]$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
[string]$artifactDirectory = Join-Path $repositoryRoot 'artifacts'
[string]$staging = Join-Path $artifactDirectory '.installer-staging-win-x64'
Assert-NoReparsePointsInTree -Path $CoreDirectory -Root $repositoryRoot | Out-Null
[string]$coreVersion = ((Get-Item -LiteralPath (Join-Path $CoreDirectory 'SimpleGit11.exe')).VersionInfo.ProductVersion -split '\+', 2)[0]
if ($coreVersion -ne $ReleaseVersion) { throw "Core payload version $coreVersion does not match $ReleaseVersion." }
Remove-DirectoryUnderRoot -Path $staging -Root $repositoryRoot
New-Item -ItemType Directory -Path $staging | Out-Null
[string]$sshDirectory = Join-Path $staging 'Ssh'
New-Item -ItemType Directory -Path $sshDirectory | Out-Null

Write-Host 'Building the optional SSH component...'
[string]$pluginProject = Join-Path $repositoryRoot 'SimpleGit11.Plugin.Ssh\SimpleGit11.Plugin.Ssh.csproj'
& dotnet build $pluginProject -c Release -p:Platform=x64 "-p:MinVerVersionOverride=$ReleaseVersion" | Out-Host
if ($LASTEXITCODE -ne 0) { throw "SSH build failed: $LASTEXITCODE" }
[string]$pluginOutput = Join-Path $repositoryRoot 'SimpleGit11.Plugin.Ssh\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Plugin'
Assert-NoReparsePointsInTree -Path $pluginOutput -Root $repositoryRoot | Out-Null
[string]$pluginManifestPath = Join-Path $pluginOutput 'plugin.json'
$pluginManifest = Get-Content -LiteralPath $pluginManifestPath -Raw | ConvertFrom-Json
if ($pluginManifest.version -ne $ReleaseVersion) {
    throw "SSH plugin version $($pluginManifest.version) does not match application version $ReleaseVersion."
}
foreach ($file in @('plugin.json', 'SimpleGit11.Plugin.Ssh.dll', 'SimpleGit11.Plugin.Ssh.deps.json', 'Renci.SshNet.dll', 'BouncyCastle.Cryptography.dll', 'Microsoft.Extensions.Logging.Abstractions.dll')) {
    Copy-Item -LiteralPath (Join-Path $pluginOutput $file) -Destination $sshDirectory
}
& (Join-Path $PSScriptRoot 'Collect-ReleaseLicenses.ps1') `
    -RepositoryRoot $repositoryRoot `
    -ProjectAssetsPath (Join-Path $repositoryRoot 'SimpleGit11.Plugin.Ssh\obj\project.assets.json') `
    -SourceComponentsPath (Join-Path $PSScriptRoot 'SourceComponents.json') `
    -PublishedDirectory $sshDirectory -Plugin
foreach ($plugin in @('Ai', 'ChatGpt')) {
    $assembly = "SimpleGit11.Plugin.$plugin"
    $project = Join-Path $repositoryRoot "$assembly\$assembly.csproj"
    & dotnet build $project -c Release -p:Platform=x64 "-p:MinVerVersionOverride=$ReleaseVersion" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$plugin build failed: $LASTEXITCODE" }
    $source = Join-Path $repositoryRoot "$assembly\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Plugin"
    Assert-NoReparsePointsInTree -Path $source -Root $repositoryRoot | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw | ConvertFrom-Json
    if ($manifest.version -ne $ReleaseVersion) { throw "$plugin plugin version does not match $ReleaseVersion." }
    $destination = Join-Path $staging $plugin
    New-Item -ItemType Directory -Path $destination | Out-Null
    foreach ($file in @('plugin.json', "$assembly.dll", "$assembly.deps.json")) {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $destination
    }
}
[string]$payload = Join-Path $staging 'Payload.wxs'
Write-InstallerPayload -CoreDirectory $CoreDirectory -SshDirectory $sshDirectory -AiDirectory (Join-Path $staging Ai) -ChatGptDirectory (Join-Path $staging ChatGpt) -OutputPath $payload -RepositoryRoot $repositoryRoot

[string]$installerProject = Join-Path $repositoryRoot 'SimpleGit11.Setup\Msi\SimpleGit11.Setup.Msi.wixproj'
Write-Host "Building MSI $version..."
& dotnet build $installerProject -c Release -p:Platform=x64 `
    "-p:CoreSource=$CoreDirectory" "-p:PayloadFile=$payload" `
    "-p:MsiVersion=$version" "-p:ReleaseVersion=$ReleaseVersion" `
    '-p:AcceptWixEula=true' "-p:OutputPath=$staging\msi\" | Out-Host
if ($LASTEXITCODE -ne 0) { throw "MSI build failed: $LASTEXITCODE" }
[string]$name = "SimpleGit11-$ReleaseVersion-win-x64.msi"
[string]$builtMsi = Join-Path $staging "msi\en-US\$name"
& (Join-Path $PSScriptRoot 'Test-InstallerPackage.ps1') -Path $builtMsi
return $builtMsi
