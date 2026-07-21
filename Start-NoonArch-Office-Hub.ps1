[CmdletBinding()]
param(
    [int]$Port = 5274
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectFile = Join-Path $projectRoot 'src\OfficePilot.Api\OfficePilot.Api.csproj'
$url = "http://127.0.0.1:$Port"

Write-Host ''
Write-Host '  NoonArch Office Hub - AI Operations' -ForegroundColor Green
Write-Host "  Starting local demo at $url" -ForegroundColor Cyan
Write-Host '  Press Ctrl+C to stop.' -ForegroundColor DarkGray
Write-Host ''

dotnet run --project $projectFile --configuration Release --urls $url
