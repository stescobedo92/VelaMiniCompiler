[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$PublishDirectory,

    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [string]$WixBin
)

$ErrorActionPreference = 'Stop'

$scriptDirectory = Split-Path -Parent $PSCommandPath
. (Join-Path $scriptDirectory 'resolve-wix.ps1')
$WixBin = Resolve-WixToolsetBin -RequestedPath $WixBin -RequiredTools @('candle.exe', 'light.exe', 'heat.exe')
$candle = Join-Path $WixBin 'candle.exe'
$light = Join-Path $WixBin 'light.exe'
$heat = Join-Path $WixBin 'heat.exe'

$sourceDirectory = (Resolve-Path -LiteralPath $PublishDirectory).Path
$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
[System.IO.Directory]::CreateDirectory($outputPath) | Out-Null

$wixSource = Join-Path $scriptDirectory 'vela.wxs'
$wixObject = Join-Path $outputPath 'vela.wixobj'
$runtimeWixSource = Join-Path $outputPath 'vela-runtime.wxs'
$runtimeWixObject = Join-Path $outputPath 'vela-runtime.wixobj'
$msiPath = Join-Path $outputPath "vela-$Version-win-x64.msi"
$runtimeDirectory = Join-Path $sourceDirectory 'runtime'
if (-not (Test-Path -LiteralPath (Join-Path $runtimeDirectory 'Vela.Runtime.csproj') -PathType Leaf)) {
    throw "The staged runtime directory '$runtimeDirectory' is incomplete."
}

& $heat 'dir' $runtimeDirectory '-nologo' '-cg' 'VelaRuntimeComponents' '-dr' 'RUNTIMEFOLDER' '-srd' '-ag' '-sfrag' '-var' 'var.RuntimeDir' '-out' $runtimeWixSource
if ($LASTEXITCODE -ne 0) { throw "heat.exe failed with exit code $LASTEXITCODE." }

& $candle '-nologo' '-arch' 'x64' "-dVersion=$Version" "-dSourceDir=$sourceDirectory" '-out' $wixObject $wixSource
if ($LASTEXITCODE -ne 0) { throw "candle.exe failed for the product source with exit code $LASTEXITCODE." }
& $candle '-nologo' '-arch' 'x64' "-dRuntimeDir=$runtimeDirectory" '-out' $runtimeWixObject $runtimeWixSource
if ($LASTEXITCODE -ne 0) { throw "candle.exe failed with exit code $LASTEXITCODE." }

$adapters = @()
$fragments = @()
foreach ($name in 'ui', 'http', 'grpc', 'sqlite', 'postgres', 'duckdb', 'yaml', 'app') {
    $directory = Join-Path $sourceDirectory "$name-runtime"
    $fragment = Join-Path $outputPath "vela-$name.wxs"
    $object = Join-Path $outputPath "vela-$name.wixobj"
    & $heat 'dir' $directory '-nologo' '-cg' "Vela_${name}_Components" '-dr' 'INSTALLFOLDER' '-ag' '-sfrag' '-var' 'var.AdapterDir' '-out' $fragment
    if ($LASTEXITCODE -ne 0) { throw "heat.exe failed for $name." }
    & $candle '-nologo' '-arch' 'x64' "-dAdapterDir=$directory" '-out' $object $fragment
    if ($LASTEXITCODE -ne 0) { throw "candle.exe failed for $name." }
    $adapters += $object
    $fragments += $fragment
}

& $light '-nologo' '-ext' 'WixUtilExtension' '-out' $msiPath $wixObject $runtimeWixObject @adapters
if ($LASTEXITCODE -ne 0) { throw "light.exe failed with exit code $LASTEXITCODE." }

# Only the installer and versioned debugging symbols belong in the distribution.
$intermediateFiles = @($wixObject, $runtimeWixObject, $runtimeWixSource) + $adapters + $fragments
Remove-Item -LiteralPath $intermediateFiles -Force
Write-Output $msiPath
