[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$publishPath = [System.IO.Path]::GetFullPath($PublishDirectory)

# src/Vela.Http.Runtime is installed as http-runtime, and src/Vela.Runtime as runtime.
function Get-InstalledName([string]$ProjectName) {
    return ($ProjectName -replace '^Vela\.', '' -replace '\.', '-').ToLowerInvariant()
}

[System.IO.Directory]::CreateDirectory($publishPath) | Out-Null
Get-ChildItem -LiteralPath $publishPath -File |
    Where-Object { $_.Extension -eq '.pdb' -or $_.Extension -eq '.xml' } |
    Remove-Item -Force
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'global.json') -Destination $publishPath -Force

$catalogDirectory = Join-Path $publishPath 'eng/capabilities'
[System.IO.Directory]::CreateDirectory($catalogDirectory) | Out-Null
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'eng/capabilities/vela-capabilities.json') -Destination $catalogDirectory -Force

# The compiler builds these projects on the computer of the user, so each one needs all its files. Do not list folders
# or projects here: verify-install.ps1 only finds what is missing after an installer exists.
$projects = Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'src') -Directory | Where-Object Name -Match '^Vela\.(\w+\.)?Runtime$'
if ($projects.Name -notcontains 'Vela.Runtime') { throw 'The runtime projects were not found.' }
foreach ($project in $projects) {
    $destination = Join-Path $publishPath (Get-InstalledName $project.Name)
    [System.IO.Directory]::CreateDirectory($destination) | Out-Null
    Get-ChildItem -LiteralPath $project.FullName |
        Where-Object { $_.Name -notin 'bin', 'obj' } |
        Copy-Item -Destination $destination -Recurse -Force

    $projectPath = Join-Path $destination "$($project.Name).csproj"
    $projectText = [regex]::Replace(
        (Get-Content -LiteralPath $projectPath -Raw),
        '\.\.\\(Vela\.(?:\w+\.)?Runtime)\\',
        { param($match) "..\$(Get-InstalledName $match.Groups[1].Value)\" })
    Set-Content -LiteralPath $projectPath -Value $projectText -NoNewline
}

Write-Output (Join-Path $publishPath 'runtime')
