---
Status: accepted
---

# 采用微步点动复用既有 `Pos3/Move3` 实现 Z 轴四键示教标定

新增 `DI-24`（下移点动）、`DI-25`（上移点动）、`DI-26`（两点示教记录，自动按数值大小区分底层 `Z_Bottom` 与顶层 `Z_Top`）和 `DI-27`（计算中层 `Z_Mid` 并自动移至中层待命）四键标定流程，与 `DI-23`（开始绘制 `"HNUST"`）职责分离。点动与坐标追踪不引入新的 `MC_MoveVelocity`、`MC_Halt` 或 `MC_ReadActualPosition` 功能块，而是复用 `Main` 中已验证的 `Pos3/Move3/Done3` 以微步连续定位（默认步长 `1.0`、间隔 `30ms`）配合软件同步追踪 `ZCurPos`（随 `Home` 置零与每次 Z 轴移动实时更新）。

## Considered Options

- **在 ST 中新增 `MC_MoveVelocity` + `MC_Halt` + 轴位置读取**：Micro850 PTO 标准指令库不含独立 `MC_ReadActualPosition`，且 `Main` 的 `acc/dec/jerk` 为局部变量无法跨 POU 复用；同时对 `Axis3` 跨 POU 混用多种运动功能块存在指令抢占与版本兼容性风险。
- **静态硬编码 `Z_UP`/`Z_DOWN` 常量**：每次更换笔长或纸面高度都需要人工测距并改代码重新下载，现场调试极不方便。

## Consequences

- 零改动 `Main` 与 `Action`，且不新增任何可能存在固件版本差异的运动控制功能块，保证一次编译通过。
- `DI-24`/`DI-25` 松手后会在当前微步（`1.0`）走完后立即平稳停住，既支持按住连续行走，也支持轻点逐毫米精调对刀。
- 标定记录完全依赖 `DI-19` 置零后的软件命令坐标 `ZCurPos`；若人工断电手摇丝杆，需重新按 `DI-19` 置零后再执行 `DI-24~27` 示教。
