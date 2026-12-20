using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Produces an independent, fully editable workspace copy of the built-in Software Development
/// academic template tailored to the workspace's <see cref="ResearchDocumentType"/>.
/// Never imposes a universal five-chapter structure and never shares mutable state across workspaces.
/// </summary>
public static class BuiltInSoftwareTemplateFactory
{
    public static ResearchTemplate CreateWorkspaceCopy(Guid workspaceId, DateTime utcNow) =>
        CreateWorkspaceCopy(workspaceId, utcNow, ResearchDocumentType.FinalYearProjectReport);

    public static ResearchTemplate CreateWorkspaceCopy(
        Guid workspaceId,
        DateTime utcNow,
        ResearchDocumentType documentType)
    {
        if (documentType != ResearchDocumentType.FinalYearProjectReport)
        {
            return CreateDocumentTypeVariant(workspaceId, utcNow, documentType);
        }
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
            Summary = "Created from built-in Software Development Final-Year Project Report template.",
            SectionCount = template.Sections.Count,
            CreatedUtc = utcNow
        });

        return template;
    }

    private static ResearchTemplate CreateDocumentTypeVariant(
        Guid workspaceId,
        DateTime utcNow,
        ResearchDocumentType documentType)
    {
        var typeName = ResearchDocumentTypeMetadata.GetDisplayName(documentType);
        var templateId = Guid.NewGuid();
        var template = new ResearchTemplate
        {
            Id = templateId,
            WorkspaceId = workspaceId,
            Name = $"{typeName} Template (Built-In)",
            Description = $"Editable built-in Software Development {typeName} template. {ResearchDocumentTypeMetadata.GetShortDescription(documentType)}",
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

        switch (documentType)
        {
            case ResearchDocumentType.ProjectProposal:
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Executive Summary", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new() { Purpose = "Summarize the proposed software problem, planned solution, methodology, and expected impact.", TargetWordCount = 220 });
                AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);

                var pp1 = AddTop("Project Background and Problem Statement", SectionClassification.Chapter, isNumbered: true);
                AddChild(pp1, 0, "Background and Motivation", SectionClassification.Background, guidance: new() { TargetWordCount = 400, RequireCitations = true });
                AddChild(pp1, 1, "Problem Statement", SectionClassification.ProblemStatement, guidance: new() { TargetWordCount = 300, RequireCitations = true });
                AddChild(pp1, 2, "Project Aim and Specific Objectives", SectionClassification.ResearchObjectives, guidance: new() { TargetWordCount = 200 });
                AddChild(pp1, 3, "Scope and Expected Beneficiaries", SectionClassification.Custom, guidance: new() { TargetWordCount = 200 });

                var pp2 = AddTop("Preliminary Literature and Existing Systems Review", SectionClassification.Chapter, isNumbered: true);
                AddChild(pp2, 0, "Review of Related Systems", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 500, RequireCitations = true, RequireAcademicSources = true });
                AddChild(pp2, 1, "Identified Gap and Justification", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 250, RequireCitations = true });

                var pp3 = AddTop("Proposed Software Solution and Planned Methodology", SectionClassification.Chapter, isNumbered: true);
                AddChild(pp3, 0, "Proposed System Overview and Architecture", SectionClassification.SystemArchitecture, guidance: new() { Purpose = "Describe the proposed architecture and core modules to be built.", TargetWordCount = 400, DiagramOrTableExpectations = "Proposed system architecture diagram." });
                AddChild(pp3, 1, "Planned Development Methodology and Tools", SectionClassification.Methodology, guidance: new() { TargetWordCount = 350 });
                AddChild(pp3, 2, "Expected Outcomes and Evaluation Plan", SectionClassification.Testing, guidance: new() { Purpose = "Define planned evaluation criteria and expected deliverables without claiming completed results.", TargetWordCount = 300 });

                var pp4 = AddTop("Work Plan, Schedule and Budget", SectionClassification.Chapter, isNumbered: true);
                AddChild(pp4, 0, "Project Work Plan and Milestones", SectionClassification.Custom, guidance: new() { TargetWordCount = 250, DiagramOrTableExpectations = "Milestone/Gantt schedule table." });
                AddChild(pp4, 1, "Estimated Budget and Resource Justification", SectionClassification.Custom, isOptional: true, guidance: new() { TargetWordCount = 200, DiagramOrTableExpectations = "Estimated budget table." });
                AddTop("References", SectionClassification.References, isNumbered: false);
                AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);
                break;

            case ResearchDocumentType.ResearchProposal:
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Abstract", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new() { TargetWordCount = 250 });
                AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);

                var rp1 = AddTop("Introduction and Research Problem", SectionClassification.Chapter, isNumbered: true);
                AddChild(rp1, 0, "Background of the Study", SectionClassification.Background, guidance: new() { TargetWordCount = 450, RequireCitations = true });
                AddChild(rp1, 1, "Problem Statement", SectionClassification.ProblemStatement, guidance: new() { TargetWordCount = 350, RequireCitations = true });
                AddChild(rp1, 2, "Research Aim, Objectives and Research Questions", SectionClassification.ResearchQuestions, guidance: new() { TargetWordCount = 250 });
                AddChild(rp1, 3, "Significance and Scope of the Proposed Study", SectionClassification.Custom, guidance: new() { TargetWordCount = 250 });

                var rp2 = AddTop("Preliminary Literature Review and Theoretical Framework", SectionClassification.Chapter, isNumbered: true);
                AddChild(rp2, 0, "Conceptual and Theoretical Grounding", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 550, RequireCitations = true, RequireAcademicSources = true });
                AddChild(rp2, 1, "Synthesis of Related Studies and Research Gap", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 500, RequireCitations = true });

                var rp3 = AddTop("Proposed Research Methodology", SectionClassification.Chapter, isNumbered: true);
                AddChild(rp3, 0, "Proposed Research Design and Paradigm", SectionClassification.Methodology, guidance: new() { TargetWordCount = 400, RequireCitations = true });
                AddChild(rp3, 1, "Planned Data Collection, Artifact Design and Analysis", SectionClassification.Methodology, guidance: new() { TargetWordCount = 450 });
                AddChild(rp3, 2, "Ethical Considerations and Validity Plan", SectionClassification.Methodology, isOptional: true, guidance: new() { TargetWordCount = 250 });

                var rp4 = AddTop("Expected Outcomes, Work Plan and Budget", SectionClassification.Chapter, isNumbered: true);
                AddChild(rp4, 0, "Expected Contributions and Outcomes", SectionClassification.Custom, guidance: new() { TargetWordCount = 250 });
                AddChild(rp4, 1, "Research Timeline and Milestones", SectionClassification.Custom, guidance: new() { TargetWordCount = 200 });
                AddChild(rp4, 2, "Budget and Resource Plan", SectionClassification.Custom, isOptional: true, guidance: new() { TargetWordCount = 200 });
                AddTop("References", SectionClassification.References, isNumbered: false);
                AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);
                break;

            case ResearchDocumentType.ResearchReport:
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Abstract", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new() { TargetWordCount = 250 });
                AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);

                var rr1 = AddTop("Introduction", SectionClassification.Chapter, isNumbered: true);
                AddChild(rr1, 0, "Background and Problem Statement", SectionClassification.ProblemStatement, guidance: new() { TargetWordCount = 450, RequireCitations = true });
                AddChild(rr1, 1, "Objectives and Research Questions", SectionClassification.ResearchObjectives, guidance: new() { TargetWordCount = 200 });

                var rr2 = AddTop("Related Work", SectionClassification.Chapter, isNumbered: true);
                AddChild(rr2, 0, "Literature Synthesis and Comparative Analysis", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 700, RequireCitations = true, RequireAcademicSources = true });

                var rr3 = AddTop("Methodology and Artifact Design", SectionClassification.Chapter, isNumbered: true);
                AddChild(rr3, 0, "Research and Engineering Methodology", SectionClassification.Methodology, guidance: new() { TargetWordCount = 450 });
                AddChild(rr3, 1, "System Architecture and Implementation Summary", SectionClassification.Implementation, guidance: new() { TargetWordCount = 500, RequireProjectEvidence = true });

                var rr4 = AddTop("Results, Discussion and Conclusion", SectionClassification.Chapter, isNumbered: true);
                AddChild(rr4, 0, "Empirical Evaluation and Findings", SectionClassification.Results, guidance: new() { TargetWordCount = 500, RequireProjectEvidence = true });
                AddChild(rr4, 1, "Discussion, Limitations and Conclusions", SectionClassification.Conclusion, guidance: new() { TargetWordCount = 400, RequireCitations = true });
                AddTop("References", SectionClassification.References, isNumbered: false);
                AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);
                break;

            case ResearchDocumentType.Thesis:
            case ResearchDocumentType.Dissertation:
                var isDiss = documentType == ResearchDocumentType.Dissertation;
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Declaration", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Certification and Approval", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Dedication", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
                AddTop("Acknowledgements", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
                AddTop("Abstract", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new() { TargetWordCount = isDiss ? 350 : 300 });
                AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("List of Figures", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);
                AddTop("List of Tables", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true);

                var th1 = AddTop("Introduction", SectionClassification.Chapter, isNumbered: true);
                AddChild(th1, 0, "Background and Research Context", SectionClassification.Background, guidance: new() { TargetWordCount = 650, RequireCitations = true });
                AddChild(th1, 1, "Problem Statement and Research Gap", SectionClassification.ProblemStatement, guidance: new() { TargetWordCount = 450, RequireCitations = true });
                AddChild(th1, 2, "Research Aim, Objectives and Questions", SectionClassification.ResearchQuestions, guidance: new() { TargetWordCount = 300 });
                AddChild(th1, 3, "Original Contributions and Structure", SectionClassification.Custom, guidance: new() { TargetWordCount = 300 });

                var th2 = AddTop("Literature Review and Theoretical Framework", SectionClassification.Chapter, isNumbered: true);
                AddChild(th2, 0, "Theoretical and Conceptual Foundations", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 800, RequireCitations = true, RequireAcademicSources = true });
                AddChild(th2, 1, "Systematic Review of Existing Approaches", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 900, RequireCitations = true, RequireAcademicSources = true });
                AddChild(th2, 2, "Comparative Matrix and Research Gaps", SectionClassification.LiteratureReview, guidance: new() { TargetWordCount = 500, DiagramOrTableExpectations = "Literature review matrix." });

                var th3 = AddTop("Research Methodology and System Design", SectionClassification.Chapter, isNumbered: true);
                AddChild(th3, 0, "Research Paradigm and Design Science Methodology", SectionClassification.Methodology, guidance: new() { TargetWordCount = 600, RequireCitations = true });
                AddChild(th3, 1, "System Architecture, Models and Data Design", SectionClassification.SystemArchitecture, guidance: new() { TargetWordCount = 700, DiagramOrTableExpectations = "Architecture and ERD diagrams." });

                var th4 = AddTop("Artifact Implementation and Empirical Evaluation", SectionClassification.Chapter, isNumbered: true);
                AddChild(th4, 0, "Software Implementation Details", SectionClassification.Implementation, guidance: new() { TargetWordCount = 700, RequireProjectEvidence = true });
                AddChild(th4, 1, "Experimental Setup, Testing and Results", SectionClassification.Testing, guidance: new() { TargetWordCount = 700, RequireProjectEvidence = true });

                var th5 = AddTop("Discussion of Findings and Implications", SectionClassification.Chapter, isNumbered: true);
                AddChild(th5, 0, "Critical Analysis Against Existing Literature", SectionClassification.Results, guidance: new() { TargetWordCount = 650, RequireCitations = true });
                AddChild(th5, 1, "Theoretical, Practical and Engineering Implications", SectionClassification.Results, guidance: new() { TargetWordCount = 450 });

                var th6 = AddTop("Conclusions, Limitations and Future Work", SectionClassification.Chapter, isNumbered: true);
                AddChild(th6, 0, "Summary of Contributions", SectionClassification.Conclusion, guidance: new() { TargetWordCount = 350 });
                AddChild(th6, 1, "Limitations and Future Research Directions", SectionClassification.Recommendations, guidance: new() { TargetWordCount = 350 });
                AddTop("References", SectionClassification.References, isNumbered: false);
                AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);
                break;

            case ResearchDocumentType.CourseworkReport:
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Executive Summary", SectionClassification.PreliminaryPage, isNumbered: false, isOptional: true, guidance: new() { TargetWordCount = 150 });
                var cw1 = AddTop("Problem Overview and Requirements", SectionClassification.Chapter, isNumbered: true);
                AddChild(cw1, 0, "Problem Context and Objectives", SectionClassification.ProblemStatement, guidance: new() { TargetWordCount = 250 });
                AddChild(cw1, 1, "Functional and Non-Functional Requirements", SectionClassification.Methodology, guidance: new() { TargetWordCount = 300 });
                var cw2 = AddTop("Design and Implementation", SectionClassification.Chapter, isNumbered: true);
                AddChild(cw2, 0, "Architecture and Design Decisions", SectionClassification.SystemArchitecture, guidance: new() { TargetWordCount = 350 });
                AddChild(cw2, 1, "Core Implementation Walkthrough", SectionClassification.Implementation, guidance: new() { TargetWordCount = 450, RequireProjectEvidence = true });
                var cw3 = AddTop("Testing, Evaluation and Reflection", SectionClassification.Chapter, isNumbered: true);
                AddChild(cw3, 0, "Test Cases and Results", SectionClassification.Testing, guidance: new() { TargetWordCount = 350, RequireProjectEvidence = true });
                AddChild(cw3, 1, "Critical Reflection and Conclusion", SectionClassification.Conclusion, guidance: new() { TargetWordCount = 250 });
                AddTop("References", SectionClassification.References, isNumbered: false);
                break;

            case ResearchDocumentType.TechnicalReport:
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Executive Summary", SectionClassification.PreliminaryPage, isNumbered: false, guidance: new() { TargetWordCount = 200 });
                AddTop("Table of Contents", SectionClassification.PreliminaryPage, isNumbered: false);
                var tr1 = AddTop("Purpose and Technical Scope", SectionClassification.Chapter, isNumbered: true);
                AddChild(tr1, 0, "Operational Context and Objectives", SectionClassification.Background, guidance: new() { TargetWordCount = 300 });
                AddChild(tr1, 1, "System Requirements and Constraints", SectionClassification.Methodology, guidance: new() { TargetWordCount = 350 });
                var tr2 = AddTop("Architecture and Technical Specifications", SectionClassification.Chapter, isNumbered: true);
                AddChild(tr2, 0, "System Architecture and Component Interfaces", SectionClassification.SystemArchitecture, guidance: new() { TargetWordCount = 500, DiagramOrTableExpectations = "Architecture and sequence diagrams." });
                AddChild(tr2, 1, "Data Models, Security and Deployment Design", SectionClassification.DatabaseDesign, guidance: new() { TargetWordCount = 450 });
                var tr3 = AddTop("Verification, Benchmarks and Trade-offs", SectionClassification.Chapter, isNumbered: true);
                AddChild(tr3, 0, "Testing and Performance Evaluation", SectionClassification.Testing, guidance: new() { TargetWordCount = 450, RequireProjectEvidence = true });
                AddChild(tr3, 1, "Risks, Trade-offs and Operational Recommendations", SectionClassification.Recommendations, guidance: new() { TargetWordCount = 350 });
                AddTop("References", SectionClassification.References, isNumbered: false);
                AddTop("Appendices", SectionClassification.Appendix, isNumbered: true, isOptional: true);
                break;

            default: // CustomDocument
                AddTop("Cover Page", SectionClassification.PreliminaryPage, isNumbered: false);
                AddTop("Introduction", SectionClassification.Chapter, isNumbered: true);
                AddTop("Main Body", SectionClassification.Chapter, isNumbered: true);
                AddTop("Conclusion", SectionClassification.Chapter, isNumbered: true);
                AddTop("References", SectionClassification.References, isNumbered: false);
                break;
        }

        template.Revisions.Add(new TemplateRevision
        {
            Id = Guid.NewGuid(),
            ResearchTemplateId = templateId,
            RevisionNumber = 1,
            Summary = $"Created from built-in {typeName} template.",
            SectionCount = template.Sections.Count,
            CreatedUtc = utcNow
        });

        return template;
    }
}
