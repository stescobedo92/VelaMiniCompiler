# Requires PowerShell 7.3+, PostgreSQL client/server tools and a locally built Vela CLI.
[CmdletBinding()]
param(
    [string]$Compiler = (Join-Path $PSScriptRoot '../../src/Vela.Cli/bin/Release/net10.0/vela.dll'),
    [string]$PgBin = 'C:\Program Files\PostgreSQL\17\bin',
    [string]$NativeApp
)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('vela-recovery-').FullName
$primary = Join-Path $root primary
$standby = Join-Path $root standby
$oldPassword = $env:PGPASSWORD
$oldUrl = $env:VELA_RECOVERY_POSTGRES
$oldStep = $env:VELA_RECOVERY_STEP
$started = [Collections.Generic.HashSet[string]]::new()
function Get-RecoveryPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $listener.Start(); return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}
function Invoke-RecoveryTool([string]$Name) {
    & (Join-Path $PgBin $Name) @args
    if ($LASTEXITCODE) { throw "$Name failed with exit code $LASTEXITCODE." }
}
function Start-RecoveryServer([string]$Path, [int]$Port) {
    $null = $started.Add($Path)
    Invoke-RecoveryTool pg_ctl -D $Path -l "$Path.log" -o "-h 127.0.0.1 -p $Port" -w start
}
function Invoke-RecoveryExample {
    if ($NativeApp) {
        & $NativeApp
    } elseif ([IO.Path]::GetExtension($Compiler) -eq '.dll') {
        & dotnet $Compiler run examples/integration/postgres-recovery.vela
    } else {
        & $Compiler run examples/integration/postgres-recovery.vela
    }
    if ($LASTEXITCODE) { throw 'The recovery example failed.' }
}
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $env:PGPASSWORD = [guid]::NewGuid().ToString('N')
    $secretPath = Join-Path $root password
    [IO.File]::WriteAllText($secretPath, $env:PGPASSWORD)
    Invoke-RecoveryTool initdb -D $primary -U vela_test --encoding=UTF8 --locale=C --auth=scram-sha-256 --pwfile=$secretPath | Out-Null
    Remove-Item -LiteralPath $secretPath
    $first = Get-RecoveryPort
    Start-RecoveryServer $primary $first
    $second = Get-RecoveryPort
    Invoke-RecoveryTool pg_basebackup -h 127.0.0.1 -p $first -U vela_test -D $standby -R -X stream -c fast -w
    Start-RecoveryServer $standby $second
    $env:VELA_RECOVERY_POSTGRES = "Host=127.0.0.1:$first,127.0.0.1:$second;Username=vela_test;Database=postgres;Password=$env:PGPASSWORD;Pooling=false;Timeout=5;Target Session Attributes=read-write"
    $env:VELA_RECOVERY_STEP = 'install'
    Invoke-RecoveryExample

    # Fence the original writer only after verifying the committed receipt has reached the replica.
    $lsn = Invoke-RecoveryTool psql -XAtw -h 127.0.0.1 -p $first -U vela_test -d postgres -c 'SELECT pg_current_wal_flush_lsn()'
    if ($lsn -notmatch '^[0-9A-F]+/[0-9A-F]+$') { throw 'Unexpected WAL position.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $caughtUp = Invoke-RecoveryTool psql -XAtw -h 127.0.0.1 -p $second -U vela_test -d postgres -c "SELECT pg_is_in_recovery() AND pg_last_wal_replay_lsn() >= '$lsn'::pg_lsn"
        if ($caughtUp -eq 't') { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($caughtUp -ne 't') { throw 'Replica never reached the receipt.' }
    Invoke-RecoveryTool pg_ctl -D $primary -m immediate -w stop
    $null = $started.Remove($primary)
    Invoke-RecoveryTool pg_ctl -D $standby -w promote
    $env:VELA_RECOVERY_STEP = 'resume'
    Invoke-RecoveryExample
} finally {
    $env:PGPASSWORD = $oldPassword
    $env:VELA_RECOVERY_POSTGRES = $oldUrl
    $env:VELA_RECOVERY_STEP = $oldStep
    Pop-Location
    foreach ($server in $started) {
        if (Test-Path -LiteralPath (Join-Path $server postmaster.pid)) {
            & (Join-Path $PgBin pg_ctl) -D $server -m fast -w stop
        }
    }
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $root -Parent) -eq $temp -and (Split-Path $root -Leaf) -like 'vela-recovery-*' -and
        !(Test-Path -LiteralPath "$primary/postmaster.pid") -and !(Test-Path -LiteralPath "$standby/postmaster.pid")) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
