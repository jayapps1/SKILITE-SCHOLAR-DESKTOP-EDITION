> Archived development report. Source: `TestOutputs/Phase7E4B1E_PartA_ResearchAlignment/MigrationVerification.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Migration verification

Additive migration: `20261228175107_AddResearchAlignmentPlanning`. It adds `ResearchAlignmentEntries` and `ResearchAlignmentRevisions`, indexes, workspace foreign keys and an optimistic entry version. Existing tables/identities and earlier migrations are retained. Revision entry IDs are historical references rather than cascading entry foreign keys, so decision snapshots remain independent of a live recommendation.

The migration was generated from Release outputs. `model-consistency.log` records the design-model comparison using an explicit workspace-contained design-time database path; no original database migration was requested.

The named T48 regression creates a fresh database at the previous questionnaire migration, inserts a synthetic owner/workspace, objective, approved item mapping, questionnaire revision and respondent, then upgrades through the new migration and checks identities/content/status/revision preservation. All such data resides in disposable isolated fixtures. Exact outcome is in `ResearchAlignmentTests.json` and the underlying TRX; this document is not a substitute for those results.

The interactive acceptance database, original profiles and production databases are excluded. No destructive recreation, installer change or deployment is performed. Full practical upgrade acceptance remains paused with other manual acceptance.
