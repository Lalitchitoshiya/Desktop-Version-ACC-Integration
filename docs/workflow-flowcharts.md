# WS Pro ↔ ACC workflow flowcharts

Rendered automatically on GitHub, in VS Code Markdown preview (with a Mermaid extension),
or by pasting a code block into https://mermaid.live.

## 1. Upload: WS Pro → ACC

```mermaid
flowchart TD
    subgraph WS["WS Pro · export_to_desktop.rb"]
        U1["Open source network<br/>run export_to_desktop.rb"]
        U2["Find or start connector<br/>session.json: loopback, same Windows session, token"]
        U3["Write every table to sectioned CSV<br/>complex values as CCTECH_JSON_V1"]
    end
    subgraph DC["Desktop connector"]
        U4["Receive and inspect export<br/>POST /desktop/v1/exports/{id}"]
        U5{"Package prepared?<br/>graph + IFC viewable + SHA-256"}
        U6["Sign in to Autodesk<br/>choose account / project / folder / name"]
        U7{"Confirm Publish?"}
        U11(["Show result: Published<br/>journal allows resume"])
        X1["Blockers shown<br/>Publish disabled"]
        X2["Cancelled<br/>nothing uploaded"]
    end
    subgraph ACC["Autodesk ACC"]
        U8["Upload name.source.csv<br/>and name.viewable.ifc"]
        U9["Commit name.publication.json last<br/>exact version IDs + checksums"]
        U10["Start SVF2 translation<br/>for viewing in ACC"]
    end

    U1 --> U2 --> U3 --> U4 --> U5
    U5 -- Yes --> U6 --> U7
    U5 -- No --> X1
    U7 -- Yes --> U8 --> U9 --> U10 --> U11
    U7 -- No --> X2
```

## 2. Load from ACC: ACC → new WS Pro network

```mermaid
flowchart TD
    subgraph WS["WS Pro · open_from_acc.rb / import_worker.rb / typed_import.rb"]
        L1["Create new EMPTY network<br/>run open_from_acc.rb"]
        L2["Register request<br/>target identity + table snapshot"]
        L6{"Target still the same<br/>and empty?"}
        L8{"Valid for installed<br/>WS Pro schema?"}
        L10["One-time claim<br/>trial pass: write, read back, ROLL BACK<br/>(GC paused)"]
        L11{"Real pass: write, read back,<br/>commit, read back again OK?"}
    end
    subgraph DC["Desktop connector"]
        L3["Pick account / project / folder /<br/>publication / exact version<br/>click Open in WS Pro"]
        L5{"SHA-256 matches and<br/>source data supported?"}
        L7{"Units and coordinates<br/>match or confirmed?"}
        L9{"Final confirmation?"}
        L12(["Committed<br/>verified row counts → save network"])
        B1["Blocked<br/>shown beside Open, nothing written"]
        B2["Cancelled<br/>nothing written"]
        B3["Rolled back, or Outcome unknown<br/>no automatic retry"]
        C1["User ticks confirmation<br/>clicks Open again"]
    end
    subgraph ACC["Autodesk ACC"]
        L4["Read publication record<br/>download exact source CSV"]
    end

    L1 --> L2 --> L3 --> L4 --> L5
    L5 -- Yes --> L6
    L5 -- No --> B1
    L6 -- Yes --> L7
    L6 -- No --> B1
    L7 -- Yes --> L8
    L7 -- Not known --> C1 --> L7
    L8 -- Ready --> L9
    L8 -- Blocked --> B1
    L9 -- Yes --> L10 --> L11
    L9 -- No --> B2
    L11 -- Yes --> L12
    L11 -- No --> B3
```
