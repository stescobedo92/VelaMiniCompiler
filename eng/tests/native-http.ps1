# Publish a disposable copy so a real HTTP write can never change the example database.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll')
)

$ErrorActionPreference = 'Stop'
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path
$source = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../examples/packages/tasks-api')).Path
$root = [IO.Directory]::CreateTempSubdirectory('vela-native-http-').FullName
$process = $null
try {
    foreach ($name in 'src', 'migrations', 'vela.toml') {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $root -Recurse
    }
    # Let the OS assign a private loopback port and read it from this child's stdout.
    $entry = Join-Path $root 'src/main.vela'
    $code = [IO.File]::ReadAllText($entry)
    $code = $code.Replace('api.servidor(8081,', 'api.servidor(0,')
    $code = $code.Replace('print("Swagger disponible en http://127.0.0.1:8081/swagger");', 'print(http.start(servidor));')
    if (!$code.Contains('api.servidor(0,') -or !$code.Contains('print(http.start(servidor));')) {
        throw 'Update the native smoke test for the current Tasks API entry point.'
    }
    [IO.File]::WriteAllText($entry, $code)

    $output = Join-Path $root 'published'
    if ([IO.Path]::GetExtension($compilerPath) -eq '.dll') {
        & dotnet $compilerPath publish $root --mode native-aot --output $output
    } else {
        & $compilerPath publish $root --mode native-aot --output $output
    }
    if ($LASTEXITCODE -ne 0 -or (Test-Path -LiteralPath (Join-Path $output 'main.dll'))) {
        throw 'Native AOT publish failed or produced a managed application.'
    }

    $name = if ($IsWindows) { 'main.exe' } else { 'main' }
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $output $name))
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($start)
    $line = $process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(20)).GetAwaiter().GetResult()
    if ($process.HasExited -or $line -notmatch '^[1-9][0-9]{0,4}$' -or [int]$line -gt 65535) {
        throw 'Native HTTP application failed to bind a port.'
    }

    $base = "http://127.0.0.1:$line"
    $spec = Invoke-RestMethod "$base/swagger/v1/swagger.json" -TimeoutSec 10
    if ($spec.paths.'/tareas'.get.responses.'200'.content.'application/json'.schema.type -ne 'array') {
        throw 'Missing list contract in OpenAPI.'
    }
    $created = Invoke-RestMethod "$base/tareas" -Method Post -ContentType 'application/json' -Body '{"titulo":"AOT"}' -StatusCodeVariable status -TimeoutSec 10
    if ($status -ne 201 -or $created.id -ne 1) { throw 'Expected one new task in the empty database.' }
    $tasks = Invoke-RestMethod "$base/tareas?limite=1" -TimeoutSec 10
    if ($tasks.Count -ne 1 -or $tasks[0].titulo -ne 'AOT') { throw 'Typed query did not read the inserted task.' }
    Write-Host 'Native HTTP, DI, Swagger, SQLite and typed JSON passed.'
} finally {
    if ($null -ne $process) {
        if (!$process.HasExited) { $process.Kill($true) }
        $process.WaitForExit()
        $process.Dispose()
    }
    $path = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($path) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($path).StartsWith('vela-native-http-', [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
