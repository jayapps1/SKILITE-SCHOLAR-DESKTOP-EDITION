using System.Text.Json;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Projects collection-time structure onto current items. It never edits stored answers or treats
/// an old response as an answer to a newly introduced or materially different measurement.
/// </summary>
internal sealed class InstrumentResponseAvailability : IDisposable
{
    private readonly ResearchQuestionnaire _questionnaire;
    private readonly Dictionary<Guid, JsonDocument> _versions = [];
    private readonly string _currentStage;
    private readonly QuestionnaireInstrumentDesign _currentDesign;

    public InstrumentResponseAvailability(ResearchQuestionnaire questionnaire)
    {
        _questionnaire = questionnaire;
        _currentStage = ReadStage(questionnaire.InstrumentDesignJson);
        _currentDesign = questionnaire.InstrumentDesignJson is null ? QuestionnaireInstrumentDesign.Empty
            : JsonSerializer.Deserialize<QuestionnaireInstrumentDesign>(questionnaire.InstrumentDesignJson) ?? QuestionnaireInstrumentDesign.Empty;
        foreach (var version in questionnaire.InstrumentRevisions)
        {
            try { _versions[version.Id] = JsonDocument.Parse(version.SnapshotJson); }
            catch (JsonException) { /* An unreadable snapshot requires review; current measurement must not be assumed. */ }
        }
    }

    public QuestionnaireResponseDisposition Get(QuestionnaireRespondent respondent, QuestionnaireQuestion item)
    {
        var stored = respondent.Values.FirstOrDefault(v => v.QuestionId == item.Id);
        if (stored?.Disposition is { } disposition && disposition != QuestionnaireResponseDisposition.Applicable) return disposition;
        if (!respondent.InstrumentRevisionId.HasValue) return QuestionnaireResponseDisposition.Applicable;
        if (!_versions.TryGetValue(respondent.InstrumentRevisionId.Value, out var version)) return QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired;
        var root = version.RootElement;
        if (!root.TryGetProperty("Id", out var id) || id.GetGuid() != _questionnaire.Id || !root.TryGetProperty("Questions", out var questions))
            return QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired;
        var previous = questions.EnumerateArray().FirstOrDefault(q => q.GetProperty("Id").GetGuid() == item.Id);
        if (previous.ValueKind == JsonValueKind.Undefined) return QuestionnaireResponseDisposition.NotAskedInInstrumentRevision;
        var type = previous.GetProperty("QuestionType");
        var typeMatches = type.ValueKind == JsonValueKind.Number ? type.GetInt32() == (int)item.QuestionType : type.GetString() == item.QuestionType.ToString();
        var oldOptions = previous.GetProperty("Options").EnumerateArray().Select(o => o.GetProperty("Label").GetString()).ToArray();
        var oldScores = previous.GetProperty("Options").EnumerateArray().Select(o => o.TryGetProperty("NumericValue", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : (double?)null).ToArray();
        var oldDesign = root.TryGetProperty("Design", out var oldDesignElement)
            ? oldDesignElement.Deserialize<QuestionnaireInstrumentDesign>() : null;
        var oldStage = root.TryGetProperty("Design", out var design) ? ReadStageElement(design) : "Undocumented";
        if (!typeMatches || previous.GetProperty("QuestionText").GetString() != item.QuestionText
            || ReadInt(previous, "ScaleMin") != item.ScaleMin || ReadInt(previous, "ScaleMax") != item.ScaleMax
            || ReadText(previous, "ScaleMinLabel") != item.ScaleMinLabel || ReadText(previous, "ScaleMaxLabel") != item.ScaleMaxLabel
            || !oldOptions.SequenceEqual(item.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label))
            || !oldScores.SequenceEqual(item.Options.OrderBy(o => o.DisplayOrder).Select(o => o.NumericValue))
            || QuestionnaireResponseRules.Signature(oldDesign?.Items.SingleOrDefault(i => i.QuestionId == item.Id))
                != QuestionnaireResponseRules.Signature(_currentDesign.Items.SingleOrDefault(i => i.QuestionId == item.Id))
            || oldStage != _currentStage || ReadText(root, "TargetPopulation") != _questionnaire.TargetPopulation || ReadText(root, "ResearchPurpose") != _questionnaire.ResearchPurpose)
            return QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired;
        return QuestionnaireResponseDisposition.Applicable;
    }

    /// <summary>Applies derived flags only to an explicitly untracked analysis graph, never to persisted response entities.</summary>
    public static void ApplyToReadOnlyGraph(ResearchQuestionnaire questionnaire)
    {
        using var projection = new InstrumentResponseAvailability(questionnaire);
        foreach (var respondent in questionnaire.Respondents)
            foreach (var item in questionnaire.Questions)
            {
                var disposition = projection.Get(respondent, item);
                if (disposition == QuestionnaireResponseDisposition.Applicable) continue;
                var cell = respondent.Values.FirstOrDefault(v => v.QuestionId == item.Id);
                if (cell is null) respondent.Values.Add(new() { Id = Guid.NewGuid(), RespondentId = respondent.Id, QuestionId = item.Id, Disposition = disposition });
                else cell.Disposition = disposition;
            }
    }

    private static int? ReadInt(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
    private static string? ReadText(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string ReadStageElement(JsonElement element) => ReadText(element, "CollectionStage") ?? "Undocumented";
    private static string ReadStage(string? json)
    {
        if (json is null) return "Undocumented";
        using var document = JsonDocument.Parse(json);
        return ReadStageElement(document.RootElement);
    }

    public void Dispose() { foreach (var document in _versions.Values) document.Dispose(); }
}
