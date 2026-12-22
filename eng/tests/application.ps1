# Verify the stock example on Windows or a dedicated Android emulator.
# For Android install the test APK first. This script never installs or removes packages.
param(
    [Parameter(ParameterSetName = "Desktop", Mandatory)][string]$Executable,
    [Parameter(ParameterSetName = "Android", Mandatory)][ValidatePattern('^emulator-[0-9]+$')][string]$Emulator
)
$ErrorActionPreference = 'Stop'
$android = $PSCmdlet.ParameterSetName -eq 'Android'
$process = $null

function Get-VelaAppControls {
    if ($android) {
        adb -s $Emulator shell uiautomator dump /data/local/tmp/vela-stock.xml | Out-Null
        [xml]$tree = (adb -s $Emulator exec-out cat /data/local/tmp/vela-stock.xml)
        foreach ($item in $tree.SelectNodes('//node[@package="org.vela.stock" and @text!=""]')) {
            [pscustomobject]@{ Label = $item.text; Control = $item.bounds }
        }
    } else {
        $controls = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($item in $controls) {
            [pscustomobject]@{ Label = $item.Current.Name; Control = $item }
        }
    }
}

function Assert-VelaStock([int]$Units) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $items = @(Get-VelaAppControls)
        $labels = $items.Label -replace '\s+', ' '
        if ($labels -contains "Units in stock $Units" -and $labels -contains "Free spaces $(40 - $Units)" -and
            $labels -contains "Value (USD) $($Units * 25)") { return $items }
        Start-Sleep -Milliseconds 120
    } while ($timer.Elapsed.TotalSeconds -lt 10)
    throw "Expected $Units units. Found $($labels -join ', ')"
}

try {
    if ($android) {
        if ((adb -s $Emulator shell getprop ro.kernel.qemu).Trim() -ne '1') { throw "A test emulator is required." }
        adb -s $Emulator shell am start -W -S -n org.vela.stock/org.vela.runtime.VelaActivity | Out-Null
    } else {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $process = Start-Process -WindowStyle Hidden -FilePath (Resolve-Path -LiteralPath $Executable).Path -PassThru
        $limit = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 100
            $process.Refresh()
            if ($process.HasExited -or $limit.Elapsed.TotalSeconds -gt 30) { throw 'Desktop window did not open.' }
        } until ($process.MainWindowHandle -ne 0)
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    }

    $controls = Assert-VelaStock 12
    foreach ($action in 'Receive', 'Dispatch', 'Receive', 'Reset') {
        $button = @($controls | Where-Object { $_.Label -eq $action })
        if ($button.Count -ne 1) { throw "Missing or duplicate $action button." }
        if ($android) {
            if ($button[0].Control -notmatch '^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$') { throw 'Missing button bounds.' }
            $x = ([int]$Matches[1] + [int]$Matches[3]) -shr 1
            $y = ([int]$Matches[2] + [int]$Matches[4]) -shr 1
            adb -s $Emulator shell input tap $x $y
        } else {
            $button[0].Control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }

        $expected = if ($action -eq 'Receive') { 13 } else { 12 }
        $controls = Assert-VelaStock $expected
        Write-Output "$action -> $expected"
    }
} finally {
    if ($null -ne $process -and !$process.HasExited) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(5000)) { $process.Kill() }
    }
}
