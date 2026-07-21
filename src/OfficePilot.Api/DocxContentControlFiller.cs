using System.IO.Compression;
using System.Xml.Linq;

namespace OfficePilot;

public static class DocxContentControlFiller
{
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static void Fill(string templatePath, string destinationPath, IReadOnlyDictionary<string, string> fields)
    {
        if (!File.Exists(templatePath)) throw new FileNotFoundException("Contract template was not found.", templatePath);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.Copy(templatePath, destinationPath, overwrite: true);
        using var archive = ZipFile.Open(destinationPath, ZipArchiveMode.Update);
        var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidOperationException("The DOCX template has no Word document part.");
        XDocument document;
        using (var input = entry.Open()) document = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        foreach (var control in document.Descendants(Word + "sdt"))
        {
            var properties = control.Element(Word + "sdtPr");
            var alias = properties?.Element(Word + "alias")?.Attribute(Word + "val")?.Value;
            var title = properties?.Element(Word + "tag")?.Attribute(Word + "val")?.Value;
            var key = fields.Keys.FirstOrDefault(candidate =>
                candidate.Equals(alias, StringComparison.OrdinalIgnoreCase) ||
                candidate.Equals(title, StringComparison.OrdinalIgnoreCase));
            if (key is null) continue;
            var textNodes = control.Element(Word + "sdtContent")?.Descendants(Word + "t").ToArray() ?? [];
            if (textNodes.Length == 0) continue;
            textNodes[0].Value = fields[key];
            foreach (var node in textNodes.Skip(1)) node.Value = string.Empty;
        }
        entry.Delete();
        var replacement = archive.CreateEntry("word/document.xml", CompressionLevel.Optimal);
        using var output = replacement.Open();
        document.Save(output, SaveOptions.DisableFormatting);
    }
}
