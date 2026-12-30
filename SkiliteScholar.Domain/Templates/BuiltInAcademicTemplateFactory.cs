using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Domain.Templates;

/// <summary>Creates a new editable starting structure for non-software research. Existing
/// templates are never rewritten when the discipline changes; institutional rules take priority.</summary>
public static class BuiltInAcademicTemplateFactory
{
    public static ResearchTemplate CreateWorkspaceCopy(Guid workspaceId, DateTime utcNow, ResearchDocumentType documentType)
    {
        var proposal = ResearchDocumentTypeMetadata.IsProposal(documentType);
        var template = new ResearchTemplate
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId,
            Name = $"Academic {ResearchDocumentTypeMetadata.GetDisplayName(documentType)} (Built-In)",
            Description = "Editable starting structure. Adapt sections to your discipline, methodology and institution; no survey, software implementation or fixed chapter count is required.",
            Origin = TemplateOrigin.BuiltIn, Status = TemplateStatus.Draft, Revision = 1, ConcurrencyVersion = 1,
            Formatting = TemplateFormattingOptions.CreateDefault(), CreatedUtc = utcNow, UpdatedUtc = utcNow
        };
        void Add(string title, SectionClassification classification, string purpose, bool optional = false)
        {
            template.Sections.Add(new ResearchTemplateSection
            {
                Id = Guid.NewGuid(), ResearchTemplateId = template.Id, Title = title, Classification = classification,
                DisplayOrder = template.Sections.Count, NestingLevel = 0, IsNumbered = classification != SectionClassification.PreliminaryPage,
                IsOptional = optional, CreatedUtc = utcNow, UpdatedUtc = utcNow,
                Guidance = new TemplateSectionGuidance { Purpose = purpose,
                    AvoidInformation = "Invented citations, participants, ethics approvals, completed activities or findings. Follow approved research and verified evidence." }
            });
        }
        Add("Title Page", SectionClassification.PreliminaryPage, "Use the researcher's approved title and institutional format.");
        Add(proposal ? "Proposal Overview" : "Abstract", SectionClassification.PreliminaryPage,
            proposal ? "Summarize the planned study and expected contribution, without claiming completed findings." : "Summarize the actual study and verified findings; identify any remaining work honestly.");
        Add("Background and Research Problem", SectionClassification.Background, "Explain the documented setting, problem, significance and scope with appropriate literature.");
        Add("Research Aim and Objectives", SectionClassification.ResearchObjectives, "Retain the current approved aim and objectives. Do not infer achievement from instrument mappings.");
        Add("Research Questions", SectionClassification.ResearchQuestions, "Use approved academic questions where appropriate; hypotheses and survey items are not universally required.", optional: true);
        Add("Literature and Conceptual Framework", SectionClassification.LiteratureReview, "Synthesize verified literature and explain the relevant theoretical or conceptual framing.");
        Add(proposal ? "Proposed Research Methods" : "Research Methods", SectionClassification.Methodology,
            "Describe the approved qualitative, quantitative, mixed, experimental, documentary or other design. Explain sampling or corpus selection, analysis and ethics as relevant; do not assume a questionnaire.");
        Add(proposal ? "Expected Contribution and Work Plan" : "Findings and Discussion", proposal ? SectionClassification.Custom : SectionClassification.Results,
            proposal ? "Describe expected contributions, feasible activities and resources as plans, not results." : "Use only current approved genuine findings for empirical claims. Keep simulations distinct and explain limitations and denominators.");
        Add(proposal ? "Scope and Anticipated Limitations" : "Conclusions and Limitations", SectionClassification.Conclusion,
            "Relate conclusions or expected contributions to the research questions and available evidence; retain unresolved limitations.");
        Add("References", SectionClassification.References, "Include only verified cited sources using the selected citation style.");
        Add("Appendices", SectionClassification.Appendix, "Include authorized supporting instruments or documents as appropriate; protect respondent privacy.", optional: true);
        return template;
    }
}
