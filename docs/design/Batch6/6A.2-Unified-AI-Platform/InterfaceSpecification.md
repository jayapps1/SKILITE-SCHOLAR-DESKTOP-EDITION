# Batch 6A.2 — Interface Specification & Wireframes

## Navigation Structure
`AI Providers` is the single authoritative editable AI platform organized into **4 tabs**:
1. **General Configuration** (Access Method, Default Generation Provider & Model, Default Embedding Provider & Model, Generation/Embedding Readiness, Automatic Technical Configuration, Save & Apply Configuration, collapsed Advanced Technical Configuration).
2. **Independent Task Routing** (Grouped cards: Writing & Research, Visual Intelligence, Research Data & Evidence; each task supports `Use General Default` vs `Custom Provider and Model`, shows effective provider/model/capability/readiness, individual Reset, and bulk `Reset All Assignments to General Defaults`).
3. **Saved Providers** (`+ Add Provider` editor + saved connection cards showing independent Connection, Generation, Embeddings, Image Generation, and Balance statuses with Manage / Discover Models / Test Connection / Enable-Disable / Remove actions).
4. **Health & Usage** (`Refresh All` with live progress, cancellation, and last-updated timestamp; Active Configuration summary; per-provider capability readiness cards; Usage Overview by provider/model/operation).

## General Settings (Read-Only Summary)
- Displays active access method, general generation provider & model, general embedding provider & model, capability-accurate readiness, active warnings, and `Open AI Providers` navigation button. No editable API keys or model selectors.

## Research Writer (Compact AI Status Strip)
- Displays effective provider, effective model, routing source (`General Default` vs `Independent Assignment`), capability readiness, active warning, and `Manage AI` button. Updates automatically via `IAiConfigurationChangeNotifier`.

## Theme Compliance
- All new/modified controls use `DynamicResource` theme brushes (`Brush.Surface`, `Brush.SurfaceAlt`, `Brush.Border`, `Brush.Text.Primary`, `Brush.Text.Secondary`, `Brush.Accent`, `Brush.WarningText`, `Brush.Danger`, `Brush.Success`) for full Light and Dark mode legibility.
