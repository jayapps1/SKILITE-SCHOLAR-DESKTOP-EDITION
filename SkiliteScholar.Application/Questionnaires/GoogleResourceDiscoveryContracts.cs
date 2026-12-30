namespace SkiliteScholar.Application.Questionnaires;

public enum GoogleResourceKind { Form, Spreadsheet }

/// <summary>Metadata only. Selection supplies an editor link to the existing reviewed import workflow.</summary>
public sealed record GoogleResourceChoice(string Id, string Title, GoogleResourceKind Kind)
{
    public string ImportLink => Kind == GoogleResourceKind.Form
        ? $"https://docs.google.com/forms/d/{Uri.EscapeDataString(Id)}/edit"
        : $"https://docs.google.com/spreadsheets/d/{Uri.EscapeDataString(Id)}/edit";
}

public sealed record GoogleResourceDiscoveryResult(IReadOnlyList<GoogleResourceChoice> Resources,
    string Message, bool IsComplete);

/// <summary>Lists only files accessible under an already granted per-file Google permission.
/// Never broadens authorization, publishes a resource, or replaces URL/ID import.</summary>
public interface IGoogleResourceDiscoveryService
{
    Task<GoogleResourceDiscoveryResult> FindResourcesAsync(Guid workspaceId, GoogleResourceKind kind,
        CancellationToken cancellationToken = default);
}
