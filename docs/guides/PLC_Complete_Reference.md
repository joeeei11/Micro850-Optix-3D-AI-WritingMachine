# Micro850 三轴自动写字机 — 全量 PLC 代码与调试参考手册

> 本手册将当前工程中全部 3 个 PLC 程序单元（既有梯形图 **`Main`**、既有梯形图 **`Action`**、新增结构化文本 **`Draw_HNUST` / `PROG3`**）的完整逻辑、逐梯级对照、坐标点位、源码及全部全局/局部变量整合于一处，供现场调试、二次修改、FactoryTalk Optix 联调及课程设计报告直接查证。

---

## 一、系统架构与硬件资源总览

### 1.1 控制器与机械参数
* **PLC 型号**：Rockwell Automation（Allen-Bradley）**Micro850**（CCW 编程环境）
* **执行机构**：三轴 PTO 步进运动平台，T 型丝杆导程 **`4 mm`**
* **书写坐标系（实机验证）**：
  * `Axis1`（轴 0 / X 轴）：`+` 向右（靠近电机），`-` 向左
  * `Axis2`（轴 1 / Y 轴）：`+` 向下/向前（靠近电机），`-` 向上/向后
  * `Axis3`（轴 2 / Z 轴）：`+` 向上（往顶层），`-` 向下（往底层纸面）
  * 原点 `(0, 0, 0)`：由 `DI-19` 长按 1 秒触发 `MC_Home`（`HomingMode = 4 / MC_HOME_DIRECT`）原地直接置零

### 1.2 三 POU 两层解耦架构

```mermaid
flowchart TB
    IO["外部硬件 I/O (DI-19~27 / DO-18)"] --> Action
    IO --> DrawHNUST
    Optix["FactoryTalk Optix (EtherNet/IP CIP)"] <--> GlobalBus

    subgraph Upper["上层：双工艺逻辑层 (互锁零冲突)"]
        Action["Action (LD · 41梯级)<br/>公共上电/回零/复位/急停 + 原'中'字流程"]
        DrawHNUST["Draw_HNUST / PROG3 (ST)<br/>Z轴四键示教标定 + 'HNUST'表驱动引擎 + Optix映射"]
    end

    GlobalBus[("Micro850 全局变量总线<br/>Pos1~3 / Move1~3 / Done1~3 / speed1~2 / Status1~3 / HMI_*")]

    Action <--> GlobalBus
    DrawHNUST <--> GlobalBus
    GlobalBus <--> Main["Main (LD · 9梯级)<br/>MC_Power / MC_Reset / MC_Home / MC_Stop / MC_MoveRelative / MC_MoveAbsolute"]
    Main --> Axes["三轴执行机构 (Axis1=X, Axis2=Y, Axis3=Z)"]
```

### 1.3 物理硬件 I/O 分配总表

| 物理地址 | 方向 | 所属处理 POU | 功能定义 | Optix 软并控变量 |
|---|---|---|---|---|
| `_IO_EM_DI_19` | DI | `Action` R1 | **启动/上电/置零**：长按 ≥ 1s 依次完成通电(`0ms`) → 三轴使能(`500ms`) → 原地置零(`1s`) | 只读监视（实体按钮控制） |
| `_IO_EM_DI_20` | DI | `Action` R2 | **故障复位**：触发三轴 `MC_Reset` | 只读监视（实体按钮控制） |
| `_IO_EM_DI_21` | DI | `Action` R3 / `Draw_HNUST` | **急停/停止**：触发三轴 `MC_Stop` 并强制中止 `Draw_HNUST`、恢复原速 | `HMI_Stop`（可软中止 `Draw_HNUST`） |
| `_IO_EM_DI_22` | DI | `Action` R4 | **绘制“中”字**：进入 `Action` 状态机 `Step := 1` | `Start.0`（原 `Action` 已内置并联） |
| `_IO_EM_DI_23` | DI | `Draw_HNUST` | **绘制 `"HNUST"`**：上升沿触发 8 笔 25 节点自动绘制并归位 | `HMI_StartHNUST`（`OR` 并联） |
| `_IO_EM_DI_24` | DI | `Draw_HNUST` | **Z 轴下移点动**：按住持续向底层（`-Z`）微步移动，松手即停 | `HMI_JogZDown`（`OR` 并联） |
| `_IO_EM_DI_25` | DI | `Draw_HNUST` | **Z 轴上移点动**：按住持续向顶层（`+Z`）微步移动，松手即停 | `HMI_JogZUp`（`OR` 并联） |
| `_IO_EM_DI_26` | DI | `Draw_HNUST` | **示教记录位置**：点按两次自动识别较小值=`Z_Bottom`、较大值=`Z_Top` | `HMI_CalRecord`（`OR` 并联） |
| `_IO_EM_DI_27` | DI | `Draw_HNUST` | **确认标定归中**：计算 `Z_Mid` 并自动移至中层待命，激活 `ZCalReady` | `HMI_CalGoMid`（`OR` 并联） |
| `_IO_EM_DO_18` | DO | `Main` R8~9 | **就绪指示输出**：`Status1 AND D1` 置位，两者均断开时复位 | 只读监视（顶部就绪胶囊） |

---

## 二、POU 1：`Main`（原有梯形图 LD — 底层运动驱动层）

> 原始备份见 [main.docx](../../legacy/main.docx)（严格保持零修改）。共 9 个梯级、51 个局部变量。

### 2.1 逐梯级逻辑对照表

| 梯级 | 使能条件 (`EN`) | 调用功能块 | 关键输入参数 | 关键输出参数 | 功能说明 |
|---|---|---|---|---|---|
| **R1** | `power` | `MC_Power_1~3` | `AxisIn=Axis1~3(0/1/2)`、`Enable=power_en`、`Enable_Positive=FWD(True)`、`Enable_Negative=REV(True)` | `Status -> Status1~3` | 三轴驱动器上电使能 |
| **R2** | `Status1 AND Status2 AND Status3` | `MC_Reset_1~3` | `AxisIn=Axis1~3`、`Execute=Reset` | `Done/Error/ErrorID` | 三轴故障复位 *(注：若某轴故障导致 `Status` 断开可能影响复位，属原工程既有写法)* |
| **R3** | `Status1 AND Status2 AND Status3` | `MC_Home_1~3` | `AxisIn=Axis1~3`、`Execute=Home`、`Position=0.0`、`HomingMode=4` | `MC_Home_1.Done -> D1` | 三轴原地直接置零（`MC_HOME_DIRECT`，电机不动，仅置当前坐标为 `0.0`） |
| **R4** | `Status1 AND Status2 AND Status3` | `MC_Stop_1~3` | `AxisIn=Axis1~3`、`Execute=Stop` | `Done/Busy/Error` | 三轴受控急停 |
| **R5** | `Status1` | `MC_MoveRelative_1`<br>`MC_MoveAbsolute_2` | 相对：`A1 / dis1 / speed1 / acc / dec / jerk`<br>绝对：`Move1 / Pos1 / speed1 / acc / dec / jerk` | 绝对 `Done -> Done1` | **Axis1 (X 轴)** 手动相对微调 + 自动绝对定位 |
| **R6** | `Status2` | `MC_MoveRelative_2`<br>`MC_MoveAbsolute_3` | 相对：`A2 / dis2 / speed2 / acc / dec / jerk`<br>绝对：`Move2 / Pos2 / speed2 / acc / dec / jerk` | 绝对 `Done -> Done2` | **Axis2 (Y 轴)** 手动相对微调 + 自动绝对定位 |
| **R7** | `Status3` | `MC_MoveRelative_3`<br>`MC_MoveAbsolute_1` | 相对：`A3 / dis3 / speed3 / acc / dec / jerk`<br>绝对：`Move3 / Pos3 / speed3 / acc / dec / jerk` | 绝对 `Done -> Done3` | **Axis3 (Z 轴)** 手动相对微调 + 自动绝对定位 |
| **R8** | `Status1 AND D1` | `(S) _IO_EM_DO_18` | — | 置位 `DO-18` | 轴 1 使能且回零完成后点亮就绪输出 |
| **R9** | `(NOT Status1) AND (NOT D1)` | `(R) _IO_EM_DO_18` | — | 复位 `DO-18` | 使能与回零标志均断开时熄灭就绪输出 |

### 2.2 `Main` 关键局部与全局变量边界提醒
* **`Main` 局部变量（不能在 `Draw_HNUST` 中直接引用！）**：`acc`、`dec`、`jerk`、`FWD`、`REV`、`D1`、`MC_Power_1~3`、`MC_Reset_1~3`、`MC_Home_1~3`、`MC_Stop_1~3`、`MC_MoveRelative_1~3`、`MC_MoveAbsolute_1~3`（以及历史调试残留未用变量 `A~F`、`A0/A4~A6`、`dis1_1~dis3_2`、`AA~DD`）。
* **`Main` 消费的全局变量（`Draw_HNUST` 和 Optix 可直接读写）**：`Axis1~3`、`power`、`power_en`、`Home`、`Reset`、`Stop`、`Status1~3`、`Pos1~3`、`Move1~3`、`Done1~3`、`speed1~3`、`A1~3`、`dis1~3`。

---

## 三、POU 2：`Action`（原有梯形图 LD — 公共控制与“中”字作业）

> 原始备份见 [ac.docx](../../legacy/ac.docx)（严格保持零修改）。共 41 个梯级、123 个局部变量（含 `Step: DINT`、`TON_1~TON_39`、`cos1~cos99` 及系统临时变量 `__MO_*`）。

### 3.1 公共控制梯级（R1 ~ R4 & R41）
* **R1（分级上电与回零）**：`_IO_EM_DI_19` → 立即驱动 `power`；并联 `TON_1 (500ms)` → `power_en`；并联 `TON_2 (1s)` → `Home`。
* **R2（故障复位）**：`_IO_EM_DI_20` → `Reset`。
* **R3（停止）**：`_IO_EM_DI_21` → `Stop`。
* **R4（“中”字启动入口）**：`_IO_EM_DI_22 OR Start.0` → `MOV 1 -> Step`。
* **R41（结束清理与互斥释放）**：`Next.0` 经 `TON_39 (t#2s)` **或** `Start.1` 触发 → 并联复位 `(R) Next.0`、`Move1`、`Move2`、`Move3`。
  * *重要联动约束*：`Action` 结束后的 `2s` 内 `Next.0 = TRUE`，因此 `Draw_HNUST` 的 `CanStart` 专门加入 `AND (NOT Next.0)` 防止 `TON_39` 误杀新启动的作业！

### 3.2 “中”字 4 笔画状态机完整轨迹（R5 ~ R40）

实测全局点位表 `Point0 ~ Point6`：
* `Point0 = (0, 0)`、`Point1 = (0, 20)`、`Point2 = (0, 40)`、`Point3 = (40, 20)`、`Point4 = (40, 40)`、`Point5 = (20, 0)`、`Point6 = (20, 80)`

| 梯级 | `Step` | 动作轴 | 目标值 | 物理动作（“中”字笔顺） | 到位稳态延时 | 步间延时 | 下一 `Step` |
|---|---|---|---|---|---|---|---|
| R5–R6 | `1` | XY | `Point1 (0, 20)` | 空移至第 1 笔起点（“口”左上） | `400ms` (`TON_3`) | `400ms` (`TON_4`) | `21` |
| R7–R8 | `21` | Z | `Pos3 = 20.0` | 落笔 | `1500ms` (`TON_24`) | `400ms` (`TON_23`) | `2` |
| R9–R10 | `2` | XY | `Point2 (0, 40)` | **第 1 笔**：画左竖 | `400ms` (`TON_5`) | `400ms` (`TON_6`) | `31` |
| R11–R12 | `31` | Z | `Pos3 = 0.0` | 抬笔 | `1500ms` (`TON_25`) | `400ms` (`TON_26`) | `3` |
| R13–R14 | `3` | XY | `Point1 (0, 20)` | 空移回“口”左上 | `400ms` (`TON_7`) | `400ms` (`TON_8`) | `41` |
| R15–R16 | `41` | Z | `Pos3 = 20.0` | 落笔 | `1500ms` (`TON_27`) | `400ms` (`TON_28`) | `4` |
| R17–R18 | `4` | XY | `Point3 (40, 20)` | **第 2 笔上段**：画顶横（不抬笔） | `400ms` (`TON_9`) | `400ms` (`TON_10`) | `5` |
| R19–R20 | `5` | XY | `Point4 (40, 40)` | **第 2 笔折段**：连笔画右竖 | `400ms` (`TON_11`) | `400ms` (`TON_12`) | `61` |
| R21–R22 | `61` | Z | `Pos3 = 0.0` | 抬笔 | `1500ms` (`TON_29`) | `400ms` (`TON_30`) | `6` |
| R23–R24 | `6` | XY | `Point2 (0, 40)` | 空移至“口”左下 | `400ms` (`TON_13`) | `400ms` (`TON_14`) | `71` |
| R25–R26 | `71` | Z | `Pos3 = 20.0` | 落笔 | `1500ms` (`TON_31`) | `400ms` (`TON_32`) | `7` |
| R27–R28 | `7` | XY | `Point4 (40, 40)` | **第 3 笔**：画底横闭合“口” | `400ms` (`TON_15`) | `400ms` (`TON_16`) | `81` |
| R29–R30 | `81` | Z | `Pos3 = 0.0` | 抬笔 | `1500ms` (`TON_33`) | `400ms` (`TON_34`) | `8` |
| R31–R32 | `8` | XY | `Point5 (20, 0)` | 空移至长竖顶点 | `400ms` (`TON_17`) | `400ms` (`TON_18`) | `91` |
| R33–R34 | `91` | Z | `Pos3 = 20.0` | 落笔 | `1500ms` (`TON_35`) | `400ms` (`TON_36`) | `9` |
| R35–R36 | `9` | XY | `Point6 (20, 80)` | **第 4 笔**：画贯穿中竖 | `400ms` (`TON_19`) | `800ms` (`TON_20`) | `99` |
| R37–R38 | `99` | Z | `Pos3 = 0.0` | 抬笔 | `1500ms` (`TON_37`) | `400ms` (`TON_38`) | `10` |
| R39–R40 | `10` | XY | `Point0 (0, 0)` | 空移归位至原点 | `400ms` (`TON_21`) | `400ms` (`TON_22`) | `0` + `(S) Next.0` |

---

## 四、POU 3：`Draw_HNUST` / `PROG3`（新增结构化文本 ST — `"HNUST"` + Z 轴示教 + Optix 联调）

> 源文件位于 [Draw_HNUST.st](../../plc/st/Draw_HNUST.st)；权威局部变量清单（59 项）见 [Draw_HNUST_LocalVars.csv](../../plc/vars/Draw_HNUST_LocalVars.csv)；Optix 全局变量清单（29 项）见 [Optix_GlobalVars.csv](../../plc/vars/Optix_GlobalVars.csv)。

### 4.1 状态机步号速查表（`State` / `HMI_State`）

| `State` 范围 | 阶段名称 | 触发源 | 说明 |
|---|---|---|---|
| `0` | `IDLE` 空闲待命 | 默认 / 完成 / 急停退出 | 监听 `DI-24/25` 点动、`DI-26` 记录、`DI-27` 归中、`DI-23` 开画（均支持 `HMI_*` 并联） |
| `11 ~ 12` | 启动安全抬笔 | `DI-23 / HMI_StartHNUST` | 启动时先将 Z 轴移至 `Z_UP` 并稳态释放，避免启动前笔尖刮纸 |
| `20 ~ 22` | 笔态切换 (`CHECK_PEN`) | 节点循环 | 对比 `PtPen[Idx]` 与 `CurPen`：相同则跳过 Z 轴直接连笔；不同则执行 `Z_DOWN / Z_UP` 切换 |
| `30 ~ 32` | XY 定位与斜线同步 | 节点循环 | `PtDiag[Idx]=TRUE`（节点 9，字母 `N` 斜线）自动按 `|dx|:|dy|` 调速并在到位后恢复原速 |
| `40 ~ 42` | `DI-27` 标定归中 | `DI-27 / HMI_CalGoMid` | 将 Z 轴移动至中层 `Z_Mid`，到位后置位 `ZCalReady := TRUE` 返回 `State = 0` |
| `50 ~ 52` | `DI-24/25` 微步点动 | `DI-24/25` 或 `HMI_JogZ*` | 每步移动 `±Z_JOG_STEP (1.0)`、步间 `30ms`，松手或同时按两键立刻回 `State = 0` |

### 4.2 完整最新 ST 源码（可直接复制进 CCW `PROG3`）

```iecst
(* ============================================================================
   POU 名称: Draw_HNUST (罗克韦尔 Micro850 CCW 结构化文本 ST 程序 - Optix 联调版)
   功能说明:
     1. 软硬双控 (物理端子与 FactoryTalk Optix CIP 全局变量 OR 并联):
        - DI-24 / HMI_JogZDown   : Z 轴向底层(纸面, 负方向)按住走/松手停
        - DI-25 / HMI_JogZUp     : Z 轴向顶层(上方, 正方向)按住走/松手停
        - DI-26 / HMI_CalRecord  : 两点示教记录，自动按大小区分 Z_Bottom / Z_Top
        - DI-27 / HMI_CalGoMid   : 计算中层 Z_Mid 并自动移至中层待命
        - DI-23 / HMI_StartHNUST : 触发 "HNUST" 8 笔 25 节点自动绘制并归位
        - DI-21 / Stop / HMI_Stop: 最高优先级中止保护与原速恢复
     2. 支持 Optix 在线调参 (仅首次扫描赋默认值，带安全上下限钳位)。
     3. 实时镜像全部状态、进度与标定坐标至全局 HMI_* 变量供 Optix 监视。
     4. 遵循 CCW (ISaGRAF) 规范: 同一 TON 实例全程序仅在末尾单点调用一次。
   ============================================================================ *)

(* ==================== 1. 首次扫描赋默认参数（允许 Optix 在线修改） ==================== *)
IF NOT ParamInited THEN
    IF HMI_OriginX  <= 0.0 THEN HMI_OriginX  := 4.0;  END_IF;
    IF HMI_OriginY  <= 0.0 THEN HMI_OriginY  := 20.0; END_IF;
    IF HMI_CharW    <= 0.0 THEN HMI_CharW    := 10.0; END_IF;
    IF HMI_CharH    <= 0.0 THEN HMI_CharH    := 20.0; END_IF;
    IF HMI_CharGap  <= 0.0 THEN HMI_CharGap  := 3.0;  END_IF;
    IF HMI_ZJogStep <= 0.0 THEN HMI_ZJogStep := 1.0;  END_IF;
    IF HMI_T_XY_ms  <= 0   THEN HMI_T_XY_ms  := 400;  END_IF;
    IF HMI_T_Z_ms   <= 0   THEN HMI_T_Z_ms   := 1500; END_IF;
    IF HMI_T_Gap_ms <= 0   THEN HMI_T_Gap_ms := 400;  END_IF;
    ParamInited := TRUE;
END_IF;

(* 从 Optix 全局参数读取并执行安全限幅保护 *)
OriginX := HMI_OriginX;
IF OriginX < 0.0  THEN OriginX := 0.0;  END_IF;
IF OriginX > 50.0 THEN OriginX := 50.0; END_IF;

OriginY := HMI_OriginY;
IF OriginY < 0.0  THEN OriginY := 0.0;  END_IF;
IF OriginY > 60.0 THEN OriginY := 60.0; END_IF;

CharW := HMI_CharW;
IF CharW < 4.0  THEN CharW := 4.0;  END_IF;
IF CharW > 20.0 THEN CharW := 20.0; END_IF;

CharH := HMI_CharH;
IF CharH < 8.0  THEN CharH := 8.0;  END_IF;
IF CharH > 40.0 THEN CharH := 40.0; END_IF;

CharGap := HMI_CharGap;
IF CharGap < 1.0  THEN CharGap := 1.0;  END_IF;
IF CharGap > 10.0 THEN CharGap := 10.0; END_IF;

Z_JOG_STEP := HMI_ZJogStep;
IF Z_JOG_STEP < 0.2 THEN Z_JOG_STEP := 0.2; END_IF;
IF Z_JOG_STEP > 5.0 THEN Z_JOG_STEP := 5.0; END_IF;

IF HMI_T_XY_ms  < 50   THEN HMI_T_XY_ms  := 50;   END_IF;
IF HMI_T_XY_ms  > 3000 THEN HMI_T_XY_ms  := 3000; END_IF;
IF HMI_T_Z_ms   < 100  THEN HMI_T_Z_ms   := 100;  END_IF;
IF HMI_T_Z_ms   > 5000 THEN HMI_T_Z_ms   := 5000; END_IF;
IF HMI_T_Gap_ms < 50   THEN HMI_T_Gap_ms := 50;   END_IF;
IF HMI_T_Gap_ms > 2000 THEN HMI_T_Gap_ms := 2000; END_IF;

T_XY_SETTLE := ANY_TO_TIME(HMI_T_XY_ms);
T_Z_SETTLE  := ANY_TO_TIME(HMI_T_Z_ms);
T_STEP_GAP  := ANY_TO_TIME(HMI_T_Gap_ms);
T_JOG_GAP   := T#30ms;
TOTAL_NODES := 25;

(* 抬/落笔位绑定: 完成 DI-27/HMI_CalGoMid 标定后自动使用 Z_Mid/Z_Bottom *)
IF ZCalReady THEN
    Z_UP   := Z_Mid;
    Z_DOWN := Z_Bottom;
ELSE
    Z_UP   := 0.0;
    Z_DOWN := -20.0;
END_IF;

(* 定时器默认输入复位（仅由需要计时的状态显式置 TRUE） *)
WaitIn := FALSE;
WaitPT := T_XY_SETTLE;
GapIn  := FALSE;
GapPT  := T_STEP_GAP;

(* ==================== 2. 软硬双控上升沿检测与 Home 置零同步 ==================== *)
StartRise  := (_IO_EM_DI_23 OR HMI_StartHNUST) AND (NOT PrevDI23);
PrevDI23   := (_IO_EM_DI_23 OR HMI_StartHNUST);

CalRecRise := (_IO_EM_DI_26 OR HMI_CalRecord) AND (NOT PrevDI26);
PrevDI26   := (_IO_EM_DI_26 OR HMI_CalRecord);

CalGoRise  := (_IO_EM_DI_27 OR HMI_CalGoMid) AND (NOT PrevDI27);
PrevDI27   := (_IO_EM_DI_27 OR HMI_CalGoMid);

(* 监控全局 Home (DI-19 长按 1s 触发): 重新置零时同步清零追踪坐标与标定态 *)
IF Home AND (NOT PrevHome) THEN
    ZCurPos   := 0.0;
    ZCalCount := 0;
    ZCalReady := FALSE;
END_IF;
PrevHome := Home;

(* ==================== 3. 最高优先级安全中止保护 ==================== *)
(* 仅在 Draw_HNUST 运行期(写字/归中/点动)生效，空闲态绝不干扰原有 Action 流程 *)
IF (State <> 0) AND (Stop OR _IO_EM_DI_21 OR HMI_Stop OR (NOT (Status1 AND Status2 AND Status3))) THEN
    Move1 := FALSE;
    Move2 := FALSE;
    Move3 := FALSE;
    IF SpeedSaved AND SpeedModified THEN
        speed1 := SavedSpeed1;
        speed2 := SavedSpeed2;
    END_IF;
    SpeedModified := FALSE;
    SpeedSaved    := FALSE;
    WaitIn        := FALSE;
    GapIn         := FALSE;
    State         := 0;
END_IF;

(* ==================== 4. 轴空闲与安全许可检测 ==================== *)
CanStart := Status1 AND Status2 AND Status3
            AND (NOT Stop)
            AND (NOT _IO_EM_DI_21)
            AND (NOT HMI_Stop)
            AND (NOT _IO_EM_DI_22)
            AND (NOT Start.0)
            AND (NOT Next.0)
            AND (NOT Move1)
            AND (NOT Move2)
            AND (NOT Move3);

(* ==================== 5. 主状态机 ==================== *)
CASE State OF

    0:
        IF CanStart AND (((_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)))
                      OR ((_IO_EM_DI_25 OR HMI_JogZUp)   AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)))) THEN
            State := 50;

        ELSIF CanStart AND CalRecRise THEN
            IF (ZCalCount = 0) OR (ZCalCount >= 2) THEN
                Z_Cal1    := ZCurPos;
                ZCalCount := 1;
                ZCalReady := FALSE;
            ELSE
                Z_Cal2    := ZCurPos;
                ZCalCount := 2;
                IF Z_Cal1 <= Z_Cal2 THEN
                    Z_Bottom := Z_Cal1;
                    Z_Top    := Z_Cal2;
                ELSE
                    Z_Bottom := Z_Cal2;
                    Z_Top    := Z_Cal1;
                END_IF;
                Z_Mid     := (Z_Top + Z_Bottom) * 0.5;
                ZCalReady := FALSE;
            END_IF;

        ELSIF CanStart AND CalGoRise AND (ZCalCount >= 2) THEN
            Z_Mid     := (Z_Top + Z_Bottom) * 0.5;
            ZCalReady := FALSE;
            State     := 40;

        ELSIF CanStart AND StartRise THEN
            SavedSpeed1   := speed1;
            SavedSpeed2   := speed2;
            SpeedSaved    := TRUE;
            SpeedModified := FALSE;

            Pitch := CharW + CharGap;
            YTop  := OriginY;
            YMid  := OriginY + CharH * 0.5;
            YBot  := OriginY + CharH;

            (* --- 字母 H (3 笔) --- *)
            X0 := OriginX;
            X1 := X0 + CharW;
            PtX[1] := X0;  PtY[1] := YTop; PtPen[1] := FALSE; PtDiag[1] := FALSE;
            PtX[2] := X0;  PtY[2] := YBot; PtPen[2] := TRUE;  PtDiag[2] := FALSE;
            PtX[3] := X0;  PtY[3] := YMid; PtPen[3] := FALSE; PtDiag[3] := FALSE;
            PtX[4] := X1;  PtY[4] := YMid; PtPen[4] := TRUE;  PtDiag[4] := FALSE;
            PtX[5] := X1;  PtY[5] := YTop; PtPen[5] := FALSE; PtDiag[5] := FALSE;
            PtX[6] := X1;  PtY[6] := YBot; PtPen[6] := TRUE;  PtDiag[6] := FALSE;

            (* --- 字母 N (1 笔连写，节点 9 为对角斜线) --- *)
            X0 := OriginX + Pitch;
            X1 := X0 + CharW;
            PtX[7]  := X0; PtY[7]  := YBot; PtPen[7]  := FALSE; PtDiag[7]  := FALSE;
            PtX[8]  := X0; PtY[8]  := YTop; PtPen[8]  := TRUE;  PtDiag[8]  := FALSE;
            PtX[9]  := X1; PtY[9]  := YBot; PtPen[9]  := TRUE;  PtDiag[9]  := TRUE;
            PtX[10] := X1; PtY[10] := YTop; PtPen[10] := TRUE;  PtDiag[10] := FALSE;

            (* --- 字母 U (1 笔连写) --- *)
            X0 := OriginX + 2.0 * Pitch;
            X1 := X0 + CharW;
            PtX[11] := X0; PtY[11] := YTop; PtPen[11] := FALSE; PtDiag[11] := FALSE;
            PtX[12] := X0; PtY[12] := YBot; PtPen[12] := TRUE;  PtDiag[12] := FALSE;
            PtX[13] := X1; PtY[13] := YBot; PtPen[13] := TRUE;  PtDiag[13] := FALSE;
            PtX[14] := X1; PtY[14] := YTop; PtPen[14] := TRUE;  PtDiag[14] := FALSE;

            (* --- 字母 S (1 笔连写) --- *)
            X0 := OriginX + 3.0 * Pitch;
            X1 := X0 + CharW;
            PtX[15] := X1; PtY[15] := YTop; PtPen[15] := FALSE; PtDiag[15] := FALSE;
            PtX[16] := X0; PtY[16] := YTop; PtPen[16] := TRUE;  PtDiag[16] := FALSE;
            PtX[17] := X0; PtY[17] := YMid; PtPen[17] := TRUE;  PtDiag[17] := FALSE;
            PtX[18] := X1; PtY[18] := YMid; PtPen[18] := TRUE;  PtDiag[18] := FALSE;
            PtX[19] := X1; PtY[19] := YBot; PtPen[19] := TRUE;  PtDiag[19] := FALSE;
            PtX[20] := X0; PtY[20] := YBot; PtPen[20] := TRUE;  PtDiag[20] := FALSE;

            (* --- 字母 T (2 笔) --- *)
            X0   := OriginX + 4.0 * Pitch;
            X1   := X0 + CharW;
            XMid := X0 + CharW * 0.5;
            PtX[21] := X0;   PtY[21] := YTop; PtPen[21] := FALSE; PtDiag[21] := FALSE;
            PtX[22] := X1;   PtY[22] := YTop; PtPen[22] := TRUE;  PtDiag[22] := FALSE;
            PtX[23] := XMid; PtY[23] := YTop; PtPen[23] := FALSE; PtDiag[23] := FALSE;
            PtX[24] := XMid; PtY[24] := YBot; PtPen[24] := TRUE;  PtDiag[24] := FALSE;

            (* --- 归位节点 --- *)
            PtX[25] := 0.0;  PtY[25] := 0.0;  PtPen[25] := FALSE; PtDiag[25] := FALSE;

            Idx     := 1;
            CurPen  := FALSE;
            Pos3    := Z_UP;
            ZCurPos := Z_UP;
            Move3   := TRUE;
            State   := 11;
        END_IF;

    11:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := FALSE;
            WaitIn := FALSE;
            State  := 12;
        END_IF;

    12:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            State := 20;
        END_IF;

    20:
        IF Idx > TOTAL_NODES THEN
            Move1 := FALSE;
            Move2 := FALSE;
            Move3 := FALSE;
            IF SpeedSaved AND SpeedModified THEN
                speed1 := SavedSpeed1;
                speed2 := SavedSpeed2;
            END_IF;
            SpeedModified := FALSE;
            SpeedSaved    := FALSE;
            State         := 0;
        ELSIF (PtPen[Idx] AND (NOT CurPen)) OR ((NOT PtPen[Idx]) AND CurPen) THEN
            IF PtPen[Idx] THEN
                Pos3 := Z_DOWN;
            ELSE
                Pos3 := Z_UP;
            END_IF;
            ZCurPos := Pos3;
            Move3   := TRUE;
            State   := 21;
        ELSE
            State := 30;
        END_IF;

    21:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := PtPen[Idx];
            WaitIn := FALSE;
            State  := 22;
        END_IF;

    22:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            State := 30;
        END_IF;

    30:
        IF PtDiag[Idx] AND (Idx > 1) THEN
            IF PtX[Idx] >= PtX[Idx - 1] THEN
                dx := PtX[Idx] - PtX[Idx - 1];
            ELSE
                dx := PtX[Idx - 1] - PtX[Idx];
            END_IF;

            IF PtY[Idx] >= PtY[Idx - 1] THEN
                dy := PtY[Idx] - PtY[Idx - 1];
            ELSE
                dy := PtY[Idx - 1] - PtY[Idx];
            END_IF;

            SegLenSq := dx * dx + dy * dy;
            IF SegLenSq > 0.0001 THEN
                SegLen := SQRT(SegLenSq);
                IF SavedSpeed1 < SavedSpeed2 THEN
                    BaseSpd := SavedSpeed1;
                ELSE
                    BaseSpd := SavedSpeed2;
                END_IF;
                IF BaseSpd <= 0.0 THEN
                    BaseSpd := 10.0;
                END_IF;

                IF dx > 0.001 THEN
                    speed1 := BaseSpd * (dx / SegLen);
                ELSE
                    speed1 := SavedSpeed1;
                END_IF;
                IF dy > 0.001 THEN
                    speed2 := BaseSpd * (dy / SegLen);
                ELSE
                    speed2 := SavedSpeed2;
                END_IF;
                SpeedModified := TRUE;
            END_IF;
        END_IF;

        Pos1  := PtX[Idx];
        Pos2  := PtY[Idx];
        Move1 := TRUE;
        Move2 := TRUE;
        State := 31;

    31:
        Move1  := TRUE;
        Move2  := TRUE;
        WaitIn := Done1 AND Done2;
        WaitPT := T_XY_SETTLE;
        IF TON_Wait.Q THEN
            Move1 := FALSE;
            Move2 := FALSE;
            IF SpeedModified THEN
                speed1        := SavedSpeed1;
                speed2        := SavedSpeed2;
                SpeedModified := FALSE;
            END_IF;
            WaitIn := FALSE;
            State  := 32;
        END_IF;

    32:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            Idx   := Idx + 1;
            State := 20;
        END_IF;

    40:
        Pos3    := Z_Mid;
        ZCurPos := Z_Mid;
        Move3   := TRUE;
        State   := 41;

    41:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := FALSE;
            WaitIn := FALSE;
            State  := 42;
        END_IF;

    42:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn     := FALSE;
            ZCalReady := TRUE;
            State     := 0;
        END_IF;

    50:
        IF (_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)) THEN
            ZCurPos := ZCurPos - Z_JOG_STEP;
            Pos3    := ZCurPos;
            Move3   := TRUE;
            State   := 51;
        ELSIF (_IO_EM_DI_25 OR HMI_JogZUp) AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)) THEN
            ZCurPos := ZCurPos + Z_JOG_STEP;
            Pos3    := ZCurPos;
            Move3   := TRUE;
            State   := 51;
        ELSE
            Move3   := FALSE;
            State   := 0;
        END_IF;

    51:
        Move3 := TRUE;
        IF Done3 THEN
            Move3 := FALSE;
            State := 52;
        END_IF;

    52:
        GapIn := TRUE;
        GapPT := T_JOG_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            IF ((_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)))
            OR ((_IO_EM_DI_25 OR HMI_JogZUp)   AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown))) THEN
                State := 50;
            ELSE
                State := 0;
            END_IF;
        END_IF;

    ELSE
        Move1 := FALSE;
        Move2 := FALSE;
        Move3 := FALSE;
        State := 0;

END_CASE;

(* ==================== 6. 定时器统一单点调用 ==================== *)
TON_Wait(IN := WaitIn, PT := WaitPT);
TON_Gap(IN := GapIn, PT := GapPT);

(* ==================== 7. 实时镜像状态与计算结果至 Optix 全局变量 ==================== *)
HMI_State       := State;
HMI_Idx         := Idx;
IF State = 0 THEN
    HMI_Progress := 0;
ELSIF (State >= 11) AND (State <= 32) THEN
    HMI_Progress := ((Idx - 1) * 100) / TOTAL_NODES;
    IF HMI_Progress < 0   THEN HMI_Progress := 0;   END_IF;
    IF HMI_Progress > 100 THEN HMI_Progress := 100; END_IF;
END_IF;

HMI_CanStart    := CanStart;
HMI_CurPen      := CurPen;
HMI_DiagActive  := SpeedModified;
HMI_ZCalCount   := ZCalCount;
HMI_ZCalReady   := ZCalReady;
HMI_ZCurPos     := ZCurPos;
HMI_ZBottom     := Z_Bottom;
HMI_ZTop        := Z_Top;
HMI_ZMid        := Z_Mid;
HMI_FootprintX2 := OriginX + 5.0 * CharW + 4.0 * CharGap;
HMI_FootprintY2 := OriginY + CharH;
```

---

## 五、现场调试与修改速查清单

1. **CCW ST 编译红线**：
   * 同一个功能块实例（如 `TON_Wait`、`TON_Gap`）全程序只能保持一致参数，务必坚持**末尾单点调用**；
   * `TIME` 类型局部变量在 CCW 表格中**留空初始值**即可；
   * 浮点运算严格带小数点（`0.0`、`0.5`），严禁 `INT` 与 `REAL` 混算。
2. **改写字形或新增字母**：
   * 只需在 `State = 0` 的轨迹表区修改 `PtX / PtY / PtPen / PtDiag` 与 `TOTAL_NODES`（若超 25 点同步扩大 4 个数组维度 `[1..N]`）。
3. **联调排错 3 秒定位**：
   * 按 `DI-23` / `HMI_StartHNUST` 无反应 → 监视 `HMI_CanStart`、`Status1~3`、`Stop`、`Next.0`、`Move1~3`；
   * Z 轴落笔偏高/偏低 → 重新执行 `DI-24/25` 点动对刀 → `DI-26` 记两点 → `DI-27` 归中；
   * `DI-24/25` 方向相反 → 对调 `State 50` 中的 `- Z_JOG_STEP` 与 `+ Z_JOG_STEP`。
