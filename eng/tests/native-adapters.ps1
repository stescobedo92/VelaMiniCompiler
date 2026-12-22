# Native-only smoke checks. Reject accidental managed fallbacks even if they exit successfully.
[CmdletBinding()]
param([string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll'))

$ErrorActionPreference = 'Stop'
$tool = (Resolve-Path -LiteralPath $Compiler).Path
$root = [IO.Directory]::CreateTempSubdirectory('vela-native-adapters-').FullName
$previous = $env:VELA_UI_HEADLESS
Push-Location (Join-Path $PSScriptRoot '../../examples/integration')
try {
    $env:VELA_UI_HEADLESS = '1'
    foreach ($app in 'analytics.vela', '../ui-workspace.vela') {
        $name = [IO.Path]::GetFileNameWithoutExtension($app)
        $out = Join-Path $root $name
        if ([IO.Path]::GetExtension($tool) -eq '.dll') {
            & dotnet $tool publish $app --mode native-aot --output $out
        } else {
            & $tool publish $app --mode native-aot --output $out
        }
        if ($LASTEXITCODE) { throw "Cannot publish $app." }
        $exe = if ($IsWindows) { "$out/$name.exe" } else { "$out/$name" }
        if (!(Test-Path -LiteralPath $exe) -or (Test-Path "$out/*.runtimeconfig.json")) {
            throw "Expected a native executable for $app."
        }
        & $exe
        if ($LASTEXITCODE) { throw "Failed to execute $app." }
    }
} finally {
    $env:VELA_UI_HEADLESS = $previous
    Pop-Location
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $root -Parent) -eq $temp -and (Split-Path $root -Leaf) -like 'vela-native-adapters-*') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
