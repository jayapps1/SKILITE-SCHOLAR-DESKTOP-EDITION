using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchAlignmentMatrixTests
{
    [Fact]
    public void ActualApprovedPlanLinks_ProvidePlannedCoverageWithoutClaimingCollectionOrAchievement()
    {
        var objective = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, "Assess customer satisfaction");
        var technical = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, "Verify engineering design");
        var input = new ResearchAlignmentInput(Guid.NewGuid(), Guid.NewGuid(), "current", 1, "Synthetic business study", null, null, "Business", false, [objective, technical]);
        var approved = new AlignmentEntryDto(Guid.NewGuid(), new(AlignmentComponentKind.Instrument, "Customer interview plan", "Documented purpose",
            Instrument: new("Interview", "Customers", "Baseline satisfaction", "Baseline", [objective.Id], [], ["satisfaction"], "Planned, not collected")), AlignmentReviewStatus.Approved, 1, "current", "Local");
        var rejected = approved with { Id = Guid.NewGuid(), Status = AlignmentReviewStatus.Rejected,
            Suggestion = approved.Suggestion with { Instrument = approved.Suggestion.Instrument! with { ObjectiveIds = [technical.Id] } } };
        var matrix = ResearchAlignmentMatrixBuilder.Build(new(input, [approved, rejected], []), []);
        Assert.Equal(2, matrix.Rows.Count);
        var row = matrix.Rows.Single(r => r.ObjectiveId == objective.Id);
        Assert.True(row.EvidencePlanned);
        Assert.False(row.DataCollected);
        Assert.Empty(row.ApprovedFindings);
        Assert.Contains("collection not established", row.CoverageStatus);
        Assert.False(matrix.Rows.Single(r => r.ObjectiveId == technical.Id).EvidencePlanned);
        Assert.Contains("With planned evidence: 1", matrix.Summary);
        Assert.Contains("does not establish objective achievement", matrix.Summary);
    }

    [Fact]
    public void SimulatedFinding_DoesNotEstablishGenuineEmpiricalCoverage()
    {
        var objective = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, "Assess satisfaction");
        var finding = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Finding, "Synthetic favourable finding", IsSimulated: true, RelatedIds: [objective.Id]);
        var input = new ResearchAlignmentInput(Guid.NewGuid(), Guid.NewGuid(), "current", 1, "Synthetic study", null, null, "Business", false, [objective, finding]);
        var matrix = ResearchAlignmentMatrixBuilder.Build(new(input, [], []), Array.Empty<QuestionnaireDetailDto>());
        Assert.Empty(Assert.Single(matrix.Rows).ApprovedFindings);
        Assert.False(matrix.Rows[0].DataCollected);
    }
}
