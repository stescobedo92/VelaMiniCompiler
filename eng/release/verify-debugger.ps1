<#
.SYNOPSIS
Debugs a program with an installed vela-dap, as an editor does.

.DESCRIPTION
Starts `vela-dap --stdio`, stops a program at a breakpoint, reads a variable and lets the program finish. The adapter
has to find the compiler by itself, so VELA_PATH is not passed to it. The settings and caches of the user are not used.

.EXAMPLE
pwsh eng/release/verify-debugger.ps1 -DebugAdapter /usr/local/bin/vela-dap
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$DebugAdapter,

    [ValidateRange(1, 3600)]
    [int]$TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
$work = Join-Path ([System.IO.Path]::GetTempPath()) "vela-debug-$([guid]::NewGuid().ToString('N'))"
$watch = [System.Diagnostics.Stopwatch]::StartNew()
$process = $null
$sequence = 0

function Send-Request([string]$Command, [hashtable]$Arguments = @{}) {
    $script:sequence++
    $json = @{ seq = $script:sequence; type = 'request'; command = $Command; arguments = $Arguments } | ConvertTo-Json -Depth 8 -Compress
    $body = [System.Text.Encoding]::UTF8.GetBytes($json)
    $header = [System.Text.Encoding]::ASCII.GetBytes("Content-Length: $($body.Length)`r`n`r`n")
    $stream = $process.StandardInput.BaseStream
    $stream.Write($header, 0, $header.Length)
    $stream.Write($body, 0, $body.Length)
    $stream.Flush()
}

function Read-Bytes([int]$Count) {
    $buffer = [byte[]]::new($Count)
    $offset = 0
    while ($offset -lt $Count) {
        $read = $process.StandardOutput.BaseStream.ReadAsync($buffer, $offset, $Count - $offset)
        $remaining = [Math]::Max(0, $TimeoutSeconds * 1000 - $watch.ElapsedMilliseconds)
        if (-not $read.Wait([int]$remaining)) { throw "vela-dap did not answer in $TimeoutSeconds s." }
        if ($read.Result -eq 0) { throw 'vela-dap closed its output.' }
        $offset += $read.Result
    }
    return , $buffer
}

function Read-Message {
    $header = [System.Text.StringBuilder]::new()
    while (-not $header.ToString().EndsWith("`r`n`r`n")) {
        if ($header.Length -gt 1024) { throw 'vela-dap sent an invalid header.' }
        [void]$header.Append([char](Read-Bytes 1)[0])
    }
    if ($header.ToString() -notmatch '^Content-Length: (\d+)\r\n') { throw "vela-dap sent an invalid header: $header" }
    return [System.Text.Encoding]::UTF8.GetString((Read-Bytes ([int]$Matches[1]))) | ConvertFrom-Json
}

# Returns the response to a command or the event with that name, and keeps the output that explains a failure.
$programOutput = [System.Text.StringBuilder]::new()
function Wait-Message([string]$Type, [string]$Name) {
    while ($true) {
        $message = Read-Message
        if ($message.type -eq 'event' -and $message.event -eq 'output') { [void]$programOutput.Append($message.body.output) }
        if ($message.type -eq 'response' -and -not $message.success) { throw "'$($message.command)' failed: $($message.message)`n$programOutput" }
        if ($message.type -eq $Type -and ($Type -eq 'event' ? $message.event : $message.command) -eq $Name) { return $message }
        if ($message.type -eq 'event' -and $message.event -eq 'terminated') { throw "The program ended before '$Name'.`n$programOutput" }
    }
}

try {
    [System.IO.Directory]::CreateDirectory($work) | Out-Null
    $program = Join-Path $work 'debug.vela'
    Set-Content -LiteralPath $program -Value @(
        'fn main() -> Void {'
        '    let total = 41 + 1;'
        '    print(total);'
        '}'
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($DebugAdapter, '--stdio')
    $start.WorkingDirectory = $work
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    [void]$start.Environment.Remove('VELA_PATH')
    $start.Environment['VELA_HOME'] = Join-Path $work 'home'
    $start.Environment['VELA_CACHE_DIR'] = Join-Path $work 'cache'
    $start.Environment['VELA_BUILD_DIR'] = Join-Path $work 'build'
    $process = [System.Diagnostics.Process]::Start($start)

    Send-Request 'initialize' @{ adapterID = 'vela' }
    [void](Wait-Message 'response' 'initialize')
    Send-Request 'launch' @{ program = $program }
    [void](Wait-Message 'event' 'initialized')
    Send-Request 'setBreakpoints' @{ source = @{ path = $program }; breakpoints = @(@{ line = 3 }) }
    $breakpoint = (Wait-Message 'response' 'setBreakpoints').body.breakpoints[0]
    if (-not $breakpoint.verified) { throw "The breakpoint was rejected: $($breakpoint.message)" }
    Send-Request 'configurationDone'
    $reason = (Wait-Message 'event' 'stopped').body.reason
    if ($reason -ne 'breakpoint') { throw "The program stopped because of '$reason' instead of the breakpoint." }
    Send-Request 'evaluate' @{ expression = 'total' }
    $value = (Wait-Message 'response' 'evaluate').body.result
    if ($value -ne '42') { throw "The debugger read '$value' instead of 42." }
    Send-Request 'continue'
    $exitCode = (Wait-Message 'event' 'exited').body.exitCode
    if ($exitCode -ne 0) { throw "The program failed with exit code $exitCode.`n$programOutput" }
    [void](Wait-Message 'event' 'terminated')
    Send-Request 'disconnect'
    [void](Wait-Message 'response' 'disconnect')
    if (-not $process.WaitForExit(10000)) { throw 'vela-dap did not exit after the disconnect request.' }
    if ($process.ExitCode -ne 0) { throw "vela-dap failed with exit code $($process.ExitCode)." }
    Write-Host ('vela-dap: ok in {0:n0} s' -f $watch.Elapsed.TotalSeconds)
}
finally {
    if ($process) {
        if (-not $process.HasExited) { $process.Kill($true) }
        $process.Dispose()
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Ignore
}
