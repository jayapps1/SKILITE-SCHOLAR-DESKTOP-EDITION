using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Application.ResearchStarter;

public sealed record SuggestedFieldDefinition(
    string Name,
    string Description,
    CustomFieldType FieldType,
    IReadOnlyList<string> SuggestedOptions);

/// <summary>
/// Optional software development field suggestions. Nothing is prepopulated into a project
/// until the researcher explicitly adds and fills a field.
/// </summary>
public static class SuggestedResearchFieldsCatalog
{
    public static IReadOnlyList<SuggestedFieldDefinition> All { get; } =
    [
        new("Programming Language", "Primary programming language(s) used to build the software.", CustomFieldType.MultipleChoice,
            ["C#", "Java", "Python", "TypeScript", "JavaScript", "C++", "Go", "Rust", "Kotlin", "Swift", "PHP", "Dart"]),
        new("Frontend Technology", "User interface framework or library for web or client views.", CustomFieldType.SingleLineText, []),
        new("Backend Technology", "Server-side framework, runtime or service layer.", CustomFieldType.SingleLineText, []),
        new("Desktop Framework", "Desktop UI technology if building a native or cross-platform desktop app.", CustomFieldType.SingleChoice,
            ["WPF", "WinUI 3", ".NET MAUI", "Avalonia", "Electron", "JavaFX", "Qt", "Tkinter", "Other"]),
        new("Mobile Framework", "Mobile development framework if targeting Android or iOS.", CustomFieldType.SingleChoice,
            ["Flutter", "React Native", "Kotlin / Jetpack Compose", "SwiftUI", ".NET MAUI", "Other"]),
        new("Database Management System", "Database engine(s) used for application persistence.", CustomFieldType.MultipleChoice,
            ["SQLite", "PostgreSQL", "MySQL", "SQL Server", "MongoDB", "Firebase Firestore", "Redis", "Oracle", "Other"]),
        new("Development Environment", "IDE, editors and local toolchain.", CustomFieldType.SingleLineText, []),
        new("Software Architecture", "Architectural pattern guiding system structure.", CustomFieldType.SingleChoice,
            ["Clean Architecture", "Layered / N-Tier", "Model-View-ViewModel (MVVM)", "Model-View-Controller (MVC)", "Microservices", "Modular Monolith", "Event-Driven", "Client-Server", "Other"]),
        new("Development Methodology", "Software process model followed during the project.", CustomFieldType.SingleChoice,
            ["Agile / Scrum", "Iterative & Incremental", "Kanban", "Waterfall", "Prototyping", "DevOps", "Other"]),
        new("Authentication Method", "How users authenticate to the software system.", CustomFieldType.SingleLineText, []),
        new("External Integrations", "Third-party APIs, hardware devices or external services.", CustomFieldType.List, []),
        new("Target Users", "Specific user groups who will operate or benefit from the system.", CustomFieldType.List, []),
        new("Main Functional Requirements", "Core capabilities the software must perform.", CustomFieldType.List, []),
        new("Main Non-Functional Requirements", "Quality attributes such as performance, security, usability and reliability.", CustomFieldType.List, []),
        new("Deployment Environment", "Where and how the finished software will be deployed.", CustomFieldType.SingleLineText, []),
        new("Testing Approach", "Unit, integration, usability, security or performance testing methods.", CustomFieldType.MultilineText, []),
        new("Expected System Features", "Concrete deliverables and modules planned for implementation.", CustomFieldType.List, [])
    ];
}
