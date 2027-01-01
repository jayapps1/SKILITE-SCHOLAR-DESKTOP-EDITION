using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public sealed record AiTaskRoleDescriptor(
    AiTaskRole Role,
    string DisplayName,
    string Category,
    string RequiredCapability,
    string Description,
    bool InheritsEmbeddingDefault = false,
    bool RequiresNativeImageGeneration = false,
    bool RequiresVisionInput = false);

/// <summary>
/// Canonical human-readable catalog for researcher-facing AI task roles.
/// Prevents internal programming enum identifiers (e.g. ResearchAssistant, RagEmbeddings)
/// from being exposed directly in the UI.
/// </summary>
public static class AiTaskRoleCatalog
{
    public const string CategoryWritingAndResearch = "Writing and Research";
    public const string CategoryVisualIntelligence = "Visual Intelligence";
    public const string CategoryResearchDataAndEvidence = "Research Data and Evidence";

    private static readonly IReadOnlyList<AiTaskRoleDescriptor> AllTasks =
    [
        // Writing and Research
        new(AiTaskRole.AiDraftGeneration, "Academic Writing", CategoryWritingAndResearch, "Text Generation",
            "Research Writer section drafting, completion, and continuation."),
        new(AiTaskRole.ResearchAssistant, "Research Assistant", CategoryWritingAndResearch, "Text Generation",
            "Conversational research assistant and general academic queries."),
        new(AiTaskRole.LiteratureReview, "Literature Review", CategoryWritingAndResearch, "Text Generation",
            "Literature synthesis, comparison, and research gap exploration."),
        new(AiTaskRole.ResearchMethodology, "Research Methodology", CategoryWritingAndResearch, "Text Generation",
            "Methodology design, justification, and alignment guidance."),
        new(AiTaskRole.WritingImprovement, "Writing Improvement", CategoryWritingAndResearch, "Text Generation",
            "Rewriting, paraphrasing, clarity, and academic tone refinement."),
        new(AiTaskRole.ResearchPlanning, "Research Planning", CategoryWritingAndResearch, "Text Generation",
            "Research Starter aim, objective, and research question alignment."),
        new(AiTaskRole.TechnicalDocumentation, "Technical Documentation", CategoryWritingAndResearch, "Text Generation",
            "System architecture, methodology appendix, and technical explanations."),
        new(AiTaskRole.ManuscriptReview, "Manuscript Review", CategoryWritingAndResearch, "Text Generation",
            "Coherence checks, rubric review, and academic quality feedback."),

        // Visual Intelligence
        new(AiTaskRole.ImageGeneration, "Image Generation", CategoryVisualIntelligence, "Native Image Generation",
            "Proposed conceptual illustrations generated via native image-output models (not empirical evidence).",
            RequiresNativeImageGeneration: true),
        new(AiTaskRole.MultimodalAnalysis, "Image and Document Interpretation", CategoryVisualIntelligence, "Vision Input",
            "Vision-assisted interpretation of uploaded figures, charts, and visual evidence.",
            RequiresVisionInput: true),
        new(AiTaskRole.DiagramGeneration, "Diagram Generation", CategoryVisualIntelligence, "Text / Structured Output",
            "Structured editable Mermaid, UML, and ERD diagram source generation."),
        new(AiTaskRole.DiagramRefinement, "Diagram Refinement", CategoryVisualIntelligence, "Text / Structured Output",
            "Iterative refinement of structured Diagram Studio specifications."),

        // Research Data and Evidence
        new(AiTaskRole.QuestionnaireGeneration, "Questionnaire Generation", CategoryResearchDataAndEvidence, "Text Generation",
            "Drafting research instrument items aligned with study objectives."),
        new(AiTaskRole.QuestionnaireMappingAssistance, "Questionnaire Mapping Assistance", CategoryResearchDataAndEvidence, "Text Generation",
            "Optional AI-assisted semantic mapping of questionnaire items to objectives."),
        new(AiTaskRole.ResearchAnalysisAssistance, "Research Analysis Assistance", CategoryResearchDataAndEvidence, "Text Generation",
            "Optional AI narrative interpretation of deterministic statistical findings."),
        new(AiTaskRole.CitationAssistance, "Citation Assistance", CategoryResearchDataAndEvidence, "Text Generation",
            "Optional AI-assisted citation relevance and literature triage."),
        new(AiTaskRole.RagEmbeddings, "Source Indexing and Embeddings", CategoryResearchDataAndEvidence, "Embeddings",
            "Semantic vector indexing and passage retrieval for uploaded academic sources.",
            InheritsEmbeddingDefault: true)
    ];

    public static IReadOnlyList<AiTaskRoleDescriptor> GetConfigurableTasks() => AllTasks;

    public static bool IsGeneralDefaultSlot(AiTaskRole role) =>
        role is AiTaskRole.GeneralGenerationDefault or AiTaskRole.GeneralEmbeddingDefault;

    public static AiTaskRoleDescriptor GetDescriptor(AiTaskRole role) =>
        AllTasks.FirstOrDefault(t => t.Role == role)
        ?? new AiTaskRoleDescriptor(role, FormatFallbackName(role), CategoryWritingAndResearch, "Text Generation", "Research AI task.");

    public static string GetDisplayName(AiTaskRole role) => role switch
    {
        AiTaskRole.GeneralGenerationDefault => "General Generation Default",
        AiTaskRole.GeneralEmbeddingDefault => "General Embedding Default",
        _ => GetDescriptor(role).DisplayName
    };

    private static string FormatFallbackName(AiTaskRole role)
    {
        var raw = role.ToString();
        var chars = new List<char>(raw.Length + 6);
        for (var i = 0; i < raw.Length; i++)
        {
            if (i > 0 && char.IsUpper(raw[i]) && char.IsLower(raw[i - 1])) chars.Add(' ');
            chars.Add(raw[i]);
        }
        return new string(chars.ToArray());
    }
}
