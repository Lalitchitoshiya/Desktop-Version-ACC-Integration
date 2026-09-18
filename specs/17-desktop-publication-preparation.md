# 17 - Desktop publication preparation

Status: next implementation slice of Desktop Phase 2 (2026-09-17).

## Sequence

Phase 2A provides public-client PKCE sign-in and read-only ACC discovery. User screenshot confirms a connected Autodesk identity; ACC project/folder discovery and write permissions remain unverified. Phase 2B1 adds local preparation described here. Phase 2B2 will add explicit destination confirmation, required write scopes, source lineage, paired cloud versions, a durable transfer journal, recovery and translation verification. Download/import is Phase 3.

## Requirements for Phase 2B1

- A selected inspection request ID is the only input; never accept a filesystem path from WebView2.
- Re-read the saved receipt, validate its request identity, and verify source byte length and SHA-256 before conversion.
- Require an Inspected receipt with nonzero recognized nodes. Block incomplete source-field exports.
- Reuse the existing graph extractor, property catalogue and viewable writer through Connector.Core, without a server runtime dependency.
- Block node/link count discrepancies, blank/duplicate identities, missing endpoints, non-finite geometry/hydraulic measurements and coincident link endpoints. Do not silently allow elements to disappear from the viewable.
- Until the inherited ASCII writer supports international text, block non-ASCII input/model names rather than silently replacing characters.
- Surface inherited limitations: schematic geometry, generic link types, incomplete complex/INP metadata, unknown CRS/unit assumptions. Prepared does not imply full hydraulic fidelity, ACC translation success or simulation readiness.
- Commit a local package atomically: exact source copy, network.ifc and manifest.json with preparation ID, request ID, source/companion hashes and lengths, recognized/rendered counts, warnings and creation time. Manifest records conversionMethod v4 for the later translation stage.
- Failed/cancelled preparation must not create a committed package. Previous packages remain intact. Retrying creates a new preparation ID; future cloud transfer idempotency is separate.
- Show Prepare for ACC, progress, cancellation, blockers and the committed package directory in the selected inspection. Stale results from another selected inspection must not replace its display.
- Restore the latest preparation report when reselecting an inspection or restarting. A restored Prepared report is historical; transfer must reverify package files before use.
- No Autodesk API writes, extra OAuth scopes, approval-state changes or WS Pro imports in this slice.

## Acceptance

Automated checks: valid CSV/INP packages; exact source hashes; persisted report; modified/missing source; source needing attention; missing coordinates/endpoints; duplicate IDs; nonfinite values; cancellation; package checksums; retained supported properties; no silently missing entities. WPF smoke: select/prepare fixture, show result without live cloud access. Build the legacy server after moving shared code to ensure it still resolves the same types.

Manual: run the desktop export script, compare counts/warnings, prepare, inspect local package, restart and revisit. Toolbar configuration stays queued.

Reference: existing conversion limitations in 14-cad-visualization.md; local source receipt contract in 16-desktop-acceptance.md.

## Pump curve classification correction (2026-09-18)
- WS Pro CSV `wn_pump` records define reusable pump curves; exclude them from spatial link counts and the named link index. Preserve these records in the exact source package.
- Count `wn_pst` as a spatial station link and include it in the pump summary, not the valve summary. EPANET [PUMPS] records remain spatial links.
- Retain coverage and endpoint validation; missing station geometry must still block preparation.
- Existing inspection receipts are historical. After installing this correction, export again from WS Pro to create a fresh inspection; old blocked receipts are not rewritten.
- Regression checks cover station/curve coexistence, unused definitions, exact source retention, missing station endpoints and EPANET pump links.
- Autodesk references: [Network data fields](https://help.autodesk.com/cloudhelp/2025/ENU/WSPro-Help/files/GUID-E8F19079-AA58-4951-80D8-14CBF6883EE9.htm), [About pumping stations](https://help.autodesk.com/cloudhelp/2026/ENU/WSPro-Help/files/GUID-6067CAF5-130E-46BF-A469-69A848930BE8.htm).
Verification: all 25 preparation checks passed. A read-only replay of D1's saved source into an isolated workspace produced Prepared with 11 nodes and 13 links. The original receipt was not modified and no cloud requests were made. Normal desktop build passed with zero warnings/errors.
