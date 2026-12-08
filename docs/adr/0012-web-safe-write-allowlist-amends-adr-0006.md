---
Status: accepted
---

# Web 层受控窄写白名单（局部修订 ADR-0006 / ADR-0011 的“Web 零 PLC 写权限”）

`ADR-0006`、`ADR-0007` 与 `ADR-0011` 曾规定本地 HTTP 服务（`127.0.0.1:8765`）对 `Model/PLC_Interface` **零写权限**。V5.0 的 `07 运维中心` 为了在同一页面内完成“暂停/续写、空跑、单步、工艺配方应用、故障演练”，引入了 `/api/ops/runctrl`、`/api/ops/recipe/apply`、`/api/ops/fault` 三个会写 PLC 变量的接口，与上述 ADR 冲突。经评审选择**保留这些接口并修订原则**：Web 层不再是“绝对零写”，而是“**仅允许向白名单内、方向安全或参数受限的变量写入**”，且每次写入必须同时通过三重闸门。

## 三重闸门（`DigitalTwinServer.cs` 中 `WebWriteAllowlist` / `Authorize` / `WebPlcWrite`）

1. **白名单**：仅 `HMI_Hold`、`HMI_DryRun`、`HMI_SingleStep`、`HMI_SpeedOverride`、`HMI_CharW/H/Gap`、`HMI_T_XY_ms`、`HMI_T_Z_ms`、`HMI_BedLvlEnable`，以及演练专用镜像 `HMI_CommLost`、`HMI_ErrID1`。
2. **角色**：暂停/空跑/单步需 `Operator`；应用工艺配方与故障演练需 `Engineer`；提权必须校验 PIN（可由 `OPS_ENGINEER_PIN` / `OPS_ADMIN_PIN` 环境变量覆盖，空 PIN 一律拒绝）。
3. **状态与量程**：“不安全方向”动作（续写、关闭空跑、应用配方、故障演练）仅在设备空闲且无急停/通信丢失/轴报警时放行；数值写入按 PLC 同款量程钳位（倍率 25–200、字宽 4–20 等）。

**仍然禁止从 Web 写入**（只能由 Optix 原生控件触发）：`HMI_StartDyn`、`HMI_Dyn*` 轨迹数组与握手位、`HMI_JogZDown/Up`、`HMI_CalRecord/CalGoMid`、`HMI_Stop`、`HMI_StartHNUST`。AI 轨迹下发的**两阶段原生确认**（`ADR-0007`）完全不变。

## Considered Options

- **A. 删除全部 Web 写接口，改为 01 屏原生按钮**：最严格、与原 ADR 一致，但 07 屏需在 Web 页与原生控件间来回切换，且需新增多个原生控件，未被采纳。
- **B. 保留接口 + 白名单闸门（采纳）**：交互最顺滑，风险由“方向安全 + 角色 + 状态 + 审计”收敛。
- **C. 保留接口且不加限制**：违反最小权限原则，明确否决。

## Consequences

- `tools/verify.ps1` 新增守卫：`HandleRequestAsync` 内**不得出现直接 `WritePlcVar(` 调用**，所有 Web 写入必须经 `WebPlcWrite`，且白名单不得包含轨迹触发/点动/急停类变量。
- 任何放行或拒绝都会写入 `OpsTelemetryService` 审计日志（`WebRunControl` / `FaultDrill` / `WebWriteDenied`），可在 `07 屏 ③ 操作审计日志` 追溯。
- 该决定可逆性较高，但属于对既有安全原则的**有意例外**，后续新增任何 Web 写变量都必须先修订本 ADR。
