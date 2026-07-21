[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

Push-Location (Join-Path $projectRoot 'frontend')
try {
    npm ci
    npm run build
}
finally {
    Pop-Location
}

Push-Location $projectRoot
try {
    dotnet build OfficePilot.slnx --configuration Release /m:1 /p:UseSharedCompilation=false
    dotnet run --project tests\OfficePilot.Tests\OfficePilot.Tests.csproj --configuration Release --no-build
}
finally {
    Pop-Location
}

