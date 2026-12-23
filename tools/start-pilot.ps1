[CmdletBinding()]
param([string]$PublishDir = (Join-Path $PSScriptRoot '../.local/publish'), [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
if ($env:Deployment__Mode -cne 'Pilot') { throw 'Set Deployment__Mode=Pilot in the service environment.' }
if ($env:Accounts__LocalOutbox) { throw 'Remove Accounts__LocalOutbox before launching Pilot.' }
if ($env:ASPNETCORE_ENVIRONMENT -eq 'Development' -or $env:DOTNET_ENVIRONMENT -eq 'Development') {
    throw 'Use the Production hosting environment.'
}
Push-Location -LiteralPath $PublishDir
try {
    if (!(Test-Path -LiteralPath './CExam.Api.dll')) { throw 'Publish the API first.' }
    if ($CheckOnly) { & dotnet ./CExam.Api.dll --check-pilot }
    else { & dotnet ./CExam.Api.dll }
    if ($LASTEXITCODE) { throw "Pilot API exited with code $LASTEXITCODE." }
} finally { Pop-Location }
