# WS Pro ↔ ACC workflow flowcharts

Rendered automatically on GitHub, in VS Code Markdown preview (with a Mermaid extension),
or by pasting a code block into https://mermaid.live.
Colours: blue = WS Pro (Ruby), purple = desktop connector, orange = ACC, red = stop, green = end.
Images: [upload-to-acc.png](flowcharts/upload-to-acc.png), [load-from-acc.png](flowcharts/load-from-acc.png) (SVG versions alongside).

## 1. Upload: WS Pro → ACC

```mermaid
flowchart TD
    U1["WS Pro: open source network<br/>run export_to_desktop.rb"]:::ws
    U2["WS Pro: find or start connector<br/>loopback, same Windows session, token"]:::ws
    U3["WS Pro: write every table to CSV<br/>complex values as CCTECH_JSON_V1"]:::ws
    U4["Connector: receive and inspect export"]:::dc
    U5{"Connector: package prepared?<br/>graph + IFC viewable + SHA-256"}:::dc
    U6["Connector: sign in to Autodesk<br/>choose account, project, folder, name"]:::dc
    U7{"Connector: confirm Publish?"}:::dc
    U8["ACC: upload name.source.csv<br/>and name.viewable.ifc"]:::acc
    U9["ACC: commit name.publication.json last<br/>exact version IDs + checksums"]:::acc
    U10["ACC: start SVF2 translation"]:::acc
    U11(["Connector: Published<br/>journal allows resume"]):::done
    X1["Blockers shown<br/>Publish disabled"]:::stop
    X2["Cancelled<br/>nothing uploaded"]:::stop

    U1 --> U2 --> U3 --> U4 --> U5
    U5 -- Yes --> U6 --> U7
    U5 -- No --> X1
    U7 -- Yes --> U8 --> U9 --> U10 --> U11
    U7 -- No --> X2

    classDef ws fill:#e1f0f5,stroke:#1f6f8b,color:#14212b
    classDef dc fill:#ebe8f8,stroke:#5b4fb3,color:#14212b
    classDef acc fill:#f8ebe2,stroke:#b3561f,color:#14212b
    classDef stop fill:#fbe6e9,stroke:#b42335,color:#14212b
    classDef done fill:#e2f3ea,stroke:#1d7a4a,color:#14212b
```

## 2. Load from ACC: ACC → new WS Pro network

```mermaid
flowchart TD
    L1["WS Pro: create new EMPTY network<br/>run open_from_acc.rb"]:::ws
    L2["WS Pro: register request<br/>target identity + table snapshot"]:::ws
    L3["Connector: pick account, project, folder,<br/>publication, exact version<br/>click Open in WS Pro"]:::dc
    L4["ACC: read publication record<br/>download exact source CSV"]:::acc
    L5{"Connector: SHA-256 matches and<br/>source data supported?"}:::dc
    L6{"WS Pro: target still the same<br/>and empty?"}:::ws
    L7{"Connector: units and coordinates<br/>match or confirmed?"}:::dc
    C1["User ticks confirmation<br/>clicks Open again"]:::dc
    L8{"WS Pro: valid for installed<br/>schema?"}:::ws
    L9{"Connector: final confirmation?"}:::dc
    L10["WS Pro: one-time claim<br/>trial pass: write, read back, roll back<br/>GC paused"]:::ws
    L11{"WS Pro: real pass: write, read back,<br/>commit, read back OK?"}:::ws
    L12(["Committed: verified row counts<br/>save the network"]):::done
    B1["Blocked: shown beside Open<br/>nothing written"]:::stop
    B2["Cancelled: nothing written"]:::stop
    B3["Rolled back, or Outcome unknown<br/>no automatic retry"]:::stop

    L1 --> L2 --> L3 --> L4 --> L5
    L5 -- Yes --> L6
    L6 -- Yes --> L7
    L7 -- Yes --> L8
    L7 -- Not known --> C1 --> L7
    L8 -- Ready --> L9
    L9 -- Yes --> L10 --> L11
    L11 -- Yes --> L12
    L5 -- No --> B1
    L6 -- No --> B1
    L8 -- Blocked --> B1
    L9 -- No --> B2
    L11 -- No --> B3

    classDef ws fill:#e1f0f5,stroke:#1f6f8b,color:#14212b
    classDef dc fill:#ebe8f8,stroke:#5b4fb3,color:#14212b
    classDef acc fill:#f8ebe2,stroke:#b3561f,color:#14212b
    classDef stop fill:#fbe6e9,stroke:#b42335,color:#14212b
    classDef done fill:#e2f3ea,stroke:#1d7a4a,color:#14212b
```
