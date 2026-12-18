param(
    [string]$Version = "",
    [string]$SimHubPath = ""
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot 'Directory.Build.props'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content -LiteralPath $propsPath
    $Version = $propsXml.Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = '1.0.0'
    }
}

$pluginProj = Join-Path $repoRoot 'src\ToneAlerts.Plugin\ToneAlerts.Plugin.csproj'

Write-Host "Building ToneAlerts v$Version (Release)..."
$buildArgs = @('build', $pluginProj, '-c', 'Release', "-p:Version=$Version")
if (-not [string]::IsNullOrWhiteSpace($SimHubPath)) {
    $buildArgs += "-p:SimHubPath=$SimHubPath"
}
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outDir = Join-Path $repoRoot 'src\ToneAlerts.Plugin\bin\Release\net48'
$distDir = Join-Path $repoRoot 'dist'
$stageDir = Join-Path $distDir "ToneAlerts-v$Version"
$zipPath = Join-Path $distDir "ToneAlerts-v$Version.zip"

if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$filesToPackage = @(
    (Join-Path $outDir 'ToneAlerts.Plugin.dll'),
    (Join-Path $outDir 'ToneAlerts.Core.dll'),
    (Join-Path $outDir 'NAudio.Core.dll'),
    (Join-Path $outDir 'NAudio.Wasapi.dll'),
    (Join-Path $repoRoot 'LICENSE')
)

foreach ($f in $filesToPackage) {
    if (-not (Test-Path -LiteralPath $f)) {
        throw "Required release artifact missing: $f"
    }
    Copy-Item -LiteralPath $f -Destination $stageDir
}

$readmePath = Join-Path $repoRoot 'README.md'
if (Test-Path -LiteralPath $readmePath) {
    Copy-Item -LiteralPath $readmePath -Destination $stageDir
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -LiteralPath $stageDir -Recurse -Force

Write-Host ""
Write-Host "Release archive created:"
Write-Host "  $zipPath"
