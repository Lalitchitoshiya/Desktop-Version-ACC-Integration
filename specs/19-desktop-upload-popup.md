# 19 - Desktop upload destination popup
Status: implemented; automated WPF checks pass (2026-09-18). Live WS Pro-to-ACC acceptance pending.

## Workflow
WS Pro export -> foreground desktop -> modal destination popup -> automatic preparation -> publishing consent when needed -> choose ACC account/project/folder and model name -> existing native publication confirmation -> upload progress/result.

The popup is a modal dialog inside standalone WPF/WebView2. Reuse the existing account, preparation and publication controllers; no hosted server or duplicate token handling.

## Requirements
- Only incoming exports open automatically; history restoration must not open old exports.
- Buffer incoming receipts before WebView readiness.
- Reuse an existing prepared package to preserve resume identity; automatically prepare a received export without a report once. Show blockers and explicit retry.
- Show model identity, counts, warnings, preparation and destination in one place.
- Auto-load accounts when connected and idle. Never automatically initiate browser login or cloud writes.
- Explain disabled publication: preparation, publishing consent, folder selection or active operation.
- Queue distinct incoming request IDs while open; never switch active model/destination. Deduplicate retries.
- Allow reopening the selected historical inspection manually.
- Prevent dismissal during active preparation/account/transfer operations; existing cancel controls remain available.
- Preserve native confirmation, scoped consent, version pairing and recovery from spec 18.
- Toolbar setup remains queued; manual Ruby execution invokes the same path. Ruby reports source receipt, not publication success.

## Acceptance
WPF tests: incoming export opens popup and prepares; no auth/folder means publication disabled with reasons; history does not auto-open; second export queues without replacing active model; duplicate receipt does not queue twice; reopen reuses package; close restores dashboard controls. No live uploads in automated checks.

## Evidence
WPF/WebView2 smoke passed with real local source receipt and automatic conversion: history isolation, incoming popup, pre-window receipt replay, source identity preservation, queued/duplicate exports, package reuse on reopening, publication prerequisite guidance, and dashboard restoration. Screenshots visually reviewed. No Autodesk cloud writes were performed. The normal desktop executable is rebuilt for manual verification.

## Blocker visibility correction (2026-09-18)
Display the first preparation blocker beside the model counts. A final generic completion status must not overwrite it. Keep the detailed blockers expanded and Publish disabled until preparation succeeds. WPF regression checks cover this completion ordering.

Verification: WPF/WebView2 checks passed, including a blocked fixture retaining its geometry coverage reason after preparation completes. Evidence: artifacts/pump-count-fix/evidence/ui-ab445e342edc4acfb46f884bd43f6643/blocked-popup.png.

## Ruby auto-start path handling (2026-09-18)
Use Process.spawn([executable, executable], :chdir => File.dirname(executable)) so executable paths containing spaces are passed as one executable, without shell parsing. Reuse the authenticated running connector when available; otherwise start the executable and wait for the local bridge before sending the export.
Manual acceptance: close the connector and run export_to_desktop.rb from WS Pro in the desktop repository (whose path contains spaces). Verify automatic startup, receipt and destination popup. Repeat while the connector is already running and verify it is reused.
The executable exists at the configured development path. Launch syntax was checked against Ruby Process.spawn documentation; end-to-end execution inside WS Pro remains pending.
Reference: https://docs.ruby-lang.org/en/master/Process.html#method-c-spawn