$ErrorActionPreference = 'Stop'
# The command line is "WoW Crucible.exe" itself; wowcrucible.cmd and wowcruc.cmd beside it pass a command to it.
$cliDirectory = $PSScriptRoot
if (-not (Test-Path (Join-Path $cliDirectory 'WoW Crucible.exe'))) {
    throw "WoW Crucible.exe was not found in $cliDirectory. Run test.ps1 to build and publish it."
}

$current = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @($current -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
if ($parts -notcontains $cliDirectory) {
    [Environment]::SetEnvironmentVariable('Path', (($parts + $cliDirectory) -join ';'), 'User')
    Write-Host "Added to your user PATH: $cliDirectory"
} else {
    Write-Host 'WoW Crucible CLI is already on your user PATH.'
}
Write-Host 'Open a new PowerShell or Command Prompt, then run: wowcruc --help (wowcrucible also remains available)'
