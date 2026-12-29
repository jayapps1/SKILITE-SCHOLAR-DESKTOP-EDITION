using System.Text;
using System.Text.Json;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Immutable structure-only revision, suitable for an authorized local history viewer.</summary>
public sealed record QuestionnaireInstrumentRevisionDto(Guid Id, int RevisionNumber, string Reason,
    DateTime CreatedUtc, string SnapshotJson)
{
    /// <summary>Displays historical wording without exposing internal identifiers in the history reader.</summary>
    public string ReadableContent
    {
        get
        {
            using var document = JsonDocument.Parse(SnapshotJson);
            var root = document.RootElement;
            var text = new StringBuilder();
            text.AppendLine($"Instrument revision {RevisionNumber} — {CreatedUtc:u}");
            if (root.TryGetProperty("Title", out var title)) text.AppendLine(title.GetString());
            if (root.TryGetProperty("Questions", out var questions))
                foreach (var question in questions.EnumerateArray())
                {
                    text.AppendLine($"{question.GetProperty("VariableCode").GetString()}. {question.GetProperty("QuestionText").GetString()}");
                    if (question.TryGetProperty("Options", out var options))
                        foreach (var option in options.EnumerateArray()) text.AppendLine("  • " + option.GetProperty("Label").GetString());
                }
            return text.ToString();
        }
    }
}
