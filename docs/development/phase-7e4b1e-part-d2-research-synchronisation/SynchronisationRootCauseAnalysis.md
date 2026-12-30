# Part D.2 confirmed synchronization causes and corrections

| Confirmed boundary in audited source | Consequence | Verified correction |
| --- | --- | --- |
| Writer generated/accepted prose but had no typed canonical approval contract | Objectives/questions could remain only manuscript text | Source-bound typed proposals and explicit approval; existing Writer transaction persists manuscript/canonical/receipt together |
| Starter and alignment used canonical entities but the older questionnaire helper wrote questions independently | Competing mutation paths could miss revisions, invalidation and history | Existing helper uses owned canonical revisions/history/notifications, deduplication and safe append; destructive replace redirects to reviewed revision/archive |
| Child omission physically removed records | Prior GUID links/history could be lost | Recoverable lifecycle markers in existing alignment history, active-only projections and controlled restore |
| Selector/planning reads depended on workspace/page reload | A committed research design could remain absent from an already open module | Owner/workspace/revision post-commit event, dispatcher refresh and busy deferral |
| Cached Starter read could finish after invalidation | A late factory could restore older content under an unversioned cache key | Concurrency-version cache key and identity/request guards; unrelated caches retained |
| Local preview alone lacked durable operation identity | Restart/retry could duplicate provider requests or accepted components | Owned review/generation receipts, request fingerprints, atomic acceptance and recoverable completed previews; uncertain outcomes block blind resubmission |
| Archived rows remained visible to some direct canonical readers | New suggestions/synthesis could treat inactive goals as current | Active-only detached read graph/dictionaries; protected historical questionnaire mapping remains RequiresReview rather than being deleted |
| Wording and manuscript order alone could be treated as identity | Renumbering risked duplicates or unnecessary impact | Stable GUID plus normalized exact reuse; presentation order excluded from semantic hash; material revisions remain explicit |

Actual tests cover each correction, including SQLite fault injection, real concurrent approval, mocked provider request counts and headless dispatcher late-result guards. Coverage is recorded per requirement, not inferred solely from test names. The intermediate archived-mapping failure was an overbroad test expectation; preserving its historical GUID was correct. The expanded test now separately verifies exclusion for new automatic suggestions and preservation/RequiresReview for the existing relationship.

No diagnosis is claimed for the historical 133/150 response discrepancy, QA-33 startup cleanup ordering or QA-34 ExplanationDepth sentinel/default warning. Warning-free builds and synthetic synchronization tests do not close those runtime investigations.
