---
Status: accepted
---

# 采用 Optix DesignTimeNetLogic 与混合分层架构自动生成组态画面

采用 FactoryTalk Optix 官方内置的 `DesignTimeNetLogic`（C# 设计期脚本，调用 `InformationModel.Make<T>` 与 `SetDynamicLink`）根据既定浅色低饱和设计规范一键生成全部 3 张 `1024 × 600` 画面与全部 Micro850 CIP 动态变量绑定；复杂静态背景（XY 坐标网格底图与 Z 轴丝杆剖面底图）从 Figma 浅色稿导出至 `hmi/assets/` 作为 `Image` 背景层，所有可交互控件与动态位置光标均使用 Optix 原生控件生成并绑定真实 PLC 全局标签。

## Considered Options

- **CLI-Anything**：依赖分析开源软件源代码，不适用于闭源商业软件 FactoryTalk Optix Studio。
- **Playwright / 桌面 Computer Use**：Optix Studio 为原生桌面软件非 Web 应用，视觉点选 100+ 控件与 30+ 树状变量链接极易出错且不可复现。
- **自研独立 Optix MCP Server**：需额外承担协议封装与调试成本，对当前 3 画面课程设计投入产出比偏低（后续可将本方案的生成器核心抽离封装演进为 MCP）。
- **手工直接改写 `Nodes/UI/*.yaml`**：需自行维护 OPC UA GUID 与节点引用完整性，容错率低于官方 `InformationModel` API。

## Consequences

- 仓库按 `plc/`、`hmi/`、`legacy/`、`docs/` 清晰拆分，Optix 实际工程存放于 `hmi/project/WriteMatches/`。
- **Model-First 解耦中间层**：唯一真源脚本 [GenerateHMI.cs](../../hmi/project/WriteMatches/ProjectFiles/NetSolution/GenerateHMI.cs)（`DesignTimeNetLogic`）提供两步式指令：
  1. `BuildLightHMI()` 先在 `Model/PLC_Interface` 建立 57 个带真实演示初值的镜像变量（29 个 `HMI_*` + 18 个既有 `Main`/`Action` 标签 + 10 个硬件 I/O 标签），并将全部 3 张 `1024 × 600` 画面与交互绑定到该中间层，支持无 PLC 时直接 F5 本地仿真验收；
  2. `SetupOfflineMicro850AndBind()` / `BindModelToPLC()` 一键创建或扫描 Micro850 CIP 标签（兼容 `MicroControllerDriver` 与 `RAEtherNetIPDriver`）并将 `Model/PLC_Interface` 57/57 动态重链至真实 PLC 标签，UI 画面零改动。
- 修改布局、配色或变量映射后只需重新执行一次 `BuildLightHMI()` 即可幂等重建，实现画面与绑定的代码化可复现。
