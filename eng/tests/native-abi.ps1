# Build once against the original header. Run the same binaries against a compatible upgrade.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll')
)
$ErrorActionPreference = 'Stop'
$tool = (Resolve-Path $Compiler).Path
$root = [IO.Directory]::CreateTempSubdirectory('vela-native-abi-').FullName
function Invoke-AbiCompiler {
    if ([IO.Path]::GetExtension($tool) -eq '.dll') {
        & dotnet $tool @args
    } else {
        & $tool @args
    }
    if ($LASTEXITCODE) { throw "Compiler failed with $args" }
}
Push-Location $root
try {
    $package = Join-Path $root math
    $out = Join-Path $root lib
    $sample = Join-Path $PSScriptRoot '../../examples/integration/abi-owner.c'
    $null = New-Item -Path "$package/src" -ItemType Directory
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../examples/packages/vela-math/src/lib.vela') -Destination "$package/src/lib.vela"
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../examples/packages/vela-math/vela.toml') -Destination $package
    Invoke-AbiCompiler publish $package --output $out
    $manifest = Join-Path $out vela_math.velaabi.json
    Copy-Item -LiteralPath $manifest -Destination baseline.json
    if ($IsWindows) {
        Set-Content exports.def @('LIBRARY vela_math.dll', 'EXPORTS', 'vela_buffer_release', 'vela_vela_math_label') -Encoding ascii
        & lib.exe /nologo /machine:x64 /def:exports.def /out:abi.lib
        if ($LASTEXITCODE) { throw 'Import library generation failed.' }
        $link = @('abi.lib')
    } elseif ($IsLinux -or $IsMacOS) {
        $extension = if ($IsMacOS) { 'dylib' } else { 'so' }
        $library = Get-ChildItem -Path $out -Filter "*vela_math.$extension" -File | Select-Object -First 1
        if (!$library) { throw 'Missing native shared library.' }
        $link = @($library.FullName, "-Wl,-rpath,$out")
    } else {
        throw 'This test expects Windows x64, Linux or macOS.'
    }
    foreach ($language in 'c','c++') {
        & clang "-std=$($language)17" -Wall -Wextra -Werror "-I$out" -x $language $sample -x none @link -o "$out/$language.exe"
        if ($LASTEXITCODE) { throw "$language host build failed." }
        & "$out/$language.exe"
        if ($LASTEXITCODE) { throw "$language host failed before upgrade." }
    }

    $hashes = @{}
    foreach ($language in 'c','c++') {
        $hashes[$language] = (Get-FileHash -LiteralPath "$out/$language.exe").Hash
    }
    $metadata = Join-Path $package vela.toml
    [IO.File]::WriteAllText($metadata, [IO.File]::ReadAllText($metadata).Replace('0.1.0','0.2.0'))
    Add-Content -LiteralPath "$package/src/lib.vela" -Value 'public ffi fn increment(value: Int) -> Int { return value + 1; }'
    Invoke-AbiCompiler publish $package --output $out
    Invoke-AbiCompiler abi-check baseline.json $manifest
    foreach ($language in 'c','c++') {
        if ((Get-FileHash -LiteralPath "$out/$language.exe").Hash -ne $hashes[$language]) {
            throw "The original $language client changed during the upgrade."
        }
        & "$out/$language.exe"
        if ($LASTEXITCODE) { throw "$language host failed after upgrade." }
    }
    $portable = Join-Path $root portable
    $extension = if ($IsWindows) { 'lib' } elseif ($IsMacOS) { 'dylib' } else { 'so' }
    foreach ($name in 'portable-control','callbacks') {
        $sample = Join-Path $PSScriptRoot "../../examples/integration/$name.c"
        Invoke-AbiCompiler portable ([IO.Path]::ChangeExtension($sample, '.vela')) --target shared --output $portable
        $link = @("$portable/$name.$extension")
        if (!$IsWindows) { $link += "-Wl,-rpath,$portable", '-pthread' }
        foreach ($language in 'c','c++') {
            $client = "$portable/$name-$language.exe"
            & clang "-std=$($language)17" -Wall -Wextra -Werror "-I$portable" -x $language $sample -x none @link -o $client
            if ($LASTEXITCODE) { throw "$language client of $name failed to build." }
            & $client
            if ($LASTEXITCODE) { throw "$language client of $name failed with code $LASTEXITCODE." }
        }
    }
    Write-Output 'C and C++ binaries passed before and after the additive upgrade.'
} finally {
    Pop-Location
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $root -Parent) -eq $temp -and (Split-Path $root -Leaf) -like 'vela-native-abi-*') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
