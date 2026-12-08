# FactoryTalk Optix ↔ Micro850（EtherNet/IP CIP）组态迁移与变量绑定指南

本指南用于将 Figma 中的 **3 张浅色低饱和工业组态画面（`1024 × 600`）** 完整落地到 **罗克韦尔 FactoryTalk Optix**，并通过原生 **EtherNet/IP（Micro800 CIP）** 驱动与 Micro850 PLC 双向通信。

> **架构原则（方案 A — 零改动原工程）**：
> - 原有 `Main` 与 `Action` 梯形图**不做任何修改**；
> - `DI-19（上电置零）`、`DI-20（故障复位）`、`DI-21（总急停）` 保留工控柜实体按钮控制，在 Optix 画面中实时显示状态（同时顶部红色急停按钮绑定 `HMI_Stop`，可一键中止 `Draw_HNUST` 并恢复原速度）；
> - 其余 **绘制 `"HNUST"`、绘制 `"中"` 字、Z 轴四键标定、XY 手动微调、字形与延时参数在线修改、全部状态与 I/O 监视** 均支持在 Optix 触摸屏上双向操作。

---

## 一、CCW 侧准备工作（只需 3 步）

1. **批量导入 29 个全局变量**：
   - 打开 [Optix_GlobalVars.csv](../../plc/vars/Optix_GlobalVars.csv)，复制 `Name` 和 `DataType` 两列（可按需带 `InitialValue`），粘贴到 CCW 项目树 **全局变量（Global Variables）** 表格最底部空白行。
2. **给 `PROG3`（`Draw_HNUST`）局部变量补加 1 个变量**：
   - 保留你原有全部局部变量不动，仅在末尾新增 **1 行**：
     - 变量名：`ParamInited` | 数据类型：`BOOL` | 初始值：`FALSE`（完整 59 项权威局部变量表见 [Draw_HNUST_LocalVars.csv](../../plc/vars/Draw_HNUST_LocalVars.csv)）
3. **更新 ST 源码并下载**：
   - 将新版 [Draw_HNUST.st](../../plc/st/Draw_HNUST.st) 全选覆盖粘贴进 `PROG3`，点击 **生成（Build）** 并下载至 Micro850。

---

## 二、FactoryTalk Optix 通信驱动配置（EtherNet/IP CIP）

1. 在 Optix 左侧 **Project** 树 → `CommDrivers` 右键新建 **RAEtherNetIPDriver**。
2. 在该驱动下右键新建 **RAEtherNetIPStation**（重命名为 `Micro850`）：
   - **Route / IP Address**：填写你 Micro850 的实际 IP（如 `192.168.1.10`）；
   - **Tag Import**：点击 **Import Tags** → 选择 **Online**（在线扫描 PLC 全局变量）或 **Offline**（导入 CCW 导出的全局变量文件），勾选下方绑定表涉及的既有全局变量与全部 `HMI_*` 变量即可完成自动建点。

---

## 三、全画面控件 ↔ PLC 变量绑定总表

### 公共区域：顶部状态栏 & 底部导航栏（建议做成 Optix 主容器 `MainWindow` + `NavigationPanel`）

| 界面控件 | Optix 推荐控件 | 读写 / 交互模式 | 绑定 PLC 全局变量 | 显示/动作逻辑 |
|---|---|---|---|---|
| `PLC 运行中 · DO-18 就绪` 胶囊 | `Rectangle` + `Label` | 只读 (R) | `_IO_EM_DO_18` | `TRUE` 显示松绿背景，`FALSE` 显示灰底「未就绪」 |
| `Z 轴已标定 (Z_Mid)` 胶囊 | `Rectangle` + `Label` | 只读 (R) | `HMI_ZCalReady` | `TRUE` 显示钢蓝背景「已标定」，`FALSE` 显示灰底「待标定」 |
| `急停 E-STOP (DI-21)` 按钮 | `Button` | Momentary（按住置1松手置0） | `HMI_Stop`（写）<br>`_IO_EM_DI_21` / `Stop`（读色） | 按下立即软中止 `Draw_HNUST` 并恢复 `speed1/2`；硬急停触发时高亮闪烁 |
| 底部 3 个导航 Tab | `NavigationPanel` | 页面切换 | — | 切换 `Screen01_Main` / `Screen02_ZCal` / `Screen03_Params` |
| 底部互锁状态文本 | `Label` | 只读 (R) | `HMI_CanStart` | `TRUE` 显示「互锁正常 · CanStart = TRUE」，`FALSE` 显示「设备忙碌或互锁中」 |

---

### 画面 01：`01_浅色_主监控与作业画面`

| 界面控件 | Optix 推荐控件 | 读写 / 交互模式 | 绑定 PLC 全局变量 | 说明 |
|---|---|---|---|---|
| 作业徽章 (`HNUST · 节点 9/25`) | `Label` (StringFormatter) | 只读 (R) | `HMI_Idx`, `HMI_CurPen` | 格式：`节点 {0}/25 · {1}`（`HMI_CurPen=TRUE` 显示落笔中） |
| XY 轨迹画布底图 | `Image` / `Canvas` | 静态底图 + 动态光标 | `Pos1`, `Pos2`, `HMI_CurPen` | 笔尖圆点 `Left/Top` 动态线性映射 `Pos1`/`Pos2`；落笔变松绿、抬笔变钢蓝 |
| `X 轴 · Axis1` 数值与灯 | `Label` + `Led` | 只读 (R) | `Pos1`, `Status1`, `speed1` | 格式化 `{0:F2} mm` |
| `Y 轴 · Axis2` 数值与灯 | `Label` + `Led` | 只读 (R) | `Pos2`, `Status2`, `speed2` | 格式化 `{0:F2} mm` |
| `Z 轴 · Axis3` 数值与笔态 | `Label` + `Led` | 只读 (R) | `HMI_ZCurPos`, `Status3`, `HMI_CurPen` | 落笔时卡片边框变松绿并显示「● 落笔中 (Z_Bottom)」 |
| **`绘制 "HNUST"` 按钮** | `Button` | **Momentary（按住置1松手置0）** | **`HMI_StartHNUST`** | 与 `_IO_EM_DI_23` 软硬并联，上升沿启动 25 节点绘制 |
| **`绘制 "中" 字` 按钮** | `Button` | **Momentary（按住置1松手置0）** | **`Start.0`** | 直接复用原 `Action` 梯级 4 软启动位，零改动原程序 |
| 进度条 + 百分比文本 | `LinearGauge` + `Label` | 只读 (R) | `HMI_Progress`, `HMI_State`, `HMI_Idx` | `Value` 绑 `HMI_Progress`（`0~100`），副标题显示 `State` |
| `上电 / 原地置零` 卡片 | `Rectangle` (只读状态) | 只读 (R) | `_IO_EM_DI_19`, `_IO_EM_DO_18` | 提示「请长按柜门 DI-19 ≥ 1s」，就绪后松绿常亮 |
| `故障复位` 卡片 | `Rectangle` (只读状态) | 只读 (R) | `_IO_EM_DI_20` | 提示「柜门 DI-20 · MC_Reset」 |
| `Z 轴示教标定 →` / `工艺参数 →` | `Button` | 页面跳转 | — | 切换至画面 02 / 画面 03 |

---

### 画面 02：`02_浅色_Z轴示教与手动调试`

| 界面控件 | Optix 推荐控件 | 读写 / 交互模式 | 绑定 PLC 全局变量 | 说明 |
|---|---|---|---|---|
| 顶部标定胶囊 | `Label` | 只读 (R) | `HMI_ZCalCount`, `HMI_ZCalReady` | 显示 `ZCalCount: {0}/2 · ZCalReady` |
| 丝杆剖面「当前笔座」滑块 | `Rectangle` | 只读 (R) | `HMI_ZCurPos` | 可通过线性转换器把 `HMI_ZCurPos` 映射到滑块 `Top` 像素位置 |
| `顶层 Z_Top` / `中层 Z_Mid` / `底层 Z_Bottom` | 3 × `Label` | 只读 (R) | `HMI_ZTop`, `HMI_ZMid`, `HMI_ZBottom` | 格式化 `{0:F1} mm` |
| **`▲ 向上移至顶层 (DI-25)`** | `Button` | **Momentary（按住=1，松手=0）** | **`HMI_JogZUp`** | 按住持续 `+Z_JOG_STEP` 上移，松手即停（与 `DI-25` 并联） |
| **`▼ 向下移至底层 (DI-24)`** | `Button` | **Momentary（按住=1，松手=0）** | **`HMI_JogZDown`** | 按住持续 `-Z_JOG_STEP` 下移，松手即停（与 `DI-24` 并联） |
| **`◎ 记录当前位置 (DI-26)`** | `Button` | **Momentary（按住=1，松手=0）** | **`HMI_CalRecord`** | 点按 2 次自动区分底层/顶层（与 `DI-26` 并联） |
| **`⌖ 确认标定并移至中层 (DI-27)`** | `Button` | **Momentary（按住=1，松手=0）** | **`HMI_CalGoMid`** | 自动移至 `Z_Mid` 待命并置 `HMI_ZCalReady=TRUE`（与 `DI-27` 并联） |
| `◀ X- 左移` / `X+ 右移 ▶` | 2 × `Button` | 组合事件：`MouseDown` 写 `dis1=-5.0`/`+5.0` 并置 `A1=1`，`MouseUp` 置 `A1=0` | `dis1`, `A1` | 复用 `Main` 梯级 5 `MC_MoveRelative_1` |
| `▲ Y- 上移` / `▼ Y+ 下移` | 2 × `Button` | 组合事件：`MouseDown` 写 `dis2=-5.0`/`+5.0` 并置 `A2=1`，`MouseUp` 置 `A2=0` | `dis2`, `A2` | 复用 `Main` 梯级 6 `MC_MoveRelative_2` |

> **Optix Momentary 按钮配置小贴士**：在 FactoryTalk Optix 中，`Button` 默认没有现成的 Momentary 属性，标准做法是在该按钮的事件中配置：
> - **`MouseDownEvent` → `SetVariableValue`（目标变量设为 `True`）**
> - **`MouseUpEvent` → `SetVariableValue`（目标变量设为 `False`）**
> *(对 `HMI_JogZUp` / `HMI_JogZDown` 这类点动按钮尤其重要，松手立即置 `False` 即可立刻平稳刹停！)*

---

### 画面 03：`03_浅色_工艺参数与IO诊断`

| 界面控件 | Optix 推荐控件 | 读写 / 交互模式 | 绑定 PLC 全局变量 | 说明 |
|---|---|---|---|---|
| `起始 X` / `起始 Y` | 2 × `SpinBox` | 双向读写 (R/W) | `HMI_OriginX`, `HMI_OriginY` | 默认 `4.0` / `20.0 mm` |
| `单字宽` / `单字高` / `字间距` | 3 × `SpinBox` | 双向读写 (R/W) | `HMI_CharW`, `HMI_CharH`, `HMI_CharGap` | 默认 `10.0` / `20.0` / `3.0 mm` |
| `预计画幅占用` 提示条 | `Label` | 只读 (R) | `HMI_OriginX`, `HMI_FootprintX2`, `HMI_OriginY`, `HMI_FootprintY2` | PLC 实时自动计算，无需 Optix 脚本 |
| `XY 稳态延时` / `Z 轴稳态延时` / `步间释放间隔` | 3 × `SpinBox` | 双向读写 (R/W) | `HMI_T_XY_ms`, `HMI_T_Z_ms`, `HMI_T_Gap_ms` | 单位 `ms`，PLC 内自动 `ANY_TO_TIME` 转换并做下限安全钳位 |
| `斜线动态调速` 状态 | `Label` | 只读 (R) | `HMI_DiagActive`, `HMI_ZJogStep` | 画 `N` 斜线时高亮激活 |
| `2×5 硬件 I/O 监视矩阵` | 10 × `Led` + `Label` | 只读 (R) | `_IO_EM_DI_19` ~ `_IO_EM_DI_27`, `_IO_EM_DO_18` | 对应端子通断实时点亮 |
| 三轴伺服诊断表 | `Label` / `Led` | 只读 (R) | `Status1~3`, `Done1~3`, `Pos1~2`, `HMI_ZCurPos` | 实时监控三轴运行状态 |
| 底部状态机寄存器条 | `Label` | 只读 (R) | `HMI_State`, `HMI_Idx`, `HMI_CanStart`, `HMI_ZCalReady`, `Next.0` | 一目了然排查互锁与步号 |

---

## 四、Model-First 一键生成与联调步骤（`GenerateHMI.cs`）

本项目已内置 FactoryTalk Optix `1.4.0.938` `DesignTimeNetLogic` 脚本（唯一真源：[GenerateHMI.cs](../../hmi/project/WriteMatches/ProjectFiles/NetSolution/GenerateHMI.cs)），支持**无 PLC 先行预览 + 一键离线/在线切真机**：

1. 用 **FactoryTalk Optix Studio 1.4.0.938** 打开 [WriteMatches.optix](../../hmi/project/WriteMatches/WriteMatches.optix)。
2. 在左侧 **Project** 树展开 `NetLogic` → 右键 **`GenerateHMI`** → 点击 **`BuildLightHMI`**：
   - 自动在 `Model/PLC_Interface` 创建 57 个带演示初值的镜像标签（29 个 `HMI_*` + 18 个既有运动/控制标签 + 10 个硬件 I/O 标签）及 `Model/UI_State`；
   - 自动配置 `MainWindow`（`1024 × 600` 顶栏状态胶囊/急停 + `PanelLoader` + 底栏 3 Tab 导航）并生成 `Screen01_Main`、`Screen02_ZCal`、`Screen03_Params` 全部 3 张浅色工业组态画面（叠加 `ProjectFiles/res/` 两张 SVG 静态底图与动态 XY 光标 / Z 滑块）；
   - 按 **`F5`（Emulator）** 即可直接本地交互预览与切换 3 个画面。
3. 绑定真机 Micro850 CIP 标签（二选一）：
   - **离线一键建站并全量绑定（推荐）**：右键 **`GenerateHMI`** → 点击 **`SetupOfflineMicro850AndBind`**，自动离线创建 `MicroControllerDriver (M800/Ethernet)`、`Micro850` 站点及全部 57 个真实 CIP 标签并完成 `57/57` 绑定（真机联调时只需修改 `Micro850/IPAddress`）；
   - **手动导入标签后绑定**：在 `CommDrivers` 下手动添加 `MicroControllerDriver`（或 `RAEtherNetIPDriver`）并导入标签后，右键 **`GenerateHMI`** → 点击 **`BindModelToPLC`**。

---

## 五、将 Figma 浅色设计稿导入 Optix 的实用技巧

1. **固定矢量元素直接导出 SVG/PNG**：Figma 中已画好的「浅灰网格底图」「丝杆与步进电机静态底图」可在 Figma 选中对应图层导出 **2x PNG 或 SVG**，直接作为 Optix 的 `Image` 背景层，再在上面叠放动态绑定坐标的「笔尖圆点」「当前笔座滑块」和数值 `Label`，30 分钟就能在 Optix 里还原出和 Figma 一模一样的高质感界面。
2. **统一复用样式表**：在 Optix `UI → StyleSheets` 中把我们的低饱和色板登记为样式变量（底色 `#F1F4F8`、白卡 `#FFFFFF`、边线 `#DCE3EC`、钢蓝 `#3B6E9C`、松绿 `#2F7D63`、沙琥珀 `#A67328`、砖红 `#C44D4D`），全项目风格保持 100% 统一。
