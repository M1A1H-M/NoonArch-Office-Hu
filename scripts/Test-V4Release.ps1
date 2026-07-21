[CmdletBinding()]
param(
    [string]$ReleasePath = '',
    [int]$Port = 5294
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ReleasePath)) {
    $ReleasePath = Join-Path (Split-Path -Parent $PSScriptRoot) 'release\NoonArch-Office-Hub-win-x64'
}
$release = (Resolve-Path -LiteralPath $ReleasePath).Path
$exe = Join-Path $release 'OfficePilot.Api.exe'
$baseUrl = "http://127.0.0.1:$Port"
$process = $null
$client = $null
$handler = $null
Add-Type -AssemblyName System.Net.Http

function Add-TextPart([System.Net.Http.MultipartFormDataContent]$Form, [string]$Name, [string]$Value) {
    $Form.Add([System.Net.Http.StringContent]::new($Value), $Name)
}

try {
    $process = Start-Process -FilePath $exe -ArgumentList @('--urls', $baseUrl) -WorkingDirectory $release -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 2

    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.CookieContainer = [System.Net.CookieContainer]::new()
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(30)

    $healthText = $client.GetStringAsync("$baseUrl/api/health").GetAwaiter().GetResult()
    $health = $healthText | ConvertFrom-Json
    if ($health.status -ne 'healthy' -or $health.service -ne 'NoonArch Office Hub') { throw 'V4 health check failed.' }

    $password = 'Judge-' + [Guid]::NewGuid().ToString('N') + '!'
    $setupJson = @{ username = 'judge-admin'; password = $password } | ConvertTo-Json -Compress
    $setupContent = [System.Net.Http.StringContent]::new($setupJson, [Text.Encoding]::UTF8, 'application/json')
    $setupResponse = $client.PostAsync("$baseUrl/api/auth/setup", $setupContent).GetAwaiter().GetResult()
    if (-not $setupResponse.IsSuccessStatusCode) { throw "Admin setup failed: HTTP $([int]$setupResponse.StatusCode)" }

    $samplePdf = Join-Path $release 'wwwroot\sample-data\Land Boundaries.pdf'
    $form = [System.Net.Http.MultipartFormDataContent]::new()
    Add-TextPart $form 'source' 'NoonArch Office Hub judge smoke test'
    Add-TextPart $form 'externalId' ('smoke-' + [Guid]::NewGuid().ToString('N'))
    Add-TextPart $form 'clientName' 'Riyadh Development Company'
    Add-TextPart $form 'contactName' 'Sara Ahmed'
    Add-TextPart $form 'contactEmail' 'sara@example.com'
    Add-TextPart $form 'contactPhone' '+966 55 010 2026'
    Add-TextPart $form 'projectName' 'Al Narjis Family Villa'
    Add-TextPart $form 'projectType' 'Residential villa'
    Add-TextPart $form 'location' 'Al Narjis, Riyadh'
    Add-TextPart $form 'services' 'Architectural design,Authority drawings'
    Add-TextPart $form 'landAreaSquareMeters' '600'
    Add-TextPart $form 'basementFloors' '1'
    Add-TextPart $form 'groundFloors' '1'
    Add-TextPart $form 'nonTypicalFloors' '1'
    Add-TextPart $form 'typicalFloors' '2'
    Add-TextPart $form 'contractDurationWorkingDays' '75'
    Add-TextPart $form 'notes' 'Clean V4 release smoke test'
    $pdfStream = [IO.File]::OpenRead($samplePdf)
    $pdfPart = [System.Net.Http.StreamContent]::new($pdfStream)
    $pdfPart.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/pdf')
    $form.Add($pdfPart, 'drawing', 'Land Boundaries.pdf')
    $createResponse = $client.PostAsync("$baseUrl/api/intakes", $form).GetAwaiter().GetResult()
    $createText = $createResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $createResponse.IsSuccessStatusCode) { throw "Intake creation failed: HTTP $([int]$createResponse.StatusCode) $createText" }
    $created = $createText | ConvertFrom-Json
    $intakeId = $created.intake.id

    $intake = $null
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        Start-Sleep -Milliseconds 250
        $intakeText = $client.GetStringAsync("$baseUrl/api/intakes/$intakeId").GetAwaiter().GetResult()
        $intake = $intakeText | ConvertFrom-Json
        if ($intake.status -in @('Completed', 'Failed', 'NeedsInformation', 'AwaitingApproval')) { break }
    }
    if ($intake.status -ne 'Completed') {
        $failures = @($intake.workflow | Where-Object status -eq 'Failed' | ForEach-Object { "$($_.action): $($_.detail)" }) -join '; '
        throw "Workflow ended as $($intake.status). $failures"
    }

    $projectRoot = Join-Path $release 'App_Data\demo-workspace\Projects'
    $boundaryCopy = Get-ChildItem -LiteralPath $projectRoot -Filter 'Land Boundaries.pdf' -Recurse -File | Select-Object -First 1
    if ($null -eq $boundaryCopy) { throw 'The project folder does not contain 00_Intake\Land Boundaries.pdf.' }
    if ((Get-FileHash -LiteralPath $samplePdf -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $boundaryCopy.FullName -Algorithm SHA256).Hash) {
        throw 'The project Land Boundaries.pdf is not an exact copy of the submitted file.'
    }

    $boundaryJson = Get-ChildItem -LiteralPath (Join-Path $release 'App_Data') -Filter '*_Land_Boundary.json' -Recurse -File | Select-Object -First 1
    if ($null -eq $boundaryJson) { throw 'Boundary JSON evidence is missing.' }
    $brief = Get-Content -LiteralPath $boundaryJson.FullName -Raw | ConvertFrom-Json
    if (@($brief.boundaryPoints).Count -ne 6 -or [decimal]$brief.landAreaSquareMeters -ne 1321.5) {
        throw 'Boundary evidence does not match all six PDF vertices and their polygon area.'
    }

    $contract = Get-ChildItem -LiteralPath $projectRoot -Filter '*_Service_Agreement.docx' -Recurse -File | Select-Object -First 1
    if ($null -eq $contract) { throw 'The populated Word agreement is missing.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($contract.FullName)
    try {
        $entry = $archive.GetEntry('word/document.xml')
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $documentXml = $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $archive.Dispose() }
    if ($documentXml -match '\[(Client Name|Contract Total|Contract Number / Project Code)\]') { throw 'The agreement contains unresolved placeholders.' }

    $completedActions = @($intake.workflow | Where-Object status -eq 'Completed').Count
    if ($completedActions -ne 10) { throw "Expected 10 completed actions; found $completedActions." }
    if ([decimal]$intake.pricing.total -ne 71070) { throw "Expected SAR 71,070.00; found $($intake.pricing.total)." }

    [pscustomobject]@{
        Health = $health.status
        Service = $health.service
        Mode = $health.mode
        Status = $intake.status
        CompletedActions = $completedActions
        Total = $intake.pricing.total
        Currency = $intake.pricing.currency
        BoundaryVertices = @($brief.boundaryPoints).Count
        BoundaryAreaFromPdf = $brief.landAreaSquareMeters
        OriginalPdfCopied = $true
        ContractPlaceholdersResolved = $true
        ProjectFolder = $boundaryCopy.Directory.Parent.FullName
    } | ConvertTo-Json
}
finally {
    if ($client) { $client.Dispose() }
    if ($handler) { $handler.Dispose() }
    if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id -Force }
}
