param(
    [string]$WorkspaceTemplate = (Join-Path $PSScriptRoot '..\src\OfficePilot.Api\sample-data\templates\R_Hackathon.docx'),
    [string]$ContractsTemplate = 'D:\Folder accessed by AI\GPT\Contracts\Template\R_Hackathon.docx'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function XmlEscape([string]$Value) {
    return [System.Security.SecurityElement]::Escape($Value)
}

function Control([string]$Name, [string]$Placeholder) {
    $safeName = XmlEscape $Name
    $safeValue = XmlEscape $Placeholder
    return "<w:sdt><w:sdtPr><w:alias w:val=`"$safeName`"/><w:tag w:val=`"$safeName`"/><w:showingPlcHdr/></w:sdtPr><w:sdtContent><w:r><w:rPr><w:color w:val=`"4538A4`"/></w:rPr><w:t>$safeValue</w:t></w:r></w:sdtContent></w:sdt>"
}

function Row([string]$Label, [string]$Field) {
    $safeLabel = XmlEscape $Label
    $control = Control $Field "[$Field]"
    return "<w:tr><w:tc><w:tcPr><w:tcW w:w=`"3200`" w:type=`"dxa`"/><w:shd w:fill=`"F1F0F8`"/></w:tcPr><w:p><w:r><w:rPr><w:b/></w:rPr><w:t>$safeLabel</w:t></w:r></w:p></w:tc><w:tc><w:tcPr><w:tcW w:w=`"6200`" w:type=`"dxa`"/></w:tcPr><w:p>$control</w:p></w:tc></w:tr>"
}

$legacyRows = @(
    Row 'Organization' 'Organization'
    Row 'Contract date' 'Contract Date'
    Row 'Project reference' 'Project Code'
    Row 'Project name' 'Project Name'
    Row 'Client' 'Client Name'
    Row 'Contact person' 'Contact Name'
    Row 'Contact email' 'Contact Email'
    Row 'Contact phone' 'Contact Phone'
    Row 'Project type' 'Project Type'
    Row 'Project location' 'Project Location'
    Row 'Services' 'Services'
    Row 'Land area (m²)' 'Land Area'
    Row 'Basement floors' 'Basement Floors'
    Row 'Ground floors' 'Ground Floors'
    Row 'Non-typical floors' 'Non-Typical Floors'
    Row 'Typical floors' 'Typical Floors'
    Row 'Total floors' 'Total Floors'
    Row 'Contract duration' 'Contract Duration'
    Row 'Currency' 'Currency'
    Row 'Basement rate / m²' 'Basement Rate'
    Row 'Basement price' 'Basement Price'
    Row 'Ground rate / m²' 'Ground Rate'
    Row 'Ground price' 'Ground Price'
    Row 'Non-typical rate / m²' 'Non-Typical Rate'
    Row 'Non-typical price' 'Non-Typical Price'
    Row 'Typical rate / m²' 'Typical Rate'
    Row 'Typical price' 'Typical Price'
    Row 'Subtotal' 'Subtotal'
    Row 'VAT' 'VAT Percent'
    Row 'VAT amount' 'VAT Amount'
    Row 'CONTRACT TOTAL' 'Contract Total'
) -join ''

$rows = @(
    Row 'Contract number / project code' 'Contract Number / Project Code'
    Row 'Contract date' 'Contract Date'
    Row 'Client / organization' 'Client Name'
    Row 'Contact email' 'Contact Email'
    Row 'Contact phone' 'Contact Phone'
    Row 'Project type' 'Project Type'
    Row 'Project location' 'Project Location'
    Row 'Services' 'Services'
    Row 'Land area (m²)' 'Land Area'
    Row 'Basement floors' 'Basement Floors'
    Row 'Ground floors' 'Ground Floors'
    Row 'Non-typical floors' 'Non-Typical Floors'
    Row 'Typical floors' 'Typical Floors'
    Row 'Contract duration' 'Contract Duration'
    Row 'Price before VAT' 'Price'
    Row 'VAT amount' 'VAT Amount'
    Row 'CONTRACT TOTAL' 'Contract Total'
) -join ''

$document = @"
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:body>
    <w:p><w:pPr><w:jc w:val="center"/><w:spacing w:after="160"/></w:pPr><w:r><w:rPr><w:b/><w:sz w:val="36"/><w:color w:val="4538A4"/></w:rPr><w:t>ARCHITECTURAL SERVICES AGREEMENT</w:t></w:r></w:p>
    <w:p><w:pPr><w:jc w:val="center"/></w:pPr><w:r><w:rPr><w:sz w:val="20"/></w:rPr><w:t>OfficePilot V3 · Hackathon Demonstration</w:t></w:r></w:p>
    <w:p><w:r><w:t>This agreement is generated from the validated New Project intake. Internal floor-rate calculations are retained by the company; only the agreed price, VAT amount, and contract total are presented here.</w:t></w:r></w:p>
    <w:tbl><w:tblPr><w:tblW w:w="9400" w:type="dxa"/><w:tblBorders><w:top w:val="single" w:sz="4" w:color="D8D5E8"/><w:left w:val="single" w:sz="4" w:color="D8D5E8"/><w:bottom w:val="single" w:sz="4" w:color="D8D5E8"/><w:right w:val="single" w:sz="4" w:color="D8D5E8"/><w:insideH w:val="single" w:sz="4" w:color="E5E3EE"/><w:insideV w:val="single" w:sz="4" w:color="E5E3EE"/></w:tblBorders></w:tblPr>$rows</w:tbl>
    <w:p><w:pPr><w:spacing w:before="240"/></w:pPr><w:r><w:rPr><w:b/></w:rPr><w:t>Scope and authorization</w:t></w:r></w:p>
    <w:p><w:r><w:t>The consultant will provide the listed architectural services subject to timely and accurate client information. Changes outside the recorded scope require written approval.</w:t></w:r></w:p>
    <w:p><w:r><w:t>This copy may carry the company's configured authorization stamp. It does not represent or claim the client's signature.</w:t></w:r></w:p>
    <w:p><w:pPr><w:spacing w:before="360"/></w:pPr><w:r><w:t>For the consultant: ____________________        Client: ____________________</w:t></w:r></w:p>
    <w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="900" w:right="900" w:bottom="900" w:left="900" w:header="500" w:footer="500" w:gutter="0"/></w:sectPr>
  </w:body>
</w:document>
"@

$contentTypes = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
  <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
  <Override PartName="/docProps/app.xml" ContentType="application/vnd.openxmlformats-officedocument.extended-properties+xml"/>
</Types>
'@
$relationships = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
  <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties" Target="docProps/app.xml"/>
</Relationships>
'@
$core = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>OfficePilot V3 Architectural Services Agreement</dc:title><dc:creator>OfficePilot V3</dc:creator><cp:lastModifiedBy>OfficePilot V3</cp:lastModifiedBy><dcterms:created xsi:type="dcterms:W3CDTF">2026-07-20T00:00:00Z</dcterms:created></cp:coreProperties>
'@
$app = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties" xmlns:vt="http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes"><Application>OfficePilot V3</Application></Properties>
'@
$documentRels = @'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"/>
'@

function WriteEntry($Archive, [string]$Name, [string]$Content) {
    $entry = $Archive.CreateEntry($Name, [System.IO.Compression.CompressionLevel]::Optimal)
    $writer = New-Object System.IO.StreamWriter($entry.Open(), (New-Object System.Text.UTF8Encoding($false)))
    try { $writer.Write($Content) } finally { $writer.Dispose() }
}

function BuildTemplate([string]$Target) {
    $absolute = [System.IO.Path]::GetFullPath($Target)
    [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($absolute)) | Out-Null
    $stream = New-Object System.IO.FileStream($absolute, [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            WriteEntry $archive '[Content_Types].xml' $contentTypes
            WriteEntry $archive '_rels/.rels' $relationships
            WriteEntry $archive 'word/document.xml' $document
            WriteEntry $archive 'word/_rels/document.xml.rels' $documentRels
            WriteEntry $archive 'docProps/core.xml' $core
            WriteEntry $archive 'docProps/app.xml' $app
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return $absolute
}

$workspaceResult = BuildTemplate $WorkspaceTemplate
$contractsResult = BuildTemplate $ContractsTemplate
[pscustomobject]@{ WorkspaceTemplate = $workspaceResult; ContractsTemplate = $contractsResult } | Format-List
