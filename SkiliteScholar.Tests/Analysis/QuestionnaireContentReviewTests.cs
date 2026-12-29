using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_ItemSectionBulkReview_IsVersionedRejectsForeignIdsAndCannotBeForgedByEditableMetadata()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950293", "Synthetic content review");
        var choice = Guid.NewGuid(); var numeric = Guid.NewGuid();
        var metadata = new QuestionnaireItemDesign(choice, null, QuestionnaireItemOrigin.ResearcherCreated)
            { AllowOtherOption = true, ContentReview = QuestionnaireContentReviewState.Approved, ContentReviewReason = "Client-supplied approval must be ignored" };
        var items = new SaveQuestionnaireQuestionRequest[]
        {
            new(choice, "Service", "Q01", "Choose the relevant service", QuestionnaireQuestionType.Dropdown, true, 0, ["Alpha", "Beta"]) { Design = metadata },
            new(numeric, "Service", "Q02", "Enter the service count", QuestionnaireQuestionType.Numeric, false, 1, [])
        };
        var q = await env.Questionnaires.CreateAuthoredAsync(workspace.Id,
            new("Reviewed local content", null, "Synthetic reviewers", "Content review behavior", QuestionnaireInstrumentDesign.Empty, items));
        var design = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, q.Id);
        Assert.All(design.Items, item => Assert.Equal(QuestionnaireContentReviewState.Pending, item.ContentReview));
        q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        q = await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SYNTHETIC-REVIEW", null, [new(choice, "Other: Gamma"), new(numeric, "3")]));
        var raw = q.Respondents.Single().Values.Single(v => v.QuestionId == choice);
        Assert.Equal("Other: Gamma", raw.RawValue); Assert.Null(raw.ValidationWarning);
        var request = new ReviewQuestionnaireContentRequest(workspace.Id, q.Id, q.DatasetRevision,
            [choice, numeric], QuestionnaireContentReviewState.Rejected, "The section needs a documented correction");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.Questionnaires.ReviewContentAsync(request with { QuestionIds = [Guid.NewGuid()] }));
        q = await env.Questionnaires.ReviewContentAsync(request);
        Assert.Equal(InstrumentApprovalState.Draft, q.InstrumentApproval);
        design = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, q.Id);
        Assert.All(design.Items, item => Assert.Equal(QuestionnaireContentReviewState.Rejected, item.ContentReview));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.ReviewContentAsync(request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved));
        Assert.Equal("Other: Gamma", q.Respondents.Single().Values.Single(v => v.QuestionId == choice).RawValue);
        q = await env.Questionnaires.ReviewContentAsync(request with { ExpectedRevision = q.DatasetRevision,
            State = QuestionnaireContentReviewState.Approved, Justification = "Explicitly reviewed the section wording and options" });
        q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        var amendment = new AmendQuestionnaireStructureRequest(workspace.Id, q.Id, q.DatasetRevision,
            [items[0] with { QuestionText = "Choose the service used during the last month" }, items[1]], "Define the recall period", true);
        var impact = await env.Questionnaires.PreviewAmendmentAsync(amendment);
        q = await env.Questionnaires.AmendStructureAsync(amendment with { ImpactFingerprint = impact.Fingerprint });
        design = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, q.Id);
        Assert.Equal(QuestionnaireContentReviewState.Pending, design.Items.Single(i => i.QuestionId == choice).ContentReview);
        Assert.Equal(QuestionnaireContentReviewState.Approved, design.Items.Single(i => i.QuestionId == numeric).ContentReview);
        Assert.Equal("Other: Gamma", q.Respondents.Single().Values.Single(v => v.QuestionId == choice).RawValue);
        Assert.NotEmpty(await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, q.Id));
    }
}
