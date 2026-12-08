---
Status: accepted
---

# 采用混合轨迹规划引擎 + Codex 风格独立 AI 页 + 两阶段原生确认下发实现自然语言智能书写

在 `WriteMatches.optix` 中新增第 5 标签页 `Screen05_AIWriter`（左 `416 px` 复刻 Codex 极简流式对话与思维链面板、中 `404 px` 2D 精确路径网格 / 3D 虚拟试写一键切换视口、右 `168 px` Optix 原生安全控制条），基于 OpenAI 兼容 SSE 协议接入大模型并内置无网离线规则兜底，结合约 3,000~3,500 个常用汉字离线标准笔顺库与完整 ASCII 单线字库构成**混合轨迹规划引擎**。在遵守并深化 `ADR-0006` 安全边界的前提下，HTTP 层仅负责 LLM 流式规划、本地 `llm_config.json` 配置（列入 `.gitignore`）与候选轨迹内存暂存，**绝不直接写入 PLC**；用户审阅预览并点击右侧 Optix 原生按钮「确认下发并绘制」后，由 C# `RuntimeNetLogic` 校验安全互锁并写入 Micro850 100 节点**动态轨迹通道**（`HMI_DynX/Y/Pen/Diag[1..100]`、`HMI_DynCount`、`HMI_StartDyn`），在 F5 无硬件模式下则自动启动本机运动学仿真驱动 `Model/PLC_Interface` 实现全屏 HMI 与 3D 数字孪生联动。

## Considered Options

- **纯 LLM 直接输出全部汉字坐标**：零字库依赖，但复杂汉字极易出现笔画错位、比例失调与缺笔，无法满足工程演示稳定性要求。
- **通过 HTTP POST `/api/ai/commit` 由浏览器直接写 PLC**：界面可全部收拢进 `WebBrowser`，但会打破 `ADR-0006` 中“Web 层零 PLC 写权限”的安全隔离，故改用右侧 Optix 原生按钮调用 C# `[ExportMethod]` 实现两阶段确认下发。
- **采用逐点握手流式队列（`Seq/AckSeq`）下发无限点数**：虽突破点数上限，但书写全程强依赖 EtherNet/IP 实时不断线且每段引入握手延迟；改用 100 节点固定容量平行数组（单 `REAL[1..100]` 仅 400 字节，与 `ADR-0003` 一脉相承），PLC 接收后可完全自主离线跑完并受本地急停硬保护。
- **将 AI 对话做成 `Screen04_DigitalTwin` 侧拉抽屉**：在 `1024 × 600` 分辨率下展开抽屉会遮挡约 40% 的 3D 视口；改为独立第 5 页并升级底栏为紧凑 5 Tab，兼顾大视野监控与完整 AI 工作流。
- **仅靠系统环境变量配置 LLM API Key**：现场演示切换厂商模型或应急切离线兜底需重启 Optix；改为本机外置 `llm_config.json`（`.gitignore` 忽略）+ 画面内脱敏配置弹窗，支持热切换。

## Consequences

- `Draw_HNUST.st` 内部工作数组由 `[1..25]` 扩展至 `[1..100]`，并新增 6 个全局 `HMI_Dyn*` 变量（总 CIP 绑定标签由 57 增至 63，`HMI_*` 标签由 29 增至 35），同时保留原有 `"HNUST"`、`"中"` 字与 Z 轴四键示教逻辑零退化，PLC 侧强制执行 `X ∈ [0..80]`、`Y ∈ [0..60]` 安全钳位。
- `MainWindow` 底栏由 4 Tab 升级为 5 Tab，需先在 Figma（Phase 0）完成 `05_浅色_AI智能书写`（复刻 Codex 极简流式交互风格）与 5 页底栏视觉统一后再落地 `GenerateHMI.cs`。
- 离线标准笔顺库（~1.5–2.5 MB）存放于工程本地供规划器离线读取，`llm_config.json` 加入 `.gitignore` 防止 API Key 泄露至版本库。
- `tools/verify.ps1` 需同步升级校验 63 标签契约（含数组维度）、离线字库存在性、`llm_config.json` 的 `.gitignore` 保护及 C# 0 警告编译。
