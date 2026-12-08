# `Draw_HNUST` ST 程序接入与调试指南（CCW Micro850）

本指南说明如何在**不修改原有 `Main` 和 `Action`** 的前提下，将集成 **Z 轴四键示教标定（`DI-24~27`）+ `"HNUST"` 绘制（`DI-23`）** 的 [Draw_HNUST.st](../../plc/st/Draw_HNUST.st) 接入你的 Micro850 CCW 工程（权威全量局部变量表见 [Draw_HNUST_LocalVars.csv](../../plc/vars/Draw_HNUST_LocalVars.csv)，全量三 POU 调试参考见 [PLC_Complete_Reference.md](./PLC_Complete_Reference.md)）。

---

## 一、按键分工与完整操作流程

| 按键 | 对应全局变量 | 操作方式 | 功能说明 |
|---|---|---|---|
| **DI-19** | `_IO_EM_DI_19` | 长按 ≥ 1 秒 | 上电使能三轴并原地置零 `(0, 0, 0)`，同时清零 `ZCurPos` 与标定状态 |
| **DI-24** | `_IO_EM_DI_24` | **按住走、松手停** | Z 轴向**底层（纸面，负方向）**持续微步下移；轻点一次精调 `1.0` |
| **DI-25** | `_IO_EM_DI_25` | **按住走、松手停** | Z 轴向**顶层（上方，正方向）**持续微步上移；轻点一次精调 `1.0` |
| **DI-26** | `_IO_EM_DI_26` | 点按（上升沿） | 记录当前 Z 轴位置：连标两点后**自动识别较小值为底层 `Z_Bottom`、较大值为顶层 `Z_Top`**（先后顺序不限）；再按第 3 次自动开启新一轮标定 |
| **DI-27** | `_IO_EM_DI_27` | 点按（上升沿） | 确认标定生效：计算中层 `Z_Mid = (Z_Top + Z_Bottom) / 2`，自动将 Z 轴移至 **`Z_Mid` 中层待命** |
| **DI-23** | `_IO_EM_DI_23` | 点按（上升沿） | 启动 `"HNUST"` 绘制：自动以 **`Z_Mid` 为抬笔位、`Z_Bottom` 为落笔位** 完成 8 笔 25 节点绘制，结束后抬笔回 `(0, 0)` |
| **DI-21** | `_IO_EM_DI_21` | 点按/触发 | 急停：立即中止点动、归中或写字状态机，复位 `Move1~3` 并恢复 `speed1/2` |
| **DI-20** | `_IO_EM_DI_20` | 点按 | 故障复位（`MC_Reset`） |

### 推荐现场使用顺序
1. **上电置零**：按住 `DI-19` 超过 1 秒，待 `DO-18` 亮起。
2. **对准底层**：按住 `DI-24` 让笔尖向纸面移动，快贴纸时松手并轻点 `DI-24`/`DI-25` 逐毫米微调至刚好轻触纸面 → 按一下 **`DI-26`** 记录点 1。
3. **对准顶层**：按住 `DI-25` 将笔尖抬到理想最高安全位 → 再按一下 **`DI-26`** 记录点 2（此时 `Z_Bottom`、`Z_Top`、`Z_Mid` 已自动算出）。
4. **移至中层待命**：按一下 **`DI-27`** → Z 轴自动移动到中层 `Z_Mid` 停稳，`ZCalReady` 变为 `TRUE`。
5. **开始绘制 `"HNUST"`**：按一下 **`DI-23`** → Z 轴在中层（抬笔）与底层（落笔）间切换，完整绘出 `"HNUST"` 并抬笔回 `(0, 0)`。之后若不换笔，可直接再次按 `DI-23` 重复绘制，无需重新标定。

---

## 二、`Draw_HNUST`（`PROG3`）局部变量声明表

> 所有变量均为 Micro850 标准内置类型；`TIME` 类型初始值在 CCW 中可直接**留空**（代码每周期顶部会自动赋值）。

### A. 本次新增 Z 轴示教标定变量（在原有 42 个变量基础上只需补加以下 15 行！）

| 变量名 | 数据类型 | 维度 | 说明 |
|---|---|---|---|
| `Z_JOG_STEP` | `REAL` | — | 单次点动微步量（默认 `1.0`） |
| `T_JOG_GAP` | `TIME` | — | 点动步间间隔（默认 `T#30ms`），初始值留空 |
| `GapPT` | `TIME` | — | `TON_Gap` 统一设定时间，初始值留空 |
| `PrevHome` | `BOOL` | — | 全局 `Home` 上一周期状态（同步置零） |
| `PrevDI26` | `BOOL` | — | `_IO_EM_DI_26` 上一周期状态 |
| `PrevDI27` | `BOOL` | — | `_IO_EM_DI_27` 上一周期状态 |
| `CalRecRise` | `BOOL` | — | `_IO_EM_DI_26` 上升沿标志 |
| `CalGoRise` | `BOOL` | — | `_IO_EM_DI_27` 上升沿标志 |
| `ZCalCount` | `DINT` | — | 已记录标定点数（`0`=未标，`1`=已记1点，`2`=两点就绪） |
| `ZCalReady` | `BOOL` | — | 标定生效标志（按 `DI-27` 移至中层完成后置 `TRUE`） |
| `ZCurPos` | `REAL` | — | Z 轴当前追踪坐标（`Home` 时清零） |
| `Z_Cal1` | `REAL` | — | 第 1 次按 `DI-26` 记录的 Z 坐标 |
| `Z_Cal2` | `REAL` | — | 第 2 次按 `DI-26` 记录的 Z 坐标 |
| `Z_Bottom` | `REAL` | — | 标定底层位置（两点较小值，自动作为落笔位） |
| `Z_Top` | `REAL` | — | 标定顶层位置（两点较大值） |
| `Z_Mid` | `REAL` | — | 标定中层位置（`(Z_Top + Z_Bottom)/2`，自动作为抬笔位） |

*(注：共 16 行，其中 `Z_Bottom` / `Z_Top` / `Z_Mid` / `ZCalCount` / `ZCalReady` / `ZCurPos` 均可在 CCW 在线监视窗口实时查看标定数值！)*

### B. 原有基础变量（保留不动，共 42 行）

| 变量名 | 数据类型 | 维度 | 说明 |
|---|---|---|---|
| `State` | `DINT` | — | 主状态机步号（0=空闲，11~32=写字，40~42=归中，50~52=点动） |
| `Idx` | `DINT` | — | 当前执行的轨迹节点索引 |
| `TOTAL_NODES` | `DINT` | — | 轨迹表总节点数（25） |
| `PrevDI23` | `BOOL` | — | `_IO_EM_DI_23` 上一周期状态 |
| `StartRise` | `BOOL` | — | `_IO_EM_DI_23` 上升沿标志 |
| `CanStart` | `BOOL` | — | 轴空闲与安全许可标志 |
| `CurPen` | `BOOL` | — | 当前笔态（`FALSE`=抬笔，`TRUE`=落笔） |
| `SpeedSaved` | `BOOL` | — | 速度快照有效标志 |
| `SpeedModified` | `BOOL` | — | 斜线调速激活标志 |
| `OriginX` | `REAL` | — | 起始左上角 X（默认 `4.0`） |
| `OriginY` | `REAL` | — | 起始左上角 Y（默认 `20.0`） |
| `CharW` | `REAL` | — | 单字宽度（默认 `10.0`） |
| `CharH` | `REAL` | — | 单字高度（默认 `20.0`） |
| `CharGap` | `REAL` | — | 字间距（默认 `3.0`） |
| `Z_UP` | `REAL` | — | 抬笔位（标定后取 `Z_Mid`，未标定默认 `0.0`） |
| `Z_DOWN` | `REAL` | — | 落笔位（标定后取 `Z_Bottom`，未标定默认 `-20.0`） |
| `Pitch` | `REAL` | — | 单字步距 |
| `YTop` | `REAL` | — | 字母顶边 Y |
| `YMid` | `REAL` | — | 字母中线 Y |
| `YBot` | `REAL` | — | 字母底边 Y |
| `X0` | `REAL` | — | 当前字母左边 X |
| `X1` | `REAL` | — | 当前字母右边 X |
| `XMid` | `REAL` | — | 当前字母中线 X |
| `SavedSpeed1` | `REAL` | — | 启动时快照保存的 `speed1` |
| `SavedSpeed2` | `REAL` | — | 启动时快照保存的 `speed2` |
| `dx` | `REAL` | — | 斜线段 X 方向位移绝对值 |
| `dy` | `REAL` | — | 斜线段 Y 方向位移绝对值 |
| `SegLenSq` | `REAL` | — | 斜线段长度平方 |
| `SegLen` | `REAL` | — | 斜线段长度 |
| `BaseSpd` | `REAL` | — | 斜线段合成基准速度 |
| `T_XY_SETTLE` | `TIME` | — | XY 到位稳态延时（留空） |
| `T_Z_SETTLE` | `TIME` | — | Z 轴到位稳态延时（留空） |
| `T_STEP_GAP` | `TIME` | — | 步间触发释放间隔（留空） |
| `WaitIn` | `BOOL` | — | `TON_Wait` 统一输入使能 |
| `WaitPT` | `TIME` | — | `TON_Wait` 统一设定时间（留空） |
| `GapIn` | `BOOL` | — | `TON_Gap` 统一输入使能 |
| `TON_Wait` | `TON` | — | 到位稳态定时器 |
| `TON_Gap` | `TON` | — | 步间释放定时器 |
| `PtX` | `REAL` | `[1..25]` | 轨迹表：目标 X 坐标数组 |
| `PtY` | `REAL` | `[1..25]` | 轨迹表：目标 Y 坐标数组 |
| `PtPen` | `BOOL` | `[1..25]` | 轨迹表：落笔标记数组 |
| `PtDiag` | `BOOL` | `[1..25]` | 轨迹表：斜线调速标记数组 |

> **全局变量提醒**（原工程自带，**不要**在局部变量中重复声明）：
> `_IO_EM_DI_21`、`_IO_EM_DI_22`、`_IO_EM_DI_23`、`_IO_EM_DI_24`、`_IO_EM_DI_25`、`_IO_EM_DI_26`、`_IO_EM_DI_27`、`Home`、`Start`、`Next`、`Stop`、`Status1~3`、`Pos1~3`、`Move1~3`、`Done1~3`、`speed1`、`speed2`。

---

## 三、在线调试与验收要点

1. **验证点动方向**：长按 `DI-19` 1 秒后，轻点 `DI-24` 看 Z 轴是否向下移动 `1.0` 且 `ZCurPos` 变为 `-1.0`；轻点 `DI-25` 看是否向上移动 `1.0` 且 `ZCurPos` 回到 `0.0`。（若方向仍相反，把代码里 `DI-24` 的 `- Z_JOG_STEP` 与 `DI-25` 的 `+ Z_JOG_STEP` 对调即可。）
2. **验证自动识别高低**：分别在底层和顶层各按一次 `DI-26`，在 CCW 在线监控确认 `ZCalCount = 2`、`Z_Bottom < Z_Top`、`Z_Mid = (Z_Top + Z_Bottom) / 2`。
3. **验证居中待命**：按一下 `DI-27`，Z 轴自动平滑移至 `Z_Mid` 后停稳，`ZCalReady` 变为 `TRUE`。
4. **验证绘制**：按一下 `DI-23`，确认每画一笔精准落到 `Z_Bottom`（不悬空、不戳笔），每笔结束精准抬回 `Z_Mid`，最后抬笔归位至 `(0, 0)`。
