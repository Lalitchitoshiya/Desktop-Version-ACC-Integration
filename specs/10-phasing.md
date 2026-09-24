# 10 — Phasing

Status (2026-09-21): Desktop Phases 1-2 implemented; live publication acceptance tracked separately. Desktop Phase 3 Steps 1-6 implemented for the schema-matched scalar subset, including final confirmation, trial rollback and durable import outcomes. Live WS Pro acceptance and operator reconciliation remain pending.
Depends on: [00-overview.md](00-overview.md)

## Active desktop implementation sequence

Confirmed repository: `D:\ACC integration for desktop version`. The user selected C#/.NET/WPF with WebView2 inside a standalone application. The desktop milestone below supersedes historical phase/deployment assumptions later in this document.

| Phase | Scope | Exit criteria |
|---|---|---|
| Desktop 1 — Local foundation | Shared parser, WPF/WebView2 shell, restricted session storage, protected loopback bridge, streamed Ruby export and inspection results. No Autodesk sign-in or cloud transfer. | Builds and local integration/UI/lifecycle checks pass; real WS Pro acceptance recorded separately. |
| Desktop 2 — Autodesk access and publication | Account setup, accessible project/model selection, stable source-item lineage, recoverable source/companion upload and Viewer. | Supported public-client API access and cloud recovery/fidelity evidence. No client secrets embedded in the app. |
| Desktop 3 — Retrieval and import | Select exact source version, download, confirm WS Pro target, correlate Ruby import and report omissions/errors. | Correct version/target routing and validated supported properties. |
| Desktop 4 — Shared collaboration | Validate/implement shared catalogue, permission, approval, checkout and audit mechanisms. | Independent desktop discovery, permission enforcement and concurrent-action tests. Any scope exclusion needs an explicit decision. |
| Desktop 5 — Distribution and migration | Signed installer, prerequisites, support matrix, upgrades, server-data migration rehearsal and rollback. | Clean-machine acceptance and verified historical mappings before separate server retirement. |

Autodesk/API and shared-state feasibility can be investigated alongside local development. Existing collaboration requirements remain; separate local databases cannot substitute for shared authority. Local JSON receipts are an initial inspection store, not the future cloud-operation journal. Phase 1's 64 MiB guard does not establish the inherited 2 GB target.

See [desktop requirements](15-desktop-application.md), [acceptance evidence](16-desktop-acceptance.md) and [build/run guide](../connector/src/Connector.Desktop/README.md).

## Pending queue and next steps (2026-09-17)

- [ ] Configure the WS Pro custom toolbar button **Inspect in Desktop** for `export_to_desktop.rb`. Deferred by the user; direct script execution remains available for testing.
- [ ] Complete Phase 1 manual verification: confirm the displayed network name, recognized node/link counts and warnings against the WS Pro source, then restart the connector and check the saved inspection.
- [x] Replace the Ruby console's non-ASCII dash with console-safe text to avoid the reported encoding display issue.
- [ ] Begin Desktop Phase 2 with Autodesk public-client access validation, followed by project/folder/model selection, stable source-version publication, companion generation and explicit progress/recovery results. Live ACC operations still require authorization even though sign-in was deferred for Phase 1.

User-reported evidence: direct Ruby execution returned `LOCAL INSPECTION: Inspected`, 39 exported rows, request `bba5c222-4801-48fc-ad77-b8092933f644`. This confirms the reported local receive/inspection path; source-count agreement, full fidelity, toolbar setup and cloud publication have not been established by that message.

## Desktop Phase 3 plan (2026-09-21)

See [ACC retrieval and WS Pro import specification](20-desktop-acc-retrieval-import.md). This plan governs Desktop Phase 3; historical feature phases below remain backlog context.

- [x] Step 1: Define scope, exact-version contract, CSV support boundary, target safety, failure recovery and acceptance.
- [x] Step 2: Connect the Ruby load action to the authenticated desktop bridge (handoff only; live WS Pro acceptance pending).
- [x] Step 3: Add ACC publication/version selection (synthetic/API and WPF checks passed; live ACC acceptance pending).
- [x] Step 4: Download and validate the exact source (synthetic and WPF checks passed; live ACC acceptance pending).
- [x] Step 5: Confirm and recheck the empty WS Pro target.
- [x] Step 6: Implement automatic scalar/structured matching, pump/station/curve CSV import and the combined Open action, unit/CRS evidence, final confirmation, runtime rollback qualification and durable single-use claim/results. Disposable WS Pro acceptance remains Step 8.
- [ ] Step 7: Verify imported records and report complete/partial/failed/unknown outcomes.
- [ ] Step 8: Complete automated and live WS Pro acceptance.
- [ ] Separate increment: INP mappings and semantic validation.

First increment supports validated desktop-published CSV packages. Unsupported populated engineering fields block import. open_from_acc.rb now uses the desktop handoff; it performs typed import only after verified source delivery, fresh target checks, explicit final confirmation and a durable claim.

## Historical feature roadmap

The earlier six phases below retain functional planning context; their server/MVP labels do not describe the current local desktop milestone.


Six phases, single-tool-first: prove core version control + workflow on InfoWorks WS Pro alone before adding tools, breadth, or visualization depth.

## Phase 1 — Foundation (ACC wiring + upload + history)

Tool scope: **InfoWorks WS Pro only**

Modules: [01-upload.md](01-upload.md), [04-version-history.md](04-version-history.md) (upload + list + latest-approved retrieval, though "approved" is meaningless until Phase 2's review workflow exists — treat "latest" as "latest uploaded" in this phase), [08-architecture.md](08-architecture.md), [09-data-model.md](09-data-model.md), [11-api-contracts.md](11-api-contracts.md), [12-permissions-errors.md](12-permissions-errors.md), [13-metadata-schema.md](13-metadata-schema.md)

- APS OAuth2 auth wired end-to-end
- Connector service + DB stood up (Project/User/Model/Version tables)
- InfoWorks WS Pro plugin: upload to ACC, list versions, download any version
- Proves the most basic pain point from the problem statement: "which file is the latest, where is it" — before touching collaboration mechanics

## Phase 2 — Collaboration Controls (checkout + review + audit)

Tool scope: InfoWorks WS Pro only

Modules: [02-checkout.md](02-checkout.md), [03-review-workflow.md](03-review-workflow.md), audit logging only from [07-notifications-audit.md](07-notifications-audit.md) (FR8.2/FR8.3)

- Soft-lock checkout to reduce concurrent-edit collisions
- Draft → In Review → Approved/Rejected workflow; `currentApprovedVersionId` becomes meaningful
- Audit log capturing every state change (upload/checkout/review) — cheap to add here since it's a row write alongside actions already built, and it's what actually delivers "no visibility into who changed what" from the problem statement
- **This is the MVP** — Phases 1+2 together are the smallest slice that demonstrates the core value proposition end-to-end on one tool

## Phase 3 — Visibility & Comparison

Tool scope: InfoWorks WS Pro only

Modules: notifications/subscriptions from [07-notifications-audit.md](07-notifications-audit.md) (FR8.1), [05-comparison.md](05-comparison.md)

- Push notifications/subscriptions — deferred this far because checking the dashboard is an acceptable substitute until team size/volume makes polling annoying
- Metadata-level version comparison — deferred behind Phase 2 because it needs a stable review workflow (comparing "candidate vs. current approved" is the primary use case) to be meaningful

## Phase 4 — Multi-Tool Expansion

Tool scope: add InfoWater Pro, InfoDrainage, InfoWorks ICM (Civil 3D if still in scope)

- New desktop plugins per tool, reusing the Phase 1-3 connector API unchanged (plugin/connector boundary is the extension point, per [08-architecture.md](08-architecture.md))
- Per-tool metadata parsers (node/link/catchment extraction) added to support [01-upload.md](01-upload.md) FR1.4 and [05-comparison.md](05-comparison.md) for each new format
- No new workflow concepts — this phase is breadth, not new mechanics

## Phase 5 — Cross-Tool Exchange

Modules: [06-cross-tool-exchange.md](06-cross-tool-exchange.md), ArcGIS Utility Network field mapping

- Neutral-format export (EPANET INP, SWMM INP/EXP) between tools
- GIS field-mapping to ArcGIS Utility Network
- Explicitly the highest-risk, most-aspirational phase — see the Tool Interop Capability Matrix in [06-cross-tool-exchange.md](06-cross-tool-exchange.md); do not commit scope here until export coverage is validated per-tool

## Phase 6 — CAD Visualization (two tracks: DXF + IFC)

Modules: [14-cad-visualization.md](14-cad-visualization.md)

- **Track A — DXF** *(implemented)*: network exported as a DXF companion file, Model Derivative translation (DXF → SVF2), embedded Autodesk Viewer in the dashboard. Real attribute values shown as drawn TEXT labels — the format's ceiling, since DXF is a drawing format and custom data (XDATA) was empirically confirmed not to survive translation.
- **Track B — IFC** *(approved, spike-gated)*: network exported as semantic BIM objects (`IfcPipeSegment` etc.) with property sets, so the Viewer's properties panel shows **named values exactly matching InfoWorks WS Pro's property panel** — the proper fix for property fidelity, not a labeling workaround. A mandatory minimal spike (FR14.8) verifies custom Pset visibility before the full converter is built.
- DWG remains rejected (needs Autodesk's licensed RealDWG SDK) — see the format decision table in [14-cad-visualization.md](14-cad-visualization.md).
- Independent of Phase 4/5 — doesn't require additional tools or cross-tool exchange, just richer visualization paths for whatever's already in ACC.

## What's explicitly out of Phase 1–2 (MVP)

- Any tool other than InfoWorks WS Pro
- Notifications and comparison (Phase 3)
- Cross-tool exchange (Phase 5) — inherently meaningless with one tool anyway
- Interactive CAD visualization (Phase 6) — the PNG companion image (built in Phase 1/2 timeframe) covers the MVP's visualization need; DXF/Viewer integration is a deliberate later enhancement, not required for the core collaboration workflow

## Related

- Architecture these phases build against: [08-architecture.md](08-architecture.md)
- Acceptance criteria per module live in each module spec, not here — this doc sequences, it doesn't define done-ness.

## Desktop Phase 2 increments (2026-09-17)

- [x] 2A: Public-client PKCE, encrypted token storage and read-only ACC discovery implemented; user screenshot confirms live sign-in after UserInfo endpoint correction.
- [ ] Verify live ACC project/folder visibility and select the intended test destination.
- [x] 2B1: Local **Prepare for ACC** packages, source checksum verification, geometry coverage blockers, manifest, progress/cancellation and saved reports. 18 preparation checks, 23 bridge checks and WPF preparation smoke pass.
- [ ] Manually prepare the real WS Pro export and review counts, supported properties, units/CRS and any blockers.
- [ ] 2B2: Write-scope authorization, explicit destination confirmation, stable ACC item lineage, source/companion version association, journalled transfer/reconciliation and translation validation.
- [ ] Desktop 3: Exact-version retrieval and explicit WS Pro target/import verification.

[Preparation requirements](17-desktop-publication-preparation.md) define this increment. Phase 2 as a whole is not complete. Toolbar configuration remains queued.
### Desktop 2B2 implementation (2026-09-17)

Direct source/viewable/publication-record transfer, explicit write consent and native confirmation, stable named item versions, durable journals, conservative commit reconciliation, progress/cancellation/resume and SVF2 v4 translation submission/status are implemented. See [publication specification](18-desktop-acc-publication.md). Automated checks pass; the earlier live publication/fidelity exit gate remains open. Embedded Viewer and multi-desktop concurrency remain subsequent work.

### Desktop upload destination popup (2026-09-18)

Implemented the streamlined WS Pro export -> automatic local preparation -> modal ACC destination selection -> confirmed Publish workflow. Incoming exports queue without replacing the active model, startup receipts are replayed, and existing prepared packages are reused. WPF popup checks and visual review pass. Manual toolbar setup and live end-to-end ACC publication remain pending. See [popup requirements](19-desktop-upload-popup.md).


### Single-action retrieval popup (2026-09-23)

This supersedes the earlier individual diagnostic controls. Run `open_from_acc.rb`, choose the ACC organization, project, folder, publication and exact version, then click **Open in WS Pro**. This is the only model-opening action. Remove Use selected version, Download and validate source, Run engineering preflight, Check and confirm empty target, Prepare typed import and Import into WS Pro from the UI, including expanded details.

The desktop orchestrates selection, verified download, source validation, live empty-target checks, schema compatibility, final confirmation and the transactional Ruby import. Opening details is read-only and shows progress, actual blockers and separately collapsed informational empty-field exclusions. Source/target unit and coordinate evidence is requested when unavailable; do not infer compatibility or bypass blockers. After supplying missing context, the user continues with the same Open in WS Pro action. A final confirmation remains before writes. Success is shown only after verified commit; cancellation, rollback and uncertain outcomes remain reported distinctly.

Acceptance: exact selected versions are preserved; no individual step buttons exist; Open locks during execution; automatic progress and actionable errors are displayed safely; supplied context reaches the combined action; successful imports display the committed result. Existing import/rollback checks remain applicable. Real WS Pro import acceptance is still required.
