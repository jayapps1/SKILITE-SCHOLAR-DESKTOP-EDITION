namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Produces an independent, fully editable workspace copy of the built-in Software Development
/// academic research template. Never shared or mutated across workspaces.
/// </summary>
public static class BuiltInSoftwareTemplateFactory
{
    public static ResearchTemplate CreateWorkspaceCopy(Guid workspaceId, DateTime utcNow)
    {
        var templateId = Guid.NewGuid();
        var template = new ResearchTemplate
        {
            Id = templateId,
            WorkspaceId = workspaceId,
            Name = "Software Development Research Template (Built-In)",
            Description = "Proposed five-chapter software engineering academic report structure with preliminary pages, section-specific guidance, references and appendices. Every section is editable.",
            Origin = TemplateOrigin.BuiltIn,
            Status = TemplateStatus.Draft,
            Revision = 1,
            ConcurrencyVersion = 1,
            Formatting = TemplateFormattingOptions.CreateDefault(),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        var topOrder = 0;

        ResearchTemplateSection AddTop(string title, SectionClassification cls, bool isNumbered, bool isOptional = false, TemplateSectionGuidance? guidance = null)
        {
            var sec = new ResearchTemplateSection
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = templateId,
                ParentSectionId = null,
                Title = title,
                Classification = cls,
                DisplayOrder = topOrder++,
                NestingLevel = 0,
                IsNumbered = isNumbered,
                IsOptional = isOptional,
                Guidance = guidance ?? new TemplateSectionGuidance(),
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            template.Sections.Add(sec);
            return sec;
        }

        void AddChild(ResearchTemplateSection parent, int order, string title, SectionClassification cls, bool isOptional = false, TemplateSectionGuidance? guidance = null)
        {
            template.Sections.Add(new ResearchTemplateSection
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = templateId,
                ParentSectionId = parent.Id,
                Title = title,
                Classification = cls,
                DisplayOrder = order,
                NestingLevel = parent.NestingLevel + 1,
                IsNumbered = true,
                IsOptional = isOptional,
                Guidance = guidance ?? new TemplateSectionGuidance(),
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            });
        }

        // Preliminary pages
        AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
        AddTop("Declaration", SectionClassification.PreliminaryPage, isNumbered: false);
        AddTop("Dedication", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
        AddTop("Acknowledgements", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
        AddTop("Abstract", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new TemplateSectionGuidance
        {
            Purpose = "Concise overview of the problem, software solution, methodology, implementation and evaluation findings.",
            TargetWordCount = 250,
            MinWordCount = 150,
            MaxWordCount = 350,
            AvoidInformation = "Citations, figures, tables or undefined acronyms."
        });
        AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);
        AddTop("List of Figures", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
        AddTop("List of Tables", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
        AddTop("List of Abbreviations", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);

        // Chapter 1 — Introduction
        var ch1 = AddTop("Introduction", SectionClassification.Chapter, isNumbered: true);
        AddChild(ch1, 0, "Background of the Study", SectionClassification.Background, guidance: new TemplateSectionGuidance
        {
            Purpose = "Establish domain context and why the software problem matters.",
            TargetWordCount = 500,
            RequireCitations = true,
            RequireAcademicSources = true
        });
        AddChild(ch1, 1, "Problem Statement", SectionClassification.ProblemStatement, guidance: new TemplateSectionGuidance
        {
            Purpose = "Articulate the specific real-world and technical problem addressed by the proposed software.",
            RequiredTopics = "Existing undesirable situation; affected stakeholders; technical challenges; evidence-backed gap; justification for the proposed software.",
            TargetWordCount = 350,
            RequireCitations = true,
            RequireAcademicSources = true
        });
        AddChild(ch1, 2, "Research Aim", SectionClassification.ResearchAim, guidance: new TemplateSectionGuidance { TargetWordCount = 80 });
        AddChild(ch1, 3, "Specific Objectives", SectionClassification.ResearchObjectives, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });
        AddChild(ch1, 4, "Research Questions", SectionClassification.ResearchQuestions, isOptional: true, guidance: new TemplateSectionGuidance { TargetWordCount = 120 });
        AddChild(ch1, 5, "Significance of the Study", SectionClassification.Custom, guidance: new TemplateSectionGuidance { TargetWordCount = 250 });
        AddChild(ch1, 6, "Scope of the Study", SectionClassification.Custom, guidance: new TemplateSectionGuidance { TargetWordCount = 200 });
        AddChild(ch1, 7, "Limitations", SectionClassification.Custom, guidance: new TemplateSectionGuidance { TargetWordCount = 180 });
        AddChild(ch1, 8, "Organization of the Study", SectionClassification.Custom, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });

        // Chapter 2 — Literature Review
        var ch2 = AddTop("Literature Review", SectionClassification.Chapter, isNumbered: true);
        AddChild(ch2, 0, "Introduction", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });
        AddChild(ch2, 1, "Conceptual Review", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 600, RequireCitations = true, RequireAcademicSources = true });
        AddChild(ch2, 2, "Theoretical Review", SectionClassification.LiteratureReview, isOptional: true, guidance: new TemplateSectionGuidance { TargetWordCount = 450, RequireCitations = true, RequireAcademicSources = true });
        AddChild(ch2, 3, "Review of Existing Systems", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 700, RequireCitations = true, RequireAcademicSources = true });
        AddChild(ch2, 4, "Review of Relevant Technologies", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 500, RequireCitations = true });
        AddChild(ch2, 5, "Comparative Analysis", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 400, DiagramOrTableExpectations = "Include a comparative literature review matrix table." });
        AddChild(ch2, 6, "Identified Research Gap", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 250, RequireCitations = true });
        AddChild(ch2, 7, "Chapter Summary", SectionClassification.LiteratureReview, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });

        // Chapter 3 — Methodology and System Design
        var ch3 = AddTop("Methodology and System Design", SectionClassification.Chapter, isNumbered: true);
        AddChild(ch3, 0, "Introduction", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });
        AddChild(ch3, 1, "Research Methodology", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 350, RequireCitations = true });
        AddChild(ch3, 2, "Software Development Methodology", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 350, RequireCitations = true });
        AddChild(ch3, 3, "Requirements Gathering", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch3, 4, "Functional Requirements", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 350 });
        AddChild(ch3, 5, "Non-Functional Requirements", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch3, 6, "System Analysis", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch3, 7, "System Architecture", SectionClassification.SystemArchitecture, guidance: new TemplateSectionGuidance { TargetWordCount = 400, DiagramOrTableExpectations = "System architecture diagram." });
        AddChild(ch3, 8, "Use Case Diagram", SectionClassification.SystemArchitecture, guidance: new TemplateSectionGuidance { TargetWordCount = 250, DiagramOrTableExpectations = "UML use case diagram." });
        AddChild(ch3, 9, "System Flowcharts", SectionClassification.SystemArchitecture, guidance: new TemplateSectionGuidance { TargetWordCount = 250, DiagramOrTableExpectations = "Process or workflow flowchart." });
        AddChild(ch3, 10, "Database Design", SectionClassification.DatabaseDesign, guidance: new TemplateSectionGuidance { TargetWordCount = 350, DiagramOrTableExpectations = "Schema table definitions." });
        AddChild(ch3, 11, "Entity Relationship Diagram", SectionClassification.DatabaseDesign, guidance: new TemplateSectionGuidance { TargetWordCount = 200, DiagramOrTableExpectations = "Entity Relationship Diagram (ERD)." });
        AddChild(ch3, 12, "Interface Design", SectionClassification.SystemArchitecture, guidance: new TemplateSectionGuidance { TargetWordCount = 250 });
        AddChild(ch3, 13, "Chapter Summary", SectionClassification.Methodology, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });

        // Chapter 4 — Implementation and Testing
        var ch4 = AddTop("Implementation and Testing", SectionClassification.Chapter, isNumbered: true);
        AddChild(ch4, 0, "Introduction", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });
        AddChild(ch4, 1, "Development Environment", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 250, RequireProjectEvidence = true });
        AddChild(ch4, 2, "System Implementation", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 650, RequireProjectEvidence = true });
        AddChild(ch4, 3, "Database Implementation", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 350, RequireProjectEvidence = true });
        AddChild(ch4, 4, "System Interfaces", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 350, RequireProjectEvidence = true, DiagramOrTableExpectations = "Annotated UI screenshots." });
        AddChild(ch4, 5, "Testing Methodology", SectionClassification.Testing, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch4, 6, "Test Cases and Results", SectionClassification.Testing, guidance: new TemplateSectionGuidance { TargetWordCount = 500, RequireProjectEvidence = true, DiagramOrTableExpectations = "Test results table." });
        AddChild(ch4, 7, "Discussion of Findings", SectionClassification.Results, guidance: new TemplateSectionGuidance { TargetWordCount = 450, RequireCitations = true, RequireProjectEvidence = true });
        AddChild(ch4, 8, "Chapter Summary", SectionClassification.Implementation, guidance: new TemplateSectionGuidance { TargetWordCount = 150 });

        // Chapter 5 — Summary, Conclusion and Recommendations
        var ch5 = AddTop("Summary, Conclusion and Recommendations", SectionClassification.Chapter, isNumbered: true);
        AddChild(ch5, 0, "Summary of the Project", SectionClassification.Conclusion, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch5, 1, "Summary of Findings", SectionClassification.Results, guidance: new TemplateSectionGuidance { TargetWordCount = 300 });
        AddChild(ch5, 2, "Achievement of Objectives", SectionClassification.Conclusion, guidance: new TemplateSectionGuidance { TargetWordCount = 350 });
        AddChild(ch5, 3, "Conclusion", SectionClassification.Conclusion, guidance: new TemplateSectionGuidance { TargetWordCount = 250 });
        AddChild(ch5, 4, "Recommendations", SectionClassification.Recommendations, guidance: new TemplateSectionGuidance { TargetWordCount = 250 });
        AddChild(ch5, 5, "Future Enhancements", SectionClassification.Recommendations, isOptional: true, guidance: new TemplateSectionGuidance { TargetWordCount = 200 });

        // References & Appendices
        AddTop("References", SectionClassification.References, isNumbered: false);
        AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);

        template.Revisions.Add(new TemplateRevision
        {
            Id = Guid.NewGuid(),
            ResearchTemplateId = templateId,
            RevisionNumber = 1,
            Summary = "Created from built-in Software Development research template.",
            SectionCount = template.Sections.Count,
            CreatedUtc = utcNow
        });

        return template;
    }
}
