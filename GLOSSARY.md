# 三轴自动写字机（Micro850 Writing Plotter）

基于罗克韦尔 Micro850 PLC 与三轴点位运动控制的桌面自动写字系统，包含原有梯形图“中”字流程、新增 ST 文本“HNUST”流程以及 Z 轴四键示教标定流程。

## Language

**书写坐标系（Writing Coordinate System）**：
以 `DI-19` 原地置零点 `(0, 0, 0)` 为参考原点的绝对直角坐标系，其中 X 轴（`Axis1`）正向向右、Y 轴（`Axis2`）正向向下、Z 轴（`Axis3`）实机正向向上（往顶层）、负向向下（往底层纸面）。
_Avoid_: 笛卡尔坐标、世界坐标、机床坐标

**抬笔位（Pen-Up Position）**：
Z 轴（`Axis3`）脱离纸面的安全移动绝对位置；完成 Z 轴示教标定后自动取中层位置（`Z_Mid`），未标定时默认取 `0.0`。
_Avoid_: 上抬高度、安全位

**落笔位（Pen-Down Position）**：
Z 轴（`Axis3`）接触纸面进行书写的绝对位置；完成 Z 轴示教标定后自动取底层位置（`Z_Bottom`），未标定时默认取 `-20.0`。
_Avoid_: 下压高度、工作位

**Z 轴示教标定（Z-Axis Teach Calibration）**：
通过 `DI-24`/`DI-25` 手动点动 Z 轴上下对刀、`DI-26` 记录两点并自动识别底层与顶层位置、再由 `DI-27` 自动驱动 Z 轴移至中层待命的免测距对刀流程。
_Avoid_: Z 轴手调、硬限位回零、自动找零

**底层位置 / 顶层位置 / 中层位置（Z-Bottom / Z-Top / Z-Mid）**：
Z 轴示教标定记录的纸面落笔下限（两点中较小值）、上方安全上限（两点中较大值）及两者的算术中点，用于自动生成抬笔位与落笔位。
_Avoid_: 下限位、上限位、中间高度

**笔画（Stroke）**：
从一次到达落笔位到下一次返回抬笔位之间，由两个及以上连续平面路径点构成的连续书写轨迹。
_Avoid_: 线段、路径段

**工程折线字形（Polygonal Stroke Font）**：
仅由直线段与直角折线近似表达字符轮廓的点位字形方案，用于适配无硬件圆弧插补的三轴点位平台。
_Avoid_: 矢量字体、方块字

**写字作业（Writing Job）**：
由单次物理或软触发信号启动、依次执行预设字符全部笔画并在完成后抬笔归位的完整自动运行周期（如 `I-22` 对应的“中”字作业、`I-23` 对应的 `"HNUST"` 作业）。
_Avoid_: 写字任务、自动模式、绘图流程

**轨迹表（Trajectory Table）**：
按笔顺排列的有序路径节点集合，每个节点定义平面目标坐标、落笔状态与斜线同步标记，用于向写字作业引擎提供与执行逻辑解耦的字形数据。
_Avoid_: 点位列表、G代码表

**HMI 软硬双控变量（HMI Dual-Control Tag）**：
Micro850 全局变量区中以 `HMI_` 为前缀、通过 EtherNet/IP（CIP）暴露给 FactoryTalk Optix 读写的控制与反馈标签，其命令位在 ST 逻辑中与物理 DI 端子做 `OR` 并联，实现柜门按钮与触摸屏双通道同步控制。
_Avoid_: 软继电器、中间变量、HMI 映射点

**混合分层画面（Hybrid Layered HMI）**：
将静态高保真工程底图（如 XY 坐标网格、Z 轴丝杆剖面）作为背景图层，并在其上叠放原生动态组态控件与实时变量绑定的 HMI 页面构成方式。
_Avoid_: 贴图界面、纯图片组态

**3D 数字孪生视图（3D Digital Twin View）**：
嵌入 FactoryTalk Optix 画面（`Screen04_DigitalTwin`）中的轻量化实时三维仿真视图，由 Blender 导出的写字机模型与 Three.js 渲染引擎构成，用于同步复现十字滑台运动与纸面落笔墨迹。
_Avoid_: 3D 动画页、外部仿真软件

**运动件层级契约（Kinematic Node Contract）**：
Blender 导出模型与 3D 渲染引擎之间约定的三维节点命名、父子层级与公制尺度规范（固定机架与立柱、十字工作台 `AxisY` → `AxisX` → `PaperBed` 驮纸面平移、固定立柱 `AxisZ` 笔架上下升降，真实毫米公制 `1 m = 1000 mm`），确保替换 `.glb` 模型时无需修改驱动代码。
_Avoid_: 模型命名约定、动画骨骼

**只读孪生桥接服务（Read-Only Twin Bridge Service）**：
运行在 Optix 内部的本地轻量 HTTP 服务（`127.0.0.1:8765`），同时负责静态托管 3D 前端与 `.glb` 资源并只读发布 `Model/PLC_Interface` 实时状态；所有 PLC 写控制仍由 Optix 原生控件执行。
_Avoid_: 后台接口、Web 后端

**混合轨迹规划引擎（Hybrid Trajectory Planner）**：
由「大模型语义与版面规划（流式输出思路与结构化方案）+ 本地离线标准笔顺字库（常用汉字中线与 ASCII 工程折线）+ Douglas-Peucker 路径抽稀与安全边界钳位」共同组成的路径生成引擎，兼顾自然语言灵活性、汉字笔顺精度与简笔画扩展性。
_Avoid_: AI 画图算法、纯大模型坐标生成

**离线标准笔顺库（Offline Canonical Stroke Library）**：
随 Optix 工程本地部署的离线单线字形数据集（涵盖约 3,000~3,500 个常用汉字中线笔顺与完整 ASCII 字符），确保无外网环境下仍能按正确笔顺生成工整的书写轨迹。
_Avoid_: 字体文件、TTF 字库

**动态轨迹通道（Dynamic Trajectory Channel）**：
Micro850 全局变量区中专用于接收上位机动态下发路径的固定容量平行数组与握手位（`HMI_DynX/Y/Pen/Diag[1..100]`、`HMI_DynCount`、`HMI_StartDyn`），在 `Draw_HNUST.st` 中经边界钳位后复用原有三轴点位状态机与安全互锁执行。
_Avoid_: 动态 G 代码、实时点位流

**两阶段确认下发（Two-Phase Confirmed Commit）**：
AI 书写的安全执行范式：第一阶段仅在 Web 前端与 C# 内存中完成 LLM 流式规划、2D 路径审阅与 3D 虚拟试写，绝不触碰 PLC；第二阶段必须由用户在 HMI 右侧点击 Optix 原生确认按钮并校验 `HMI_CanStart` 与急停正常后，方由 C# `RuntimeNetLogic` 写入 Micro850（或 F5 离线联机模拟回放）。
_Avoid_: 一键自动写字、HTTP 直接控机

**轻量化多模态 RAG（Lightweight Multimodal RAG）**：
内嵌于 Optix 本地 .NET 6 服务中的零外部数据库检索增强引擎，通过离线预建的文本切块索引（BM25 + 中英文分词 + 可选 Embedding 融合）与关联工程图/3D 渲染图的多模态卡片库，实现「先检索展示 Top-K 原文证据与原理图，再结合大模型或离线抽取引擎流式作答」，并支持画面内热上传自定义文档与多模态识图提问。
_Avoid_: 向量数据库、纯大模型聊天

**实时工况检索增强（Live PLC Grounding）**：
RAG 检索阶段同步只读采样的 `Model/PLC_Interface` 实时设备快照（`HMI_CanStart`、`HMI_State`、`Status1..3`、`DI_21`、`HMI_ZCalReady` 与 `X/Y/Z` 位姿），使问答助手能结合静态运维手册与当前实机状态给出精准故障排查建议。
_Avoid_: 在线控制、状态写入

