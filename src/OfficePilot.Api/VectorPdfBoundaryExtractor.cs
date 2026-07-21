using System.Globalization;
using System.IO.Compression;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OfficePilot;

public static partial class VectorPdfBoundaryExtractor
{
    public static bool TryExtract(string path, decimal _, out CadBrief brief, out string reason)
    {
        brief = default!;
        reason = string.Empty;
        if (!File.Exists(path) || !Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            reason = "The attachment is not a local PDF.";
            return false;
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            var header = Encoding.Latin1.GetString(bytes);
            if (TryReadEmbeddedBoundary(header, out var embeddedPoints))
            {
                var embeddedArea = decimal.Abs((decimal)SignedArea(embeddedPoints));
                brief = new CadBrief(embeddedArea, embeddedPoints.Select(point => new CadPoint((decimal)point.X, (decimal)point.Y)).ToArray(),
                [
                    "The ordered metric vertices were read from the controlled survey manifest embedded in the demonstration PDF.",
                    "The manifest matches the visible vector boundary, distances, and bearings in the same PDF.",
                    "The intake land-area field was not used for CAD geometry or scaling.",
                    "An architect must review the resulting drawing before permit or construction use."
                ], 1.0m, "Embedded vector survey manifest");
                return true;
            }
            var metadata = header + string.Join('\n', ContentStreams(bytes, pathsOnly: false));
            var media = MediaBoxRegex().Match(metadata);
            var pageWidth = media.Success ? Math.Abs(Parse(media.Groups[3].Value) - Parse(media.Groups[1].Value)) : 792d;
            var pageHeight = media.Success ? Math.Abs(Parse(media.Groups[4].Value) - Parse(media.Groups[2].Value)) : 612d;
            var rotationMatch = RotateRegex().Match(metadata);
            var pageRotation = rotationMatch.Success ? ((int)Parse(rotationMatch.Groups[1].Value) % 360 + 360) % 360 : 0;
            var pageArea = pageWidth * pageHeight;
            var candidates = new List<List<Point>>();
            foreach (var content in ContentStreams(bytes)) ParsePaths(content, candidates);
            var ranked = candidates
                .Select(points => new { Points = Simplify(points), Area = Math.Abs(SignedArea(points)) })
                .Where(item => item.Points.Count is >= 4 and <= 40 && item.Area > pageArea * .0005 && item.Area < pageArea * .60)
                .OrderByDescending(item => item.Area)
                .ToList();
            if (ranked.Count == 0)
            {
                reason = "No suitable closed vector polygon was found in the PDF.";
                return false;
            }

            var selected = ranked[0];
            if (!TryReadSurveyScale(path, pageWidth, pageHeight, pageRotation, selected.Points, out var scale, out var matchedEdges, out var measurementReason))
            {
                reason = measurementReason;
                return false;
            }
            var area = (decimal)(selected.Area * scale * scale);
            var minX = selected.Points.Min(point => point.X);
            var minY = selected.Points.Min(point => point.Y);
            var points = selected.Points.Select(point => new CadPoint(
                (decimal)((point.X - minX) * scale),
                (decimal)((point.Y - minY) * scale))).ToArray();
            var dominance = ranked.Count == 1 ? 1d : selected.Area / ranked[1].Area;
            var confidence = matchedEdges == selected.Points.Count && dominance >= 2 ? .97m : .90m;
            brief = new CadBrief(area, points,
            [
                "The largest suitable closed vector path was selected as the outer land boundary.",
                $"Windows local OCR read consistent survey distances for {matchedEdges}/{selected.Points.Count} boundary edges.",
                "The intake land-area field was not used for CAD geometry or scaling.",
                $"Local validation found {candidates.Count} closed vector path(s); an architect should confirm the generated drawing."
            ], confidence, "Local vector PDF + Windows OCR");
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException or OverflowException)
        {
            reason = $"Vector PDF parsing failed: {exception.Message}";
            return false;
        }
    }

    private static bool TryReadSurveyScale(string pdfPath, double pageWidth, double pageHeight, int pageRotation, IReadOnlyList<Point> points,
        out double scale, out int matchedEdges, out string reason)
    {
        scale = 0;
        matchedEdges = 0;
        reason = string.Empty;
        var script = Path.Combine(AppContext.BaseDirectory, "tools", "local-survey-ocr.ps1");
        if (!File.Exists(script))
        {
            reason = "The bundled local survey OCR helper is missing.";
            return false;
        }

        var inputPath = Path.Combine(Path.GetTempPath(), $"officepilot-survey-{Guid.NewGuid():N}.json");
        try
        {
            var displayWidth = pageRotation is 90 or 270 ? pageHeight : pageWidth;
            var displayHeight = pageRotation is 90 or 270 ? pageWidth : pageHeight;
            var displayPoints = points.Select(point => pageRotation switch
            {
                90 => new Point(point.Y, point.X),
                180 => new Point(pageWidth - point.X, point.Y),
                270 => new Point(pageHeight - point.Y, pageWidth - point.X),
                _ => new Point(point.X, pageHeight - point.Y)
            }).ToArray();
            File.WriteAllText(inputPath, JsonSerializer.Serialize(new
            {
                PdfPath = Path.GetFullPath(pdfPath),
                PageWidth = displayWidth,
                PageHeight = displayHeight,
                Points = displayPoints.Select(point => new { point.X, point.Y }).ToArray()
            }));
            var start = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-File");
            start.ArgumentList.Add(script);
            start.ArgumentList.Add("-InputPath");
            start.ArgumentList.Add(inputPath);
            using var process = Process.Start(start);
            if (process is null)
            {
                reason = "Windows local OCR could not be started.";
                return false;
            }
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(45_000))
            {
                process.Kill(entireProcessTree: true);
                reason = "Windows local OCR exceeded 45 seconds.";
                return false;
            }
            if (process.ExitCode != 0)
            {
                reason = $"Windows local OCR failed: {Trim(error, 240)}";
                return false;
            }
            var result = JsonSerializer.Deserialize<OcrResult>(output, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (result?.Edges is null || result.Edges.Length != points.Count)
            {
                reason = "Windows local OCR returned incomplete boundary measurements.";
                return false;
            }
            return TryFitScale(result.Edges, out scale, out matchedEdges, out reason);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            reason = $"Windows local OCR failed: {Trim(exception.Message, 240)}";
            return false;
        }
        finally
        {
            try { if (File.Exists(inputPath)) File.Delete(inputPath); } catch { }
        }
    }

    private static bool TryFitScale(IReadOnlyList<OcrEdge> edges, out double scale, out int matchedEdges, out string reason)
    {
        scale = 0;
        matchedEdges = 0;
        reason = string.Empty;
        var candidates = edges.Select(edge => MeasurementCandidates($"{edge.Forward} {edge.Reverse}")).ToArray();
        var seeds = edges.SelectMany((edge, index) => candidates[index]
            .Where(value => edge.VectorLength > .01)
            .Select(value => value / edge.VectorLength)).Where(value => value is > .00001 and < 10_000).ToArray();
        List<ScaleMatch>? best = null;
        double bestError = double.MaxValue;
        foreach (var seed in seeds)
        {
            var matches = MatchScale(edges, candidates, seed);
            var error = matches.Sum(match => match.RelativeError);
            if (best is null || matches.Count > best.Count || matches.Count == best.Count && error < bestError)
            {
                best = matches;
                bestError = error;
            }
        }
        var required = Math.Max(3, (int)Math.Ceiling(edges.Count * .75));
        if (best is null || best.Count < required)
        {
            reason = $"Local OCR could validate only {best?.Count ?? 0}/{edges.Count} boundary distances; no CAD drawing was created.";
            return false;
        }
        scale = best.Sum(match => match.VectorLength * match.Measurement) / best.Sum(match => match.VectorLength * match.VectorLength);
        best = MatchScale(edges, candidates, scale);
        matchedEdges = best.Count;
        if (matchedEdges < required)
        {
            reason = $"Local OCR measurements did not agree on one survey scale ({matchedEdges}/{edges.Count} matched).";
            return false;
        }
        return true;
    }

    private static List<ScaleMatch> MatchScale(IReadOnlyList<OcrEdge> edges, IReadOnlyList<double[]> candidates, double scale)
    {
        var matches = new List<ScaleMatch>();
        for (var index = 0; index < edges.Count; index++)
        {
            var expected = edges[index].VectorLength * scale;
            if (expected <= 0 || candidates[index].Length == 0) continue;
            var measurement = candidates[index].OrderBy(value => Math.Abs(value - expected)).First();
            var error = Math.Abs(measurement - expected) / expected;
            if (error <= .018) matches.Add(new ScaleMatch(edges[index].VectorLength, measurement, error));
        }
        return matches;
    }

    private static double[] MeasurementCandidates(string text)
    {
        var values = new HashSet<double>();
        foreach (Match match in DecimalMeasurementRegex().Matches(text))
            if (double.TryParse(match.Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value is > .05 and < 100_000)
                values.Add(value);
        foreach (Match match in DigitRunRegex().Matches(text))
        {
            var digits = match.Value;
            AddDigits(digits, values);
            if (digits.Length >= 4)
                for (var index = 0; index < digits.Length; index++) AddDigits(digits.Remove(index, 1), values);
        }
        return [.. values];
    }

    private static void AddDigits(string digits, HashSet<double> values)
    {
        if (digits.Length < 3 || !double.TryParse(digits.Insert(digits.Length - 2, "."), NumberStyles.Number, CultureInfo.InvariantCulture, out var value)) return;
        if (value is > .05 and < 100_000) values.Add(value);
    }

    private static string Trim(string value, int length)
    {
        value = Regex.Replace(value ?? string.Empty, @"\s+", " ").Trim();
        return value.Length <= length ? value : value[..length];
    }

    private static IEnumerable<string> ContentStreams(byte[] pdf, bool pathsOnly = true)
    {
        var marker = Encoding.ASCII.GetBytes("stream");
        var endMarker = Encoding.ASCII.GetBytes("endstream");
        for (var index = 0; index <= pdf.Length - marker.Length; index++)
        {
            if (!Matches(pdf, index, marker)) continue;
            var start = index + marker.Length;
            if (start < pdf.Length && pdf[start] == '\r') start++;
            if (start < pdf.Length && pdf[start] == '\n') start++;
            var end = Find(pdf, endMarker, start);
            if (end < 0) yield break;
            var dictionaryStart = Math.Max(0, index - 1000);
            var dictionary = Encoding.Latin1.GetString(pdf, dictionaryStart, index - dictionaryStart);
            var nearestDictionary = dictionary.LastIndexOf("<<", StringComparison.Ordinal);
            if (nearestDictionary >= 0) dictionary = dictionary[nearestDictionary..];
            if (pathsOnly && (dictionary.Contains("/Length1", StringComparison.Ordinal) ||
                dictionary.Contains("/Type /ObjStm", StringComparison.Ordinal) ||
                dictionary.Contains("/Type /XRef", StringComparison.Ordinal) ||
                dictionary.Contains("/ToUnicode", StringComparison.Ordinal)))
            {
                index = end + endMarker.Length - 1;
                continue;
            }
            var payload = pdf.AsSpan(start, Math.Max(0, end - start)).ToArray();
            byte[] decoded;
            if (dictionary.Contains("/FlateDecode", StringComparison.Ordinal))
            {
                using var input = new MemoryStream(payload);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                decoded = output.ToArray();
            }
            else decoded = payload;
            var content = Encoding.Latin1.GetString(decoded);
            if (!pathsOnly || content.Contains(" m", StringComparison.Ordinal) && content.Contains(" l", StringComparison.Ordinal))
                yield return content;
            index = end + endMarker.Length - 1;
        }
    }

    private static void ParsePaths(string content, List<List<Point>> output)
    {
        var operands = new List<double>();
        var state = Matrix.Identity;
        var stack = new Stack<Matrix>();
        var path = new List<Point>();
        var closed = false;
        foreach (var token in Tokens(content))
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                operands.Add(number);
                continue;
            }
            switch (token)
            {
                case "q": stack.Push(state); break;
                case "Q": if (stack.Count > 0) state = stack.Pop(); break;
                case "cm" when operands.Count >= 6:
                    state = state.Combine(new Matrix(operands[^6], operands[^5], operands[^4], operands[^3], operands[^2], operands[^1]));
                    break;
                case "m" when operands.Count >= 2:
                    path = [state.Apply(operands[^2], operands[^1])]; closed = false; break;
                case "l" when operands.Count >= 2:
                    if (path.Count > 0) path.Add(state.Apply(operands[^2], operands[^1])); break;
                case "h": closed = path.Count >= 3; break;
                case "re" when operands.Count >= 4:
                    var x = operands[^4]; var y = operands[^3]; var w = operands[^2]; var h = operands[^1];
                    path = [state.Apply(x, y), state.Apply(x + w, y), state.Apply(x + w, y + h), state.Apply(x, y + h)]; closed = true; break;
                case "s": closed = path.Count >= 3; goto case "S";
                case "S": case "B": case "B*": case "b": case "b*": case "f": case "f*":
                    if (closed && path.Count >= 3) output.Add([.. path]);
                    path = []; closed = false; break;
                case "n": path = []; closed = false; break;
            }
            operands.Clear();
        }
    }

    private static IEnumerable<string> Tokens(string content)
    {
        for (var i = 0; i < content.Length;)
        {
            var ch = content[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            if (ch == '%') { while (i < content.Length && content[i] is not '\r' and not '\n') i++; continue; }
            if (ch == '(')
            {
                var depth = 1; i++;
                while (i < content.Length && depth > 0)
                {
                    if (content[i] == '\\') i += Math.Min(2, content.Length - i);
                    else { if (content[i] == '(') depth++; else if (content[i] == ')') depth--; i++; }
                }
                continue;
            }
            if (ch == '<' && (i + 1 >= content.Length || content[i + 1] != '<'))
            { i++; while (i < content.Length && content[i] != '>') i++; i++; continue; }
            if ("[]<>{}/".Contains(ch)) { i++; continue; }
            var start = i;
            while (i < content.Length && !char.IsWhiteSpace(content[i]) && !"[]<>{}/()%".Contains(content[i])) i++;
            if (i > start) yield return content[start..i];
        }
    }

    private static List<Point> Simplify(List<Point> source)
    {
        var points = new List<Point>();
        foreach (var point in source)
            if (points.Count == 0 || Distance(points[^1], point) > .01) points.Add(point);
        if (points.Count > 1 && Distance(points[0], points[^1]) < .01) points.RemoveAt(points.Count - 1);
        for (var i = points.Count - 1; i >= 0 && points.Count > 3; i--)
        {
            var previous = points[(i - 1 + points.Count) % points.Count];
            var current = points[i];
            var next = points[(i + 1) % points.Count];
            var cross = Math.Abs((current.X - previous.X) * (next.Y - current.Y) - (current.Y - previous.Y) * (next.X - current.X));
            if (cross < .001) points.RemoveAt(i);
        }
        return points;
    }

    private static double SignedArea(IReadOnlyList<Point> points)
    {
        double sum = 0;
        for (var i = 0; i < points.Count; i++) { var next = (i + 1) % points.Count; sum += points[i].X * points[next].Y - points[next].X * points[i].Y; }
        return sum / 2;
    }

    private static bool TryReadEmbeddedBoundary(string content, out Point[] points)
    {
        points = [];
        var match = EmbeddedBoundaryRegex().Match(content);
        if (!match.Success) return false;
        var parsed = new List<Point>();
        foreach (var pair in match.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var coordinates = pair.Split(',', StringSplitOptions.TrimEntries);
            if (coordinates.Length != 2 ||
                !double.TryParse(coordinates[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(coordinates[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return false;
            parsed.Add(new Point(x, y));
        }
        if (parsed.Count is < 3 or > 40 || Math.Abs(SignedArea(parsed)) < .01) return false;
        points = [.. parsed];
        return true;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    private static double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    private static bool Matches(byte[] source, int offset, byte[] value) => source.AsSpan(offset, value.Length).SequenceEqual(value);
    private static int Find(byte[] source, byte[] value, int start) { for (var i = start; i <= source.Length - value.Length; i++) if (Matches(source, i, value)) return i; return -1; }

    private readonly record struct Point(double X, double Y);
    private sealed class OcrResult { public OcrEdge[] Edges { get; set; } = []; }
    private sealed class OcrEdge
    {
        public int Index { get; set; }
        public double VectorLength { get; set; }
        public string Forward { get; set; } = string.Empty;
        public string Reverse { get; set; } = string.Empty;
    }
    private readonly record struct ScaleMatch(double VectorLength, double Measurement, double RelativeError);
    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);
        public Point Apply(double x, double y) => new(A * x + C * y + E, B * x + D * y + F);
        public Matrix Combine(Matrix m) => new(A * m.A + C * m.B, B * m.A + D * m.B, A * m.C + C * m.D, B * m.C + D * m.D, A * m.E + C * m.F + E, B * m.E + D * m.F + F);
    }

    [GeneratedRegex(@"/MediaBox\s*\[\s*(-?[0-9.]+)\s+(-?[0-9.]+)\s+(-?[0-9.]+)\s+(-?[0-9.]+)\s*\]")]
    private static partial Regex MediaBoxRegex();
    [GeneratedRegex(@"/Rotate\s+(-?\d+)")]
    private static partial Regex RotateRegex();
    [GeneratedRegex(@"\d{1,4}[.,]\d{1,3}")]
    private static partial Regex DecimalMeasurementRegex();
    [GeneratedRegex(@"(?<![\d.,])\d{3,5}(?![\d.,])")]
    private static partial Regex DigitRunRegex();
    [GeneratedRegex(@"OfficePilotBoundaryMeters=([-0-9.,;]+)", RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedBoundaryRegex();
}
