# FactoryTalk Optix 1.4.0.938 & CCW ST Gotchas

Unwritten constraints and API quirks verified against this machine's Optix `1.4.0.938` SDK and Micro850 CCW v12 compiler.

## Optix 1.4.0.938 `DesignTimeNetLogic` Rules

- **Attach first, bind second**: Add every widget to its parent (`parent.Add(child)`) and attach every converter to its target (`targetVar.SetConverter(conv)`) **before** calling `SetDynamicLink(...)`. Calling `SetDynamicLink` on detached nodes fails to resolve the OPC UA ancestor `NodePath`.
- **Converter source namespaces**:
  - `ExpressionEvaluator` `Source0..N` and `ValueMapConverter` `Pairs` use `FTOptix.CoreBase` namespace (`new QualifiedName(FTOptix.CoreBase.ObjectTypes.ExpressionEvaluator.NamespaceIndex, "Source0")`).
  - `StringFormatter` `Source0..N` uses the project namespace (`"Source0"`).
  - Clear `vmc.GetObject("Pairs").Children.Clear()` before populating `ValueMapPair` items.
- **C# compile ambiguities**:
  - Alias `using OptixEventHandler = FTOptix.CoreBase.EventHandler;` to avoid `CS0104` clash with `System.EventHandler`.
  - Suffix `Color` ARGB hex literals with `u` (`new Color(0x403B6E9Cu)`) to avoid `CS0121` clash between `Color(uint)` and `Color(UAValue)`.
  - `LocalizedText` parameter order is `new LocalizedText(text, "zh-CN")`.
- **Button styling & events**: `Button` has no `CornerRadius` or `BorderColor`. Layer a `Rectangle` frame with a transparent full-size `Button` (`Style = "Transparent"`, `BackgroundColor = Color(0x00000000u)`) on top. Wire Momentary actions via `MouseDownEvent` (`true`) + `MouseUpEvent` (`false`) calling `VariableCommands.Set`.
- **DesignTimeNetLogic YAML registration**: Place under `Nodes/NetLogic/NetLogic.yaml` with `BehaviourStartPriority` (`Byte = 180`) and one `Class: Method` entry per `[ExportMethod]`.
- **Optix Studio reload hazard**: When modifying `.optix`, `NetLogic.yaml`, or `WriteMatches.csproj` externally while Optix Studio is open, close Optix Studio **without saving** first, then reopen the project so the in-memory model stays synced with disk.
- **Micro850 CIP driver**: Use `FTOptix.MicroController` (`ControllerType.M800`, `Protocol.Ethernet`). Bit-level and embedded I/O tags map directly via `SymbolName` (`"Start.0"`, `"Next.0"`, `"_IO_EM_DI_19"`..`"_IO_EM_DI_27"`, `"_IO_EM_DO_18"`).

## Optix 1.4.0.938 `RuntimeNetLogic` & `WebBrowser` (Qt WebEngine) Rules

- **`RuntimeNetLogic` YAML registration**: Register under `Nodes/NetLogic/NetLogic.yaml` with only `- Name: <ClassName>` and `Type: NetLogic` — **omit** `BehaviourStartPriority: 180` (that is for `DesignTimeNetLogic`). Always cancel/stop/close `HttpListener` inside `Stop()` so F5 Emulator restarts do not hit port-in-use errors.
- **Calling a sibling widget method inside a `ScreenType` (e.g. `WebBrowser.Refresh`)**: Setting `ObjectPointer.Value = widget.NodeId` alone targets the type definition. Attach a `DynamicLink` (`DataTypes.NodePath`, `Mode = Read`) on `ObjectPointer` using the relative ancestor path `.../<SiblingWidget>@NodeId` so runtime `PanelLoader` instances invoke the method on the live widget.
- **Offline ESM in Qt WebEngine (no CDN / no `importmap`)**: Vendor Three.js modules locally under `ProjectFiles/web/vendor/` and rewrite bare specifiers (`from 'three'`, `from '../utils/...'`) to direct relative paths (`from './three.module.min.js'`). Avoid `<script type="importmap">` so older Chromium/Qt WebEngine runtimes load cleanly offline.
- **Windows ANGLE WebGL line width**: `THREE.LineBasicMaterial.linewidth` is clamped to `1 px` on Windows Direct3D/ANGLE. Render visible 3D ink/trajectories as flat triangle-ribbon `Mesh` quads attached as a child of `PaperBed` rather than `THREE.Line`.
- **Hot-reloading `.glb` assets**: Combine `WebBrowser.IncognitoMode = true`, `Cache-Control: no-cache` on static responses, and a `?v=${Date.now()}` query parameter in `GLTFLoader.load(...)` so `WebBrowser.Refresh()` always fetches replaced Blender `.glb` files.

## Micro850 CCW (ISaGRAF) ST Rules

- **Single-point `TON` call**: Invoke each `TON` instance (`TON_Wait`, `TON_Gap`) exactly once per POU scan (unified at the bottom of `Draw_HNUST.st`) with fixed parameter expressions (`IN := WaitIn, PT := WaitPT`).
- **`TIME` variables**: Leave `InitialValue` blank in CCW local variable tables; convert `DINT` milliseconds via `ANY_TO_TIME(HMI_T_XY_ms)`.
- **Strict `REAL` arithmetic**: Write decimal literals (`0.0`, `0.5`, `5.0`); keep `DINT` and `REAL` operands separated.
- **Physical Z-axis polarity**: `+Z` moves UP toward top limit; `-Z` moves DOWN toward paper (`Z_DOWN = -20.0`, `Z_Bottom < Z_Top`).
