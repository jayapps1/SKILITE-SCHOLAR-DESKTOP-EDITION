using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Infrastructure.Templates;

namespace SkiliteScholar.Tests.Templates;

public sealed class Batch5PackageSafetyTests
{
    [Theory]
    [InlineData("word/document.xml", "<!DOCTYPE document [<!ENTITY x 'expanded'>]><document>&x;</document>")]
    [InlineData("word/embeddings/oleObject1.bin", "opaque embedded object")]
    [InlineData("_rels/.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate' TargetMode='External' Target='https://example.invalid/template.dotm'/></Relationships>")]
    [InlineData("_rels/.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink' TargetMode='External' Target='file:///C:/private.txt'/></Relationships>")]
    public async Task TemplateImport_RejectsUnsafePackageBeforeSdkParsing(string payloadPath, string payload)
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch5-safety-{Guid.NewGuid():N}.docx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                if (payloadPath != "word/document.xml")
                {
                    using var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open());
                    writer.Write("<document xmlns='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><body/></document>");
                }
                using var payloadWriter = new StreamWriter(archive.CreateEntry(payloadPath).Open());
                payloadWriter.Write(payload);
            }
            var result = await new DocxTemplateImporter(NullLogger<DocxTemplateImporter>.Instance).InspectDocxAsync(path);
            Assert.False(result.Succeeded);
            Assert.Empty(result.DetectedHeadings);
            Assert.NotNull(result.ErrorMessage);
        }
        finally { File.Delete(path); }
    }
}
