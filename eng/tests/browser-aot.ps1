# Requires wasm-tools for the active SDK, Clang for disassembly, and Node.js 24.
[CmdletBinding()]
param([string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll'))

$ErrorActionPreference = 'Stop'
$tool = (Resolve-Path -LiteralPath $Compiler).Path
$root = [IO.Directory]::CreateTempSubdirectory('vela-aot-web-').FullName
function Invoke-BrowserCompiler {
    if ([IO.Path]::GetExtension($tool) -eq '.dll') {
        & dotnet $tool @args
    } else {
        & $tool @args
    }
    if ($LASTEXITCODE) { throw "Failed to run vela $args" }
}

Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $site = Join-Path $root site
    Invoke-BrowserCompiler publish examples/integration/loans.vela --target browser-wasm --mode native-aot --output $site
    $size = (Get-ChildItem -LiteralPath $site -Recurse -File | Measure-Object -Property Length -Sum).Sum
    if ($size -gt 3MB) { throw "loans.vela exceeded its 3 MiB site budget with $size bytes." }
    Set-Content -LiteralPath "$site/package.json" -Value '{"type":"module"}' -Encoding utf8NoBOM
    $lines = & node "$site/vela-main.js"
    if ($LASTEXITCODE -or $lines -cne 'Vela') { throw 'Unexpected WebAssembly AOT result.' }
    $module = Get-ChildItem -LiteralPath "$site/_framework" -Filter 'dotnet.native*.wasm.bin' -File | Select-Object -First 1
    if (!$module) { throw 'Missing compressed WebAssembly module.' }
    [IO.File]::WriteAllBytes($module.FullName, [byte[]]@(0))
    $failure = & node "$site/vela-main.js" 2>&1 | Out-String
    if (!$LASTEXITCODE -or $failure -notmatch 'Invalid module integrity') { throw 'Corrupted WebAssembly module was not rejected.' }

    $ir = Join-Path $root ir
    Invoke-BrowserCompiler ir examples/language-foundations.vela --target llvm --output $ir
    if (!(Test-Path -LiteralPath "$ir/language-foundations.bc") -or
        !(Select-String -LiteralPath "$ir/language-foundations.ll" -Pattern '^define .*language_foundations' -Quiet)) {
        throw 'The LLVM module is missing application code.'
    }
    Write-Output "Verified browser AOT ($size bytes), integrity checks and application bitcode."
} finally {
    Pop-Location
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $root -Parent) -eq $temp -and (Split-Path $root -Leaf) -like 'vela-aot-web-*') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
