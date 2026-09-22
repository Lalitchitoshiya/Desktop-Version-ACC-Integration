# 20 - Desktop Phase 3: ACC retrieval and WS Pro import

Status: Steps 1-2 implemented for local handoff only; ACC selection/download/import and live WS Pro acceptance pending.
Last updated: 2026-09-22
Repository: D:\ACC integration for desktop version
Related: [phase plan](10-phasing.md), [desktop bridge](15-desktop-application.md), [publication contract](18-desktop-acc-publication.md), [upload popup](19-desktop-upload-popup.md).

## Objective and boundaries

Run Load from ACC in an open WS Pro network, select an exact published source version in the desktop application, validate it, explicitly confirm the empty target, import the supported data through Ruby, and report read-back verification. No hosted connector, PostgreSQL, localhost:5000, development-user headers, direct database-file editing or embedded APS client secret.

This document defines future behaviour, not an implemented capability. open_from_acc.rb now registers desktop handoff requests only; it cannot download or import yet. Upload requirements remain unchanged.

### First increment (3A)
- Retrieve sectioned WS Pro CSV sources published by the desktop connector under spec 18.
- Discover publications by browsing accessible accounts/projects/folders and version histories of publication-record items. No separate shared catalogue is assumed.
- Select a particular publication-record version and resolve its exact source item/version and checksum.
- Import only an explicitly mapped, validated subset of WS Pro tables/fields into an empty target.
- Source downloads are read-only cloud operations. Import changes only the confirmed local WS Pro network.
- A clean import means agreement for the declared supported subset, not full native database restoration or simulation readiness.

### Subsequent increment (3B)
EPANET INP import requires a separate field/units/semantic mapping and acceptance fixtures covering pumps, valves, demands, patterns, curves and controls. In 3A, INP publications may be identified but Import must be disabled with an explanation. Never use the legacy script's pump/valve-skipping path as an accepted import.

### Out of scope
Merging or overwriting existing networks; automatic network creation; continuous sync; full database/complex-field reconstruction; shared approvals/checkouts; choosing latest-approved without a verified approval authority; distribution/installers; editing .wspm, .DAT or .wdb files. Intermediate visualization files are not engineering import sources.

## User workflow

1. User creates and opens an empty network in WS Pro and runs open_from_acc.rb.
2. Ruby validates target identity and checks emptiness; it connects to or starts the desktop application, then registers a uniquely identified retrieval request.
3. Desktop opens Load from ACC. Sign-in is requested only when needed; existing permitted user sessions are reused.
4. User selects account, project, folder, publication and publication-record version. Show model name, record version/date, source identity and any known limitations.
5. Desktop downloads the selected record and its exact source version, validates integrity, and stages a bounded local package atomically.
6. Ruby obtains the verified source and performs target-specific preflight using an explicit field/type/dependency mapping. No writes occur during preflight.
7. Desktop shows the source, target, expected counts and omissions. User explicitly confirms import for this request/package/target/preflight combination.
8. Ruby rechecks the active target and emptiness, then applies the plan in a transaction and verifies supported values by reading them back.
9. Desktop shows the result, source/version identity, target and any omissions/errors. Downloaded is never displayed as Imported.

Preparation, browsing, downloading and importing must have distinct progress states. Closing/cancelling the picker before import does not change WS Pro. Multiple requests are queued; an incoming request must not replace another request's target or source.

## Requirements

| ID | Requirement |
|---|---|
| P3.01 | Reuse the current-user/session loopback bridge and startup mechanism. Authenticate every route; reject foreign origins, unexpected hosts and development identity headers. Do not expose local or APS tokens to WebView2, source files or logs. |
| P3.02 | Bind a request to a UUID, Windows session, WS Pro process/client instance, WS Pro version and stable database/network identity. Network name alone is insufficient. If the supported Ruby interface cannot establish/recheck identity, block import until a supported design is validated. |
| P3.03 | Capture the active network before selection; immediately before writing confirm the current active network still has the same identity. Check every relevant model-data table, including reservoirs, fixed heads, pump stations, valves, pumps/curves, demands and controls. Failure to inspect a required table is a blocker, not evidence of emptiness. Document benign system defaults separately. |
| P3.04 | Browse paginated accessible accounts, folders and publication-record item versions through APS Data Management. Use data:read for retrieval; do not require additional write consent. Preserve existing upload authorization without downgrading it. |
| P3.05 | Select an exact publication-record version. Do not assume source, viewable and record share a numeric version number. Do not select a newer source tip if the recorded version is unavailable. |
| P3.06 | Validate record schema 1.0 and required identities against spec 18, resolve the referenced source item/version in the selected project, and verify its item association and supported CSV type. The record's original folder may differ if files were moved; 3A blocks moved/cross-project or ambiguous associations with a clear explanation. |
| P3.07 | Display approval as Not verified unless an authoritative review source is implemented. Publication or successful translation is not approval. Never silently fall back from an unavailable selected version to a draft or another version. |
| P3.08 | Stream source downloads with a 64 MiB maximum; bound record JSON to 1 MiB. Enforce limits on actual bytes even when Content-Length is absent or wrong. Apply network timeouts/cancellation. Validate SHA-256 against the selected record before marking Downloaded. |
| P3.09 | Obtain download locations only through trusted Autodesk API responses for the selected version. Never fetch a URL or filesystem path supplied by the record or WebView2. Use a separate unauthenticated storage HTTP client, disable automatic redirects, and validate supported HTTPS storage hosts/region patterns against documented API behaviour during implementation. APS bearer credentials go only to the intended Autodesk API origin. |
| P3.10 | Persist bytes and a manifest in restricted local storage by request/package ID. Write .partial artifacts then atomically commit verified packages. Recheck integrity before Ruby consumes them. Do not reuse source data after an Autodesk account switch without revalidating access. |
| P3.11 | Preflight the complete source before any target writes. Validate table/header structure, unique identities, references, numeric types, supported units and explicit mappings. Do not generically assign strings to every writable field or silently skip errors. |
| P3.12 | Present every excluded table/field and affected record count. Unsupported populated engineering data blocks 3A import. Only explicitly classified administrative/derived fields may be omitted without blocking; any engineering omission permitted in a later increment requires scoped consent and a Partial result. |
| P3.13 | Confirmation binds the immutable source hash/version, request ID, target identity and preflight-plan hash. Changed selections/plans/targets invalidate confirmation. Ruby may not import from an unconfirmed or expired request. |
| P3.14 | Before transaction commit, verify created IDs, counts, endpoint references and all mapped supported field values. Roll back on required-field, row-write or verification failure. Never commit a best-effort subset and print SUCCESS. |
| P3.15 | Check cancellation before writes and between rows. During import cancellation requests rollback; do not label Cancelled until Ruby acknowledges the result. Treat transaction rollback behaviour as an embedded-WS-Pro validation gate. |
| P3.16 | Persist an import claim before mutation and reject a second claim. Reading status/source must not consume another request. Duplicate request/result messages with identical identity are idempotent; changed content conflicts. |
| P3.17 | If Ruby disconnects/crashes after claiming import or loses acknowledgement around commit, show Outcome unknown. Never automatically reimport into that target. Recover using read-only target verification and an explicit reconciliation result; otherwise require a new empty target and a new user-confirmed request. |
| P3.18 | Report source record/item/version IDs, checksum, target identity, expected/created/verified counts by table and structured omissions/errors. Distinguish Completed, Partial, Failed, Cancelled and Outcome unknown. A zero-row import cannot be Completed. |
| P3.19 | Keep source selection/download separate from import authorization. After app/WS Pro restart, restore download history, but require a new live Ruby target handshake, preflight and confirmation. A stale confirmation never triggers writes. |
| P3.20 | Preserve upload functionality and existing journals. No live ACC writes are required by automated retrieval tests. User-triggered imports may not modify the repository's database files directly. |

## Source support and fidelity policy

The exporter serializes scalar values as text and normalizes commas/newlines; complex objects may be stringified. A valid source checksum proves downloaded-byte integrity, not fidelity to the original native database.

The initial mapping must be implemented as an explicit allowlist and tested against the installed WS Pro Ruby interface. The following is the planned support boundary, not a claim of completed mapping:

| Source data | Phase 3A policy |
|---|---|
| wn_node, wn_fixed_head, wn_reservoir | Candidate supported node types: stable IDs, coordinates and explicitly mapped engineering scalar fields. Any required field not yet mapped blocks that fixture. |
| wn_pipe | Candidate supported pipe type: endpoints, stable suffix/identity, length, diameter and explicitly mapped materials/hydraulic fields. Validate references and parallel-link identities. |
| wn_pst, wn_pump and pump curves | Explicit implementation gate. Pump curves are definitions; stations are spatial links. Preserve required associations and complex performance data before accepting pump-containing sources. Until validated, block rather than drop pumps. |
| Valve types, valve curves, demand profiles, controls, simulation settings and other engineering tables | Require dedicated typed/dependency mappings and fixtures. Populated unsupported data blocks import. They are not silently ignored because they are outside the visualization graph. |
| Nested arrays/structures, bends, curve triplets, demand categories, blob references | Not reconstructable from arbitrary to_s output. Block affected engineering content until the export/import contract provides validated serialization. |
| Flags, derived fields and administrative metadata | Classify each omitted field explicitly; list the rationale and counts. Do not blanket-ignore flags if they carry engineering meaning. |
| Missing units or CRS | Require an explicit supported interpretation confirmed against target settings; never infer actual units from metadata schema defaults. Record assumptions. |
| Unknown populated table/field | Block unless explicitly mapped or classified as harmless metadata. Empty unused sections may be ignored and reported. |
| INP, viewable IFC, native .wspm/database folders | Not accepted as Phase 3A engineering import sources. INP support is Phase 3B. |

For each allowed field document source type/unit, destination field/type/unit, parsing rules, required/default policy and verification tolerance. IDs/enums/text/counts require exact comparison; numerical tolerances must be defined per field rather than one permissive global threshold.

The earlier D1 publication contains pump data. It is not automatically a valid first full-import fixture merely because publication/preparation succeeded. Start with a deliberately bounded fixture and extend coverage explicitly.

## Proposed local bridge contract (not implemented)

All routes require the existing session bearer token and strict request ownership checks. JSON/status limits and polling intervals must be bounded. Do not put secrets in URLs.

| Route | Purpose |
|---|---|
| POST /desktop/v1/retrievals/{requestId} | Ruby registers immutable target intent. Same ID/intent returns existing state; conflicting intent returns 409. Opens/queues the download popup. |
| GET /desktop/v1/retrievals/{requestId} | Owner polls status, selected identities and safe result metadata. Reading has no side effects. |
| GET /desktop/v1/retrievals/{requestId}/source | Owner streams the verified source only when ready; response includes package ID/hash. Never accepts a filesystem path. |
| POST /desktop/v1/retrievals/{requestId}/preflight | Ruby submits target identity, source/package hash, import-plan hash, expected counts, blockers and exclusions. Confirmation is possible only for an acceptable plan. |
| POST /desktop/v1/retrievals/{requestId}/claim | Atomically claim the confirmed request immediately before transaction execution. Require fresh target identity and matching immutable plan/package. |
| POST /desktop/v1/retrievals/{requestId}/result | Ruby records commit/rollback/unknown outcome and verification details. Identical retries are accepted without repeating import. |
| POST /desktop/v1/retrievals/{requestId}/cancel | Request cancellation; state depends on whether Ruby has claimed import. |

UI messages use request IDs and typed actions for selection/download/confirmation. They cannot manufacture a Ruby result or authorize a different active target. Local same-user applications remain inside the trust boundary.

State progression:
Requested -> Selecting -> Downloading -> Downloaded -> Preflighting -> AwaitingConfirmation -> ReadyToImport -> Importing -> Completed.
Blocked/Failed and Cancelled are explicit alternate outcomes. Partial is reserved for explicitly accepted limitations; first increment does not intentionally commit unsupported engineering omissions. OutcomeUnknown is required after an uncertain import commit. Downloaded/preflighted does not imply confirmed.

## Failure and recovery behaviour

| Condition | Required result |
|---|---|
| Not signed in/token expired | Prompt/refresh through existing authentication; no WS Pro changes. |
| No project/folder access or selected version removed | Explain access/not-found; keep exact selection identity, no fallback. |
| Wrong schema/association/hash, unsupported format, size overflow | Block and retain safe diagnostic metadata; never expose partial bytes as import-ready. |
| Download interrupted | Discard/quarantine only that request's partial file; allow a fresh download of the same version. No byte-range resume is required in 3A. |
| Nonempty/changed/unidentifiable target | Stop before writes; require a fresh empty target handshake and confirmation. |
| Unsupported populated engineering content | Show affected tables/fields and block before transaction. |
| Required write/read-back failure | Roll back; Failed only with known rollback outcome, otherwise OutcomeUnknown. |
| Desktop closes during import / commit acknowledgement lost | Retain journal; no automatic retry; reconcile read-only. |
| Cancellation after known commit | Preserve Completed and explain that committed changes were not undone. Do not label the committed import Cancelled. |

## Acceptance checks

Automated tests use synthetic cloud responses and isolated workspaces; Ruby protocol/import tests use mocks plus actual embedded-Ruby acceptance below.

| ID | Evidence required |
|---|---|
| A3.01 | Cold start, existing/minimized window, queued requests and pre-WebView readiness all open the correct request without changing its target. |
| A3.02 | Paginated record-version discovery selects exact source version when source/record version numbers differ and newer tips exist. |
| A3.03 | Missing/ambiguous/moved references, malformed record, cross-project reference, tampered hash and unsupported format block. |
| A3.04 | Streaming size limits, network cancellation, signed-host/redirect rejection and absence of APS tokens on storage requests. |
| A3.05 | Wrong owner/session/request, duplicate intent, conflicting result, account switch and expired confirmation cannot trigger import. |
| A3.06 | Nonempty targets containing only tanks, valves, stations or definitions are rejected; unreadable tables do not pass emptiness. Active-network switch invalidates confirmation. |
| A3.07 | Explicit mapping tests cover IDs, pipe endpoints, parallel links, numbers, units, defaults and allowed metadata exclusions. Populated unsupported pump/curve/control data blocks. |
| A3.08 | Inject field/write/read-back errors and cancellation; verify rollback and truthful result counts. Never report zero imported rows as success. |
| A3.09 | Duplicate claims/results, disconnects before/after commit and restart do not execute an import twice; uncertain outcomes remain visibly unresolved. |
| A3.10 | Regress existing preparation/publication and upload popup behaviour. |

Manual acceptance on WS Pro 2026.3.1:
- Use the embedded Ruby version reported by WS Pro (the observed error trace used Ruby 2.4.0); syntax/library calls must work there. Do not assume modern standalone Ruby features.
- Verify supported database/network identity properties, transaction semantics, target emptiness classification and row creation/type conversion in the real scripting interface before enabling writes.
- Publish a supported fixture to the designated ACC test folder; record the selected publication/source version IDs, source hash and expected data.
- Run Load from ACC with connector closed, choose that version, inspect preflight, confirm a fresh empty target and verify counts/connectivity/fields after import and reopening the network.
- Test D1 or other richer models against the declared mapping; if complex pump/control data cannot be restored, record Blocked rather than weakening acceptance.
- Demonstrate cancellation and target changes without damaging existing work.
- Record evidence separately from implementation status. Full simulation equivalence is not an exit claim.

## Implementation sequence

1. [x] Define Phase 3 specification, source policy, bridge proposal and acceptance checks (this document).
2. [x] Add Ruby-to-desktop retrieval registration/startup and request ownership (handoff only; embedded WS Pro acceptance pending).
3. [ ] Add ACC publication/version picker and read-only discovery.
4. [ ] Add bounded exact-source download, integrity checks and staging.
5. [ ] Implement target identity, comprehensive emptiness checks and explicit confirmation.
6. [ ] Implement typed CSV preflight/import and verified transaction handling.
7. [ ] Implement read-back comparison, durable outcomes and reconciliation.
8. [ ] Complete automated/real-WS-Pro acceptance and operator documentation.
9. [ ] Specify and implement INP expansion separately (3B).

### Files expected to change in implementation
- plugins/infoworks-wspro/open_from_acc.rb (replace the legacy server workflow).
- Connector.Desktop.Bridge/DesktopBridge.cs and new retrieval state/package services.
- Connector.Autodesk/AccDiscovery.cs and a new read-only retrieval service.
- Connector.Desktop/MainWindow.xaml.cs, a new retrieval controller and download UI assets.
- Connector.Desktop.Checks and Ruby import fixtures/harness.
- Desktop README and acceptance evidence.
- export_to_desktop.rb only if shared startup extraction is justified; preserve its current behaviour.

### Decisions/gates to resolve during implementation
Exact supported WS Pro target identity accessors; scalar/table mapping and dependency order; valid system-default tables in empty networks; rollback/read-back behaviour; units/CRS representation; trusted storage URL patterns; maximum wait/cancellation UX in embedded Ruby. These are implementation gates, not permission to skip validation or claims that APIs already exist.

## Step 2 implementation (2026-09-22)

Implemented POST /desktop/v1/retrievals/{requestId} and owner-scoped GET of the same route. Registration JSON is bounded to 16 KiB; fields are requestId, clientInstanceId, processId, windowsSessionId, networkName, targetHandle and sourceToolVersion. GET requires X-Client-Instance in addition to the session bearer token. Registration validates a live process in the current Windows session. Same-user processes remain within the existing trust boundary; claimed process/client identifiers are correlation, not independent OS authentication.

Persist receipts under restricted retrievals/<requestId>.json. State is HandoffOnly or Cancelled, with importEnabled=false and targetVerified=false. Identical retries return the receipt without reopening it; conflicting intents return 409. Historical receipts do not reopen on application startup. Closing the popup persists cancellation through the trusted WPF controller.

Capabilities expose retrievalHandoff=true and retrievalImport=false. Ruby checks these before registering and returns immediately after acknowledgement. The Ruby object_id targetHandle is invocation-local diagnostic information, NOT a stable database/network identity or permission to import. The script only reads the target name; stable identity, comprehensive emptiness checks, target recheck and long-lived import handshake remain Step 5 gates. No download, claim, preflight, result or HTTP cancellation routes are enabled yet.

Incoming requests are buffered until WebView readiness and queued while another retrieval/upload modal is active. Minimized windows are restored; target text is rendered as text, not HTML. Selection/import buttons are disabled and the current limitation is explicit. Cross-workflow queueing preserves the active modal; no strict global FIFO across upload and retrieval queues is claimed.

Verification: isolated build passed with zero warnings/errors; 16 retrieval protocol checks and 23 existing bridge checks passed. Real WPF/WebView2 checks passed for startup buffering, minimized activation, escaped target text, duplicate suppression, queueing, cancellation and upload coexistence. No live ACC calls or WS Pro writes were made. Embedded Ruby 2.4 execution and real WS Pro launch remain manual acceptance; no standalone Ruby executable was available.

Manual check: close the connector, open a new empty network in WS Pro, run the updated open_from_acc.rb. Expect automatic desktop startup, a Load from ACC handoff popup naming the target, disabled selection/import controls, and a console acknowledgement explicitly stating no download/import. Close request; rerun Ruby to create a new request. If an older connector is running, close it before retrying. This is not Phase 3 completion.
