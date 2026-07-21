param([Parameter(Mandatory=$true)][string]$InputPath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName System.Drawing

function Await-Operation($Operation, [Type]$ResultType) {
    $method = [System.WindowsRuntimeSystemExtensions].GetMethods() |
        Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 } |
        Select-Object -First 1
    $task = $method.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    $task.Wait()
    return $task.Result
}

function Await-Action($Action) {
    $method = [System.WindowsRuntimeSystemExtensions].GetMethods() |
        Where-Object { $_.Name -eq 'AsTask' -and -not $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 } |
        Select-Object -First 1
    $task = $method.Invoke($null, @($Action))
    $task.Wait()
}

$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
$null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
$null = [Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
$null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapPixelFormat, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapAlphaMode, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime]

$input = Get-Content -Raw -LiteralPath $InputPath | ConvertFrom-Json
$scale = 4.0
$file = Await-Operation ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path -LiteralPath $input.PdfPath).Path)) ([Windows.Storage.StorageFile])
$pdf = Await-Operation ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
$page = $pdf.GetPage(0)
$stream = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
$options = [Windows.Data.Pdf.PdfPageRenderOptions]::new()
$options.DestinationWidth = [uint32][Math]::Round([double]$input.PageWidth * $scale)
$options.DestinationHeight = [uint32][Math]::Round([double]$input.PageHeight * $scale)
Await-Action ($page.RenderToStreamAsync($stream, $options))

$stream.Seek(0)
$reader = [Windows.Storage.Streams.DataReader]::new($stream.GetInputStreamAt(0))
$loaded = Await-Operation ($reader.LoadAsync([uint32]$stream.Size)) ([uint32])
$pngBytes = [byte[]]::new($loaded)
$reader.ReadBytes($pngBytes)
$reader.Dispose()

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('officepilot-survey-ocr-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($tempRoot) | Out-Null
$pagePath = Join-Path $tempRoot 'page.png'
[IO.File]::WriteAllBytes($pagePath, $pngBytes)
$source = [Drawing.Bitmap]::FromFile($pagePath)
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new('en-US'))
$edgeResults = @()

for ($edgeIndex=0; $edgeIndex -lt $input.Points.Count; $edgeIndex++) {
    $a = $input.Points[$edgeIndex]
    $b = $input.Points[($edgeIndex + 1) % $input.Points.Count]
    $ax = [double]$a.X * $scale
    $ay = [double]$a.Y * $scale
    $bx = [double]$b.X * $scale
    $by = [double]$b.Y * $scale
    $mx = ($ax + $bx) / 2
    $my = ($ay + $by) / 2
    $dx = $bx - $ax
    $dy = $by - $ay
    $angle = [Math]::Atan2($dy, $dx) * 180 / [Math]::PI
    $pixelLength = [Math]::Sqrt($dx*$dx + $dy*$dy)
    $width = [int][Math]::Max(400, $pixelLength + 240)
    $height = 440
    $texts = @()

    foreach ($flip in @(0, 180)) {
        $crop = [Drawing.Bitmap]::new($width, $height)
        $graphics = [Drawing.Graphics]::FromImage($crop)
        $graphics.Clear([Drawing.Color]::White)
        $graphics.TranslateTransform($width/2, $height/2)
        $graphics.RotateTransform(-$angle + $flip)
        $graphics.TranslateTransform(-$mx, -$my)
        $graphics.DrawImage($source, 0, 0, $source.Width, $source.Height)
        $graphics.Dispose()
        $cropPath = Join-Path $tempRoot ("edge-$edgeIndex-$flip.png")
        $crop.Save($cropPath, [Drawing.Imaging.ImageFormat]::Png)
        $crop.Dispose()

        $cropFile = Await-Operation ([Windows.Storage.StorageFile]::GetFileFromPathAsync($cropPath)) ([Windows.Storage.StorageFile])
        $cropInput = Await-Operation ($cropFile.OpenReadAsync()) ([Windows.Storage.Streams.IRandomAccessStreamWithContentType])
        $decoder = Await-Operation ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($cropInput)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bitmap = Await-Operation ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8, [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied)) ([Windows.Graphics.Imaging.SoftwareBitmap])
        $ocr = Await-Operation ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
        $texts += $ocr.Text
        $bitmap.Dispose()
        $cropInput.Dispose()
    }

    $edgeResults += [pscustomobject]@{ Index=$edgeIndex; VectorLength=$pixelLength/$scale; Forward=$texts[0]; Reverse=$texts[1] }
}

$source.Dispose()
$page.Dispose()
$stream.Dispose()
Remove-Item -LiteralPath $tempRoot -Recurse -Force
[pscustomobject]@{ Engine='Windows local OCR'; Edges=$edgeResults } | ConvertTo-Json -Depth 6 -Compress
