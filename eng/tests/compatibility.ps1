# Check old source trees without executing examples or changing the checkout.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll')
)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Compiler).Path
$versions = [ordered]@{
    '0.4.0' = 'feb83da0aef51b550f587fc73dde5f5f8c190dd6'
    '0.5.0' = 'e677757ba03952650f1b3bb1e99350b9d7dd1a03'
    '0.6.0' = '56faed27f14652d8ebfc51663c73ec9296cc6feb'
}
$work = [IO.Directory]::CreateTempSubdirectory('vela-compat-').FullName
$failures = 0
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    foreach ($version in $versions.Keys) {
        $revision = $versions[$version]
        $sources = @(git ls-tree -r --name-only $revision examples | Where-Object { $_ -match '^examples/[a-zA-Z0-9_-]+\.vela$' })
        if ($LASTEXITCODE -or !$sources) { throw "Missing history for $version. Fetch the release tags." }
        $passed = 0
        foreach ($source in $sources) {
            $file = Join-Path $work (Split-Path -Leaf $source)
            $content = git show "${revision}:$source"
            if ($LASTEXITCODE) { throw "Could not read $source from $revision" }
            [IO.File]::WriteAllLines($file, [string[]]$content)
            if ([IO.Path]::GetExtension($path) -eq '.dll') {
                $result = & dotnet $path check $file 2>&1
            } else {
                $result = & $path check $file 2>&1
            }
            # Both prior versions ship this intentionally invalid program as a diagnostic example.
            $expected = if ($source -eq 'examples/diagnostics.vela') {
                $LASTEXITCODE -eq 1 -and ($result | Out-String) -match 'VEL3004'
            } else {
                $LASTEXITCODE -eq 0
            }
            if (!$expected) {
                $failures++
                Write-Output "Unexpected result for $version $source"
                Write-Output $result
            } else {
                $passed++
            }
        }
        Write-Output "Vela $version sources checked: $passed / $($sources.Count)"
    }
    if ($failures) { throw "$failures legacy outcomes changed." }
} finally {
    Pop-Location
    if ((Split-Path -Parent $work) -eq [IO.Path]::GetTempPath().TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $work) -like 'vela-compat-*') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
