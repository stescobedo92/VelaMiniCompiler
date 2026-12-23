# Compile and execute each development example from its documented working directory.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll')
)

$ErrorActionPreference = 'Stop'
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path

function Invoke-DevelopmentCompiler {
    if ([IO.Path]::GetExtension($compilerPath) -eq '.dll') {
        & dotnet $compilerPath @args
    } else {
        & $compilerPath @args
    }
    if ($LASTEXITCODE -ne 0) { throw "Failed while running vela $args" }
}

Push-Location (Join-Path $PSScriptRoot '../../examples/integration')
try {
    foreach ($sample in 'typed-data.vela', 'deployments.vela', 'record-methods.vela', 'standard-data.vela', 'checked-sql.vela', 'web-pipeline.vela', 'analytics.vela', 'memory-model.vela', 'managed') {
        Invoke-DevelopmentCompiler test $sample
    }
    Invoke-DevelopmentCompiler bench arithmetic.vela
    Invoke-DevelopmentCompiler run config.vela
    Invoke-DevelopmentCompiler run loans.vela
    Invoke-DevelopmentCompiler run ownership.vela
    $ir = Invoke-DevelopmentCompiler ir loans.vela --target mir | Out-String
    if ($ir -notmatch 'cleanup=True' -or $ir -notmatch 'Branch r') { throw 'Missing cleanup or branch in shared MIR.' }
    Invoke-DevelopmentCompiler run portable-control.vela
    Invoke-DevelopmentCompiler run callbacks.vela
    Invoke-DevelopmentCompiler profile arithmetic.vela
    Invoke-DevelopmentCompiler vet resources.vela --deny-warnings
    Invoke-DevelopmentCompiler portable arithmetic.vela --target llvm
    $module = Get-Content -LiteralPath 'target/portable/llvm/arithmetic.ll' -Raw
    if (!$module.Contains('define i32 @vela_total(')) { throw 'Missing public LLVM symbol.' }
} finally {
    Pop-Location
}
