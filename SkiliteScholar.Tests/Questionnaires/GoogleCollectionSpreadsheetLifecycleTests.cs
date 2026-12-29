using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    public async Task IndependentMirrorUsesRawAppendOnlyEventsAndRecoversLostAppendWithoutDuplicateRows()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900051");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(published.Succeeded);
        google.Responses.Add(google.Response("response-one", "=SUM(1,2)"));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        var p = Assert.Single(await service.ListPublicationsAsync(q.WorkspaceId, q.Id));
        google.LoseNextAppendResponse = true;
        var request = new GoogleSpreadsheetConnectionRequest(q.WorkspaceId, p.Id, GoogleSpreadsheetMode.IndependentMirror, null, true, p.Version);
        var uncertain = await service.ConnectSpreadsheetAsync(request);
        Assert.False(uncertain.Succeeded); Assert.True(uncertain.RequiresReconciliation);
        Assert.Equal(1, google.SheetsCreated); Assert.Equal(1, google.MirrorAppends);
        Assert.Equal(2, google.MirrorRows.Count); // One header plus one stable response-version event.
        Assert.Contains("=SUM(1,2)", google.MirrorRows[1]![6]!.GetValue<string>());
        p = Assert.Single(await service.ListPublicationsAsync(q.WorkspaceId, q.Id));
        var recovered = await PublishingService(h, google).ConnectSpreadsheetAsync(request with { ExpectedPublicationVersion = p.Version });
        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Equal(GoogleSpreadsheetMode.IndependentMirror, recovered.Publication!.SpreadsheetMode);
        Assert.Equal("synthetic_sheet_123", recovered.Publication.SpreadsheetId);
        Assert.Equal(1, google.SheetsCreated); Assert.Equal(1, google.MirrorAppends); Assert.Equal(2, google.MirrorRows.Count);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.DoesNotContain(await db.GoogleCollectionOperations.ToListAsync(), o => o.Kind == GoogleCollectionOperationKind.Spreadsheet && o.State == GoogleCollectionOperationState.Uncertain);
    }

    [Fact]
    public async Task MirrorDetectsExternalHeaderEditsAndNeverWritesAnUnrelatedExistingSheet()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900052");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        var p = published.Publication!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConnectSpreadsheetAsync(new(q.WorkspaceId, p.Id,
            GoogleSpreadsheetMode.IndependentMirror, "unrelated_sheet_123", true, p.Version)));
        Assert.Equal(0, google.SheetsCreated);
        var mirror = await service.ConnectSpreadsheetAsync(new(q.WorkspaceId, p.Id, GoogleSpreadsheetMode.IndependentMirror, null, true, p.Version));
        Assert.True(mirror.Succeeded, mirror.Message); p = mirror.Publication!;
        google.MirrorRows[0]![0] = "Researcher changed this header";
        var refused = await service.ConnectSpreadsheetAsync(new(q.WorkspaceId, p.Id, GoogleSpreadsheetMode.IndependentMirror, null, true, p.Version));
        Assert.False(refused.Succeeded);
        Assert.Equal("Researcher changed this header", google.MirrorRows[0]![0]!.GetValue<string>());
        Assert.Equal(1, google.MirrorAppends);
    }

    [Fact]
    public async Task NativeLinkRequiresFormsReadbackAndSpreadsheetPermissionFailureIsSanitized()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900053");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        var request = new GoogleSpreadsheetConnectionRequest(q.WorkspaceId, published.Publication!.Id,
            GoogleSpreadsheetMode.NativeLinkedVerified, "existing_sheet_123", false, published.Publication.Version);
        var unlinked = await service.ConnectSpreadsheetAsync(request);
        Assert.False(unlinked.Succeeded); Assert.Equal(GoogleSpreadsheetMode.None, unlinked.Publication!.SpreadsheetMode);
        google.LinkedSheetId = "existing_sheet_123";
        var linked = await service.ConnectSpreadsheetAsync(request);
        Assert.True(linked.Succeeded, linked.Message);
        Assert.Equal(GoogleSpreadsheetMode.NativeLinkedVerified, linked.Publication!.SpreadsheetMode);
        Assert.Equal(0, google.SheetsCreated); Assert.Equal(0, google.MirrorAppends);
        google.DenySpreadsheetAccess = true;
        var error = await Assert.ThrowsAsync<GoogleCollectionTransportException>(() => service.ConnectSpreadsheetAsync(request with { ExpectedPublicationVersion = linked.Publication.Version }));
        Assert.DoesNotContain("PRIVATE", error.ToString());
    }

    [Fact]
    public async Task ExplicitCloseAndOpenAreReadBackAndPreserveCollectedRows()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900054");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("response-one", "Preserved answer"));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        var p = Assert.Single(await service.ListPublicationsAsync(q.WorkspaceId, q.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetCollectionOpenAsync(q.WorkspaceId, p.Id, p.Version, false, false));
        var closed = await service.SetCollectionOpenAsync(q.WorkspaceId, p.Id, p.Version, false, true);
        Assert.True(closed.Succeeded, closed.Message); Assert.Equal(GoogleCollectionState.Closed, closed.Publication!.Collection);
        var opened = await service.SetCollectionOpenAsync(q.WorkspaceId, p.Id, closed.Publication.Version, true, true);
        Assert.True(opened.Succeeded, opened.Message); Assert.Equal(GoogleCollectionState.AcceptingResponses, opened.Publication!.Collection);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(1, await db.QuestionnaireRespondents.CountAsync());
        Assert.Equal("Preserved answer", (await db.QuestionnaireResponseValues.SingleAsync()).RawValue);
    }

    [Theory]
    [InlineData("valid_form_123'; fetch('bad')", null)]
    [InlineData("valid_form_123", "https://untrusted.invalid/script")]
    public void NativeSetupRejectsInjectedCodeOrUrls(string formId, string? sheetId)
        => Assert.Throws<ArgumentException>(() => GoogleNativeLinkSetupScript.Build(formId, sheetId, false));

    [Fact]
    public void OptionalNativeSetupIsFixedReviewedCodeWithIdentityReceiptAndNoPublicDeployment()
    {
        var script = GoogleNativeLinkSetupScript.Build("valid_form_123", null, true);
        Assert.Contains("FormApp.DestinationType.SPREADSHEET", script);
        Assert.Contains("PropertiesService.getUserProperties()", script);
        var start = script.IndexOf("SpreadsheetApp.create(", StringComparison.Ordinal) + "SpreadsheetApp.create(".Length;
        var end = script.IndexOf(").getId()", start, StringComparison.Ordinal);
        var title = JsonSerializer.Deserialize<string>(script[start..end])!;
        Assert.StartsWith(GooglePublicationCompiler.SimulationLabel, title);
        Assert.DoesNotContain("doGet(", script); Assert.DoesNotContain("doPost(", script);
        Assert.DoesNotContain("UrlFetchApp", script); Assert.DoesNotContain("setSharing", script);
    }
}
