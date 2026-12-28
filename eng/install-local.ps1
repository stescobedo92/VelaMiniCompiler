# Publishes the local Native AOT `vela` compiler, `vela-lsp` language server and `vela-dap` debug adapter and adds them to the user's PATH.
# Usage (from repo root):
#   pwsh -File eng/install-local.ps1
#   pwsh -File eng/install-local.ps1 -Prefix "$env:LOCALAPPDATA\Vela"

[CmdletBinding()]
param(
    [string]$Prefix = (Join-Path $env:LOCALAPPDATA 'Vela'),
    [string]$RuntimeIdentifier = 'win-x64'
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$cliProject = Join-Path $repositoryRoot 'src\Vela.Cli\Vela.Cli.csproj'
$languageServerProject = Join-Path $repositoryRoot 'src\Vela.LanguageServer\Vela.LanguageServer.csproj'
$debugAdapterProject = Join-Path $repositoryRoot 'src\Vela.DebugAdapter\Vela.DebugAdapter.csproj'
$publishDirectory = Join-Path $Prefix 'bin'
$dotnetPath = (Get-Command -Name dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

if (-not (Test-Path -LiteralPath $cliProject -PathType Leaf)) {
    throw "Vela CLI project not found at '$cliProject'."
}

$tools = if ($RuntimeIdentifier -eq 'win-arm64') { 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' } else { 'Microsoft.VisualStudio.Component.VC.Tools.x86.x64' }
$installer = Join-Path ([Environment]::GetFolderPath("ProgramFilesX86")) 'Microsoft Visual Studio\Installer'
$vswhere = Join-Path $installer 'vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf) -or
    -not (& $vswhere -latest -prerelease -products '*' -requires $tools -property installationPath)) {
    throw "Native AOT needs a C++ linker. Install 'Build Tools for Visual Studio' from https://visualstudio.microsoft.com/downloads/ with the workload 'Desktop development with C++' (component $tools)."
}

New-Item -ItemType Directory -Force -Path $publishDirectory | Out-Null

# A script of Visual Studio starts vswhere.exe by name. Without its folder on the PATH that can fail, and the .NET SDK then
# uses the error message as the path to the linker. Only these commands need it.
$savedPath = $env:Path
$env:Path = "$savedPath;$installer"
try {
    foreach ($project in $cliProject, $languageServerProject, $debugAdapterProject) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($project)
        Write-Host "Publishing $name to $publishDirectory ($RuntimeIdentifier)..."
        & $dotnetPath publish $project `
            --configuration Release `
            --runtime $RuntimeIdentifier `
            --self-contained true `
            "-p:PublishAot=true" `
            "-p:InvariantGlobalization=true" `
            --output $publishDirectory `
            --nologo
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish of $name failed with exit code $LASTEXITCODE."
        }
    }
} finally {
    $env:Path = $savedPath
}

$stageScript = Join-Path $repositoryRoot 'eng\release\stage-runtime.ps1'
& $stageScript -PublishDirectory $publishDirectory

# Remember this SDK for local installs that use a version manager. Release packages stay portable.
$sdkRoot = Split-Path -Parent $dotnetPath
if (Test-Path -LiteralPath (Join-Path $sdkRoot 'sdk') -PathType Container) {
    $pin = Join-Path $publishDirectory 'global.json'
    $settings = Get-Content -LiteralPath $pin -Raw | ConvertFrom-Json
    $settings.sdk | Add-Member -MemberType NoteProperty -Name paths -Value @('$host$', $sdkRoot) -Force
    [System.IO.File]::WriteAllText($pin, ($settings | ConvertTo-Json -Depth 8), [System.Text.UTF8Encoding]::new($false))
}

$velaExe = Join-Path $publishDirectory 'vela.exe'
if (-not (Test-Path -LiteralPath $velaExe -PathType Leaf)) {
    $legacy = Join-Path $publishDirectory 'Vela.Cli.exe'
    if (Test-Path -LiteralPath $legacy -PathType Leaf) {
        Move-Item -LiteralPath $legacy -Destination $velaExe -Force
    }
}

if (-not (Test-Path -LiteralPath $velaExe -PathType Leaf)) {
    throw "Published compiler was not found at '$velaExe'."
}

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$pathParts = @()
if (-not [string]::IsNullOrWhiteSpace($userPath)) {
    $pathParts = $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
}

if ($pathParts -notcontains $publishDirectory) {
    $updated = ($pathParts + $publishDirectory) -join ';'
    [Environment]::SetEnvironmentVariable('Path', $updated, 'User')
    Write-Host "Added to user PATH: $publishDirectory"
} else {
    Write-Host "User PATH already contains: $publishDirectory"
}

$env:Path = "$publishDirectory;$env:Path"
Write-Host ""
Write-Host "Installed: $velaExe"
Write-Host "Language server: $(Join-Path $publishDirectory 'vela-lsp.exe') (configure your editor to run 'vela-lsp --stdio')"
Write-Host "Debug adapter: $(Join-Path $publishDirectory 'vela-dap.exe') (configure your debugger client to run 'vela-dap --stdio')"
Write-Host "Open a new terminal (or use this session) and run:"
Write-Host "  vela --help"
Write-Host "  vela run examples/ui-components.vela"
