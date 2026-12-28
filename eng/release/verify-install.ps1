<#
.SYNOPSIS
Builds, runs and debugs programs with an installed compiler, as a user does.

.DESCRIPTION
The compiler builds its runtime projects from source on the computer of the user, so an installer without one of their
files is broken although `vela doctor` works. This copies the installation and the programs out of the repository first:
inside it, the compiler finds the projects in src/ and hides what is missing.

.EXAMPLE
pwsh eng/release/verify-install.ps1 -InstallDirectory .release/publish
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$InstallDirectory
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$work = Join-Path ([System.IO.Path]::GetTempPath()) "vela-verify-$([guid]::NewGuid().ToString('N'))"
$previousHome = $env:VELA_HOME

try {
    $programs = Join-Path $work 'programs'
    [System.IO.Directory]::CreateDirectory($programs) | Out-Null
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $InstallDirectory).Path -Destination (Join-Path $work 'vela') -Recurse
    $compiler = Join-Path $work ($IsWindows ? 'vela/vela.exe' : 'vela/vela')
    $env:VELA_HOME = Join-Path $work 'home'

    # Each core module has a folder in packages/, so a new one is tested without a change here.
    $modules = (Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'packages') -Directory -Filter 'vela.core.*').Name
    if ($modules.Count -lt 31) { throw "Only $($modules.Count) core modules were found." }
    @($modules | ForEach-Object { "include $_ as all_$($_ -replace '^vela\.core\.', '');" }) + @(
        'fn main() -> Void {'
        '    print("ok");'
        '}'
    ) | Set-Content -LiteralPath (Join-Path $programs 'every-module.vela')
    foreach ($name in 'api-rest', 'api-swagger', 'api-graphql', 'api-grpc', 'db-sqlite') {
        Copy-Item -LiteralPath (Join-Path $repositoryRoot "examples/$name.vela") -Destination $programs
    }

    Set-Location $programs
    foreach ($program in Get-ChildItem -LiteralPath $programs -Filter '*.vela' | Sort-Object Name -Descending) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        $output = & $compiler run $program.FullName --color never 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { throw "$($program.Name) failed with exit code $LASTEXITCODE.`n$output" }
        Write-Host ('{0}: ok in {1:n0} s' -f $program.Name, $watch.Elapsed.TotalSeconds)
    }

    & (Join-Path $PSScriptRoot 'verify-debugger.ps1') -DebugAdapter (Join-Path $work ($IsWindows ? 'vela/vela-dap.exe' : 'vela/vela-dap'))
}
finally {
    $env:VELA_HOME = $previousHome
    Set-Location $repositoryRoot
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Ignore
}
