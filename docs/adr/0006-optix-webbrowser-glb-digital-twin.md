---
Status: accepted
---

# 采用 Optix WebBrowser + 本地只读 HttpListener + Blender glTF 实现十字滑台 3D 数字孪生

在 `WriteMatches.optix` 中新增第 4 标签页 `Screen04_DigitalTwin`（左 `824 × 464` 3D 视口 + 右 `172 × 464` Optix 原生快捷控制条），通过 Optix 原生 `WebBrowser` 控件加载由 `RuntimeNetLogic`（`DigitalTwinServer.cs`）在 `http://127.0.0.1:8765/` 托管的本地离线 Three.js 前端与 Blender 兼容的 `writing_machine.glb` 模型。3D 运动学严格对齐实机**十字滑台式结构**（固定机架与后立柱、`AxisY` → `AxisX` → `PaperBed` 驮纸面做相对反向平移 `(-Pos1, -Pos2)`、立柱 `AxisZ` 笔架上下运动），3D 墨迹作为 `PaperBed` 子节点随纸面同步移动；真机落笔采用智能双源判定（`Draw_HNUST` 优先读 `HMI_CurPen`/`HMI_ZCurPos`，原 `Action` “中”字零改动兼容 `Pos3 > 5.0`），并提供纯前端隔离的离线演示模式。

## Considered Options

- **独立外部 3D 软件 / 浏览器双窗口运行**：答辩需来回切换窗口且割裂 HMI 体验，无法体现 Optix 一体化组态优势。
- **使用公网 CDN 加载 Three.js**：在实验室无外网或本机代理异常环境下会导致 3D 视图白屏，故改为 100% 本地离线打包至 `ProjectFiles/web/vendor/`。
- **通过 HTTP POST 开放 3D 前端反向写 PLC**：扩大通信安全面且重复实现 Momentary/互锁逻辑；改由右侧 Optix 原生快捷控制条复用 `Model/PLC_Interface` 安全绑定，`HttpListener` 保持纯只读 `/api/state`。
- **将离线演示直接写入 `Model/PLC_Interface`**：在已绑定真实 Micro850 CIP 驱动时易与离线通讯重试产生状态竞争；改由 3D 前端独立运行演示模式，零污染 PLC 模型。
- **采用龙门固定纸面结构建模**：与实验室十字滑台实机不符；采用十字滑台层级并在 Three.js 中同时兼容 `AxisY→AxisX` 与 `AxisX→AxisY` 两种嵌套顺序。

## Consequences

- `writing_machine.glb` 按真实公制（`1 m = 1000 mm`）与固定节点名（`AxisX` / `AxisY` / `AxisZ` / `PaperBed`）导出，用户随时可在 Blender 中导入美化后覆盖替换，点击画面 04 的「刷新 3D 视图」即可热重载。
- `MainWindow` 底栏由 3 Tab 扩展为 4 Tab，需在 Figma 浅色设计稿（Phase 0）与 `GenerateHMI.cs` 中保持视觉与尺寸一致。
- `tools/verify.ps1` 需同步纳入 `DigitalTwinServer.cs` 编译检查、离线 Three.js 资源存在性及 `writing_machine.glb` 字节一致性校验。
