# Batch 6A.1 — Resumable Implementation Status

**Active Branch:** `checkpoint/desktop-research-workflows-20261229`  
**Starting Commit:** `35bd705d0a8a6304bbf58a936ff3ab946e673839` (1,099 baseline tests)  
**Java Repository (`D:\research-assistant-api`):** Read-only, untouched.

| Checkpoint | Scope | Status | Commit | Notes |
|---|---|---|---|---|
| **6A.1-A** | Audit, baseline & design package | **Completed** | Pending commit | Root causes verified for `API-03`–`API-10`, `UX-07`, `DEV-01`. All 11 design package files created. |
| **6A.1-B** | Single AI configuration UI, provider-neutral labels, capability-filtered model selectors | **Pending** | — | Consolidate `SettingsView.xaml` to read-only summary, add capability-filtered generation/embedding selectors & 3-way access method in `AiProvidersView.xaml` / `AiProvidersViewModel.cs`. |
| **6A.1-C** | Gemini HTTP 400 repair & provider request contracts | **Pending** | — | Fix `GeminiNativeAdapter` + recommended model ranking in `MultiProviderServices.cs`. |
| **6A.1-D** | Provider adapter audit & Ollama local AI completion | **Pending** | — | Complete Ollama runtime guidance, remove `(Planned)` labels, verify all adapters. |
| **6A.1-E** | Automatic defaults, independent operational readiness & Research Writer AI status | **Pending** | — | Add `ConnectionReadiness`/`GenerationReadiness`/`EmbeddingReadiness`, Restore Recommended Settings, compact Writer AI status bar. |
| **6A.1-F** | Safe development BAT launcher (`DEV-01`) | **Pending** | — | Add project-scoped `Start-SkiliteScholar-Dev.bat` + `scripts/Start-SkiliteScholar-Dev.ps1` + process filter test. |
| **6A.1-G** | Full Release build, complete unfiltered regression suite, 92-scenario acceptance register & GitHub push | **Pending** | — | Verify >= 1,099 passing tests, 0 failures, 0 warnings, 0 pending EF changes, push to origin. |
