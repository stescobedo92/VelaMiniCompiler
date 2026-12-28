# Exercise the installed CLI or the build from this checkout in isolated projects.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll')
)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Compiler).Path
$base = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../examples/integration')).Path
$work = [IO.Directory]::CreateTempSubdirectory('vela-06-check-').FullName
function Invoke-ReleaseCompiler {
    if ([IO.Path]::GetExtension($path) -eq '.dll') {
        & dotnet $path @args
    } else {
        & $path @args
    }
}

try {
    $version = Invoke-ReleaseCompiler --version
    if ($LASTEXITCODE -or $version -notmatch '^vela \d+\.\d+\.\d+$') { throw "Missing compiler version: $version" }
    $profile = Invoke-ReleaseCompiler profile (Join-Path $base 'portable-control.vela') 2>&1 | Out-String
    if ($LASTEXITCODE -or $profile -notmatch 'subtotal calls=1 inclusive_ms=') { throw $profile }
    if ($profile -match '\[gc\]') { throw 'GC counters should be opt-in.' }
    $gc = Invoke-ReleaseCompiler profile (Join-Path $base 'portable-control.vela') --gc 2>&1 | Out-String
    if ($LASTEXITCODE -or [regex]::Matches($gc, '\[gc\] allocated_bytes=[1-9]\d* gen0=\d+ gen1=\d+ gen2=\d+ pause_ms=\d+\.\d{3}\b').Count -ne 1) {
        throw "Expected one process-wide GC summary: $gc"
    }

    Copy-Item -LiteralPath (Join-Path $base 'managed') -Destination $work -Recurse
    $app = Join-Path $work 'managed'
    Invoke-ReleaseCompiler nuget-lock $app
    if ($LASTEXITCODE) { throw 'Unable to generate SDK lock.' }
    Invoke-ReleaseCompiler run $app
    if ($LASTEXITCODE) { throw 'The unchanged lock failed.' }
    $lock = Join-Path $app 'vela.nuget.lock.json'
    $original = [IO.File]::ReadAllText($lock)
    [IO.File]::WriteAllText($lock, $original.Replace('2.14.1', '2.14.0'))
    $failure = Invoke-ReleaseCompiler run $app 2>&1 | Out-String
    if (!$LASTEXITCODE -or $failure -notmatch 'NU1004') { throw "Expected stale lock rejection, got $failure" }
    [IO.File]::WriteAllText($lock, $original)
    Invoke-ReleaseCompiler run $app
    if ($LASTEXITCODE) { throw 'Cannot recover after a rejected lock.' }

    $source = [IO.Directory]::CreateDirectory((Join-Path $work 'large/src')).FullName
    [IO.File]::WriteAllText((Join-Path $work 'large/vela.toml'), @'
[package]
name = "examples.large"
version = "0.1.0"
kind = "application"
'@)
    foreach ($i in 1..512) {
        [IO.File]::WriteAllText((Join-Path $source "item$i.vela"), "fn item$i(n: Int) -> Int { let m = n + $i; return m; }")
    }
    [IO.File]::WriteAllText((Join-Path $source 'main.vela'), 'fn main() -> Int { return item512(0); }')
    $metrics = Invoke-ReleaseCompiler bench (Join-Path $work 'large') --check | Out-String
    Write-Output $metrics
    if ($LASTEXITCODE -or $metrics -notmatch '513 function bodies') { throw 'Incomplete incremental reuse.' }
    Write-Output 'Release checks passed.'
} finally {
    if ((Split-Path -Parent $work) -eq [IO.Path]::GetTempPath().TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $work) -like 'vela-06-check-*') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
