using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Theory]
    [InlineData(AcademicSourceType.Dataset)]
    [InlineData(AcademicSourceType.Standard)]
    [InlineData(AcademicSourceType.SoftwareDocumentation)]
    [InlineData(AcademicSourceType.GovernmentReport)]
    [InlineData(AcademicSourceType.Other)]
    public async Task Batch5_ReferenceInterchange_PreservesFullDate_CorporateAuthors_AndDeclaredRisType(AcademicSourceType type)
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var reference = await harness.ReferenceLibrary.SaveReferenceAsync(new(harness.WorkspaceId, null,
            "Synthetic Unicode metadata: étude", type,
            [new ReferenceAuthorInput("Research Council, Ghana", IsOrganization: true),
             new ReferenceAuthorInput("Ama de Souza", "de Souza", "Ama"),
             new ReferenceAuthorInput("Editorial Council", IsOrganization: true, IsEditor: true)],
            PublicationYear: 2024, PublicationDate: "2024-03-19", AccessDate: "2026-12-31",
            Language: "en", Isbn: "9780306406157", Issn: "1234-567X", ArticleNumber: "e1234"));
        var parser = new ReferenceMetadataParser();
        var ris = await harness.ReferenceLibrary.ExportRisAsync(harness.WorkspaceId, [reference.Id]);
        var parsedRis = await parser.ParseTextAsync(ris);
        Assert.True(parsedRis.Succeeded);
        var metadata = Assert.Single(parsedRis.Candidates).Metadata;
        Assert.Equal(type, metadata.SourceType);
        Assert.Equal(reference.PublicationDate, metadata.PublicationDate);
        Assert.Equal(reference.AccessDate, metadata.AccessDate);
        Assert.Equal(reference.Title, metadata.Title);
        Assert.Equal(reference.Isbn, metadata.Isbn);
        Assert.Equal(reference.Issn, metadata.Issn);
        Assert.Equal(reference.ArticleNumber, metadata.ArticleNumber);
        Assert.Collection(metadata.Authors,
            a => { Assert.True(a.IsOrganization); Assert.Equal("Research Council, Ghana", a.DisplayName); },
            a => { Assert.False(a.IsOrganization); Assert.Equal("de Souza", a.FamilyName); Assert.Equal("Ama", a.GivenName); },
            a => { Assert.True(a.IsOrganization); Assert.True(a.IsEditor); Assert.Equal("Editorial Council", a.DisplayName); });
        var bib = await harness.ReferenceLibrary.ExportBibTeXAsync(harness.WorkspaceId, [reference.Id]);
        var parsedBib = await parser.ParseTextAsync(bib);
        Assert.True(parsedBib.Succeeded);
        Assert.Equal(reference.PublicationDate, Assert.Single(parsedBib.Candidates).Metadata.PublicationDate);
    }
}
