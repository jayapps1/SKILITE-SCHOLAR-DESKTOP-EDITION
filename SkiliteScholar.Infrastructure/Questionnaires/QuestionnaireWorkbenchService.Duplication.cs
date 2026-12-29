using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    /// <summary>Copies only instrument structure; original data, approvals and collection connections stay with their source.</summary>
    public async Task<QuestionnaireDetailDto> DuplicateInstrumentAsync(Guid workspaceId, Guid questionnaireId, string title,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > ResearchQuestionnaire.MaxTitleLength)
            throw new ArgumentException("Enter a copy title of 200 characters or fewer.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, true, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        if (source.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Restore the source instrument before duplicating it.");
        var originalDesign = NormalizeSections(ReadDesign(source), source);
        await ValidateDesignReferencesAsync(workspaceId, originalDesign, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var questionIds = source.Questions.ToDictionary(q => q.Id, _ => Guid.NewGuid());
        var sectionIds = originalDesign.Sections.ToDictionary(s => s.Id, _ => Guid.NewGuid());
        var copy = new ResearchQuestionnaire
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ResearcherId = actor, Title = title.Trim(),
            Description = source.Description, TargetPopulation = source.TargetPopulation, ResearchPurpose = source.ResearchPurpose,
            IsSimulated = QuestionnaireClassification.IsSimulated(source), CreatedUtc = now, UpdatedUtc = now
        };
        foreach (var item in source.Questions.OrderBy(q => q.DisplayOrder))
        {
            var next = new QuestionnaireQuestion
            {
                Id = questionIds[item.Id], QuestionnaireId = copy.Id, SectionTitle = item.SectionTitle, VariableCode = item.VariableCode,
                QuestionText = item.QuestionText, QuestionType = item.QuestionType, IsRequired = item.IsRequired, DisplayOrder = item.DisplayOrder,
                ScaleMin = item.ScaleMin, ScaleMax = item.ScaleMax, ScaleMinLabel = item.ScaleMinLabel, ScaleMaxLabel = item.ScaleMaxLabel,
                OriginalColumnHeader = item.OriginalColumnHeader, FieldRole = item.FieldRole, ClassificationConfidence = item.ClassificationConfidence,
                ClassificationConfirmed = item.ClassificationConfirmed, IsPotentialPiiField = item.IsPotentialPiiField,
                IsUnsupportedExternalType = item.IsUnsupportedExternalType, UnsupportedTypeNote = item.UnsupportedTypeNote,
                MappingStatus = item.Mappings.Count > 0 ? QuestionnaireMappingStatus.RequiresReview : QuestionnaireMappingStatus.Unmapped,
                CreatedUtc = now, UpdatedUtc = now
            };
            foreach (var option in item.Options)
                next.Options.Add(new() { Id = Guid.NewGuid(), QuestionId = next.Id, Label = option.Label, NumericValue = option.NumericValue, DisplayOrder = option.DisplayOrder });
            foreach (var mapping in item.Mappings)
                next.Mappings.Add(new() { Id = Guid.NewGuid(), QuestionId = next.Id, ResearchObjectiveId = mapping.ResearchObjectiveId,
                    ResearchQuestionId = mapping.ResearchQuestionId, TemplateSectionId = mapping.TemplateSectionId,
                    MappingNotes = mapping.MappingNotes, CreatedUtc = now });
            copy.Questions.Add(next);
        }
        var design = originalDesign with
        {
            GenerationOperationKey = null, QualityDecisions = [],
            Sections = originalDesign.Sections.Select(s => s with { Id = sectionIds[s.Id] }).ToArray(),
            Branches = originalDesign.Branches.Select(b => b with { QuestionId = questionIds[b.QuestionId],
                DestinationSectionId = b.DestinationSectionId.HasValue ? sectionIds[b.DestinationSectionId.Value] : null }).ToArray(),
            Items = originalDesign.Items.Select(item => PreserveContentDecision(item with { QuestionId = questionIds[item.QuestionId],
                SectionId = item.SectionId.HasValue ? sectionIds[item.SectionId.Value] : null }, null, true)).ToArray()
        };
        copy.InstrumentDesignJson = JsonSerializer.Serialize(design);
        CheckAuthoringActor(actor);
        db.ResearchQuestionnaires.Add(copy);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(copy, false);
    }
}
