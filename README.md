# Micro850 三轴自动写字机 · Optix HMI、3D 数字孪生与 AI/RAG 智能工控系统

面向 **Rockwell Micro850 PLC** 与 **FactoryTalk Optix 1.4** 的一体化智能桌面写字系统，集成了三轴点位运动控制、Z 轴四键示教标定、100% 离线 Blender + Three.js 3D 数字孪生、自然语言大模型流式路径规划与内嵌式轻量化多模态 RAG 运维问答助手。

> **目标读者**：工业自动化 / PLC 组态工程师、罗克韦尔 Micro850 + Optix 学习者与智能制造课程设计开发者。

---

## 核心功能一览

### 1. Micro850 PLC 三轴运动控制与工程安全底座（`plc/`）
- **双写字作业零冲突共存（ADR-0001）**：保留原有梯形图 `Main` / `Action` 与「中」字流程（`DI-22`）零改动，全部 V5 升级收敛于 [`Draw_HNUST.st`](plc/st/Draw_HNUST.st)。
- **实测反馈与故障诊断（ADR-0009）**：直接调用 `MC_ReadActualPosition` 与 `MC_ReadAxisError`（`AxisIn := Axis1~3`）输出三轴实测位置（`HMI_ActPos1~3`）与轴错误码（`HMI_ErrID1~3`），消除真机 3D 孪生仅读指令目标导致的“瞬移”。
- **CNC 生产级运行控制与安全保护**：支持**作业暂停/断点续写**（`State 60 HOLD`）、**单步模式**、**空跑验证**、**进给速度倍率**（`25%–200%`）、**双态自适应通信心跳看门狗**（`1500ms` 超时自动复位点动位防卡键撞机）、**Z 轴点动软件行程硬钳位**（`[-35, +25] mm`），以及兼容原有两点示教的**三点平面调平**（$Z_{\text{down}}(x,y)=z_0+ax+by$，`±2.5 mm` 安全限幅）。
- **混合双模式动态轨迹通道（ADR-0007 / ADR-0009）**：≤100 点保持单包原子下发（断网可自主跑完）；>100 点（最高 1,200 点）按抬笔安全边界自动分片复用同一套 `HMI_Dyn*[1..100]` 数组，经 `Seq / Checksum / Ack / IsLastBatch` 原子握手续传。

### 2. FactoryTalk Optix 1.4 七屏浅色工业组态与原生底座（`hmi/`）
采用 **Model-First** 架构与模块化设计时脚本（[`GenerateHMI.cs`](hmi/project/WriteMatches/ProjectFiles/NetSolution/GenerateHMI.cs)、[`HmiScreensV5.cs`](hmi/project/WriteMatches/ProjectFiles/NetSolution/HmiScreensV5.cs)、[`OptixIndustrialStack.cs`](hmi/project/WriteMatches/ProjectFiles/NetSolution/OptixIndustrialStack.cs)），一键生成 `1024 × 600` 七屏浅色工业界面、**87 个 Micro850 CIP 标签**（59 个 `HMI_*`）与 Optix 原生工业底座（8 条 `DigitalAlarm`、`SQLiteStore`、`RecipeSchema`、`DataLogger`、`OPCUAServer :4840`、三级 RBAC 与 `zh-CN / en-US` 词典）：

| 页面 | 功能定位 |
|---|---|
| **01 主监控与作业** | XY 实测轨迹监视、`"HNUST"` / `"中"` 字双控触发、原生**空跑 / 单步 / 速度倍率**与顶部**暂停 HOLD / 软中止 STOP** |
| **02 Z 轴示教标定** | Z 轴丝杆剖面可视化、四键对刀与原生**三点平面调平**（记录 3 点自动拟合平面斜率、开关与清零） |
| **03 参数与 I/O 诊断** | 字形尺寸/延时/**Z 轴软限位**在线调参、三轴实测位置与真实 **`ErrorID`**、看门狗状态与 `DI-19~27` / `DO-18` 监视 |
| **04 3D 数字孪生** | 离线 Three.js + Blender 5.3 十字滑台 **SSE 实时推流**、3D 安全包络盒、待下发**幽灵轨迹预演**、偏差显示与 2,000 帧时间轴回放 |
| **05 AI 智能书写** | Codex 流式**多轮微调** + 3,755 汉字笔顺库 + 竖排排版 + **触摸手写签名板** + **`.svg`/`.gcode` 导入** + 2D 变换 + 任务队列 + 右侧原生两阶段确认下发 |
| **06 RAG 助手** | 内嵌 .NET 6 多模态 RAG（BM25 + 中英文分词 + 工控同义词扩展 + 可选 Embedding RRF）、多轮追问、图片识图、英文文本型 `.pdf`/`.md`/`.txt`/`.csv` 热上传、受控只读切屏卡片与报警联动诊断 |
| **07 运维中心** | 实时/历史 8 规则报警（一键「🔍 问 RAG」）、工艺配方、SQLite 作业历史与笔芯耗材里程/真实 OEE、操作审计日志、三级 RBAC（PIN 提权）、OPC UA 状态与 F5 故障注入演练 |

#### 七屏界面预览（1024 × 600 浅色工业组态）

| 01 主监控与作业 | 02 Z 轴示教标定 |
| :---: | :---: |
| ![01 主监控与作业](hmi/assets/previews/01_main_light.png) | ![02 Z 轴示教标定](hmi/assets/previews/02_z_cal_light.png) |
| **03 参数与 I/O 诊断** | **04 3D 数字孪生** |
| ![03 参数与 I/O 诊断](hmi/assets/previews/03_params_io_light.png) | ![04 3D 数字孪生](hmi/assets/previews/04_digital_twin_light.png) |
| **05 AI 智能书写** | **06 RAG 工业知识库** |
| ![05 AI 智能书写](hmi/assets/previews/05_ai_writer_light.png) | ![06 RAG 工业知识库](hmi/assets/previews/06_rag_chat_light.png) |
| **07 运维中心（V5.0 新增 7-Tab 视图）** | — |
| ![07 运维中心](hmi/assets/previews/07_ops_center_light.png) | *注：01–06 预览图待下次连接 Figma `课程设计` 后统一刷新为 7-Tab 底栏* |

### 3. 工业安全与隐私边界（ADR-0006 / 0007 / 0012）
- **两阶段确认下发 & Web 受控窄写白名单（ADR-0012）**：AI 轨迹下发、点动、标定与软中止严格保留给 **Optix 原生控件**；`07 运维中心` 对暂停/空跑/单步/配方参数/故障演练的 Web 写入全部经过 `WebWriteAllowlist` + RBAC 角色 + 设备健康状态三重闸门，并由 `verify.ps1` 静态守卫（禁止 `HandleRequestAsync` 直接调用 `WritePlcVar`），每次放行与拒绝均写入审计日志。
- **100% 离线优先 & 密钥防泄露**：Three.js `0.160.0`、3,755 常用汉字标准笔顺库、离线多模态知识库索引与 8 张工程图全部本地离线部署；大模型 API Key 通过 **Windows DPAPI** 加密保存于 `.gitignore` 忽略的 `llm_config.json` 中，HTTP 静态文件服务对 `llm_config.json` 与 `*.sqlite` 返回 `403 Forbidden`，所有 POST 请求执行同源 `Origin` 校验。

---

## 仓库目录结构

```text
├── plc/
│   ├── st/Draw_HNUST.st                      # Micro850 ST 主引擎（HNUST + Z 轴示教 + 100 点动态轨迹通道）
│   └── vars/                                 # CCW LocalVars / Optix GlobalVars / CCW Version=2 导入表
├── hmi/
│   ├── assets/                               # SVG 底图、Blender 工程 (.blend)、主 .glb 模型与界面预览图
│   └── project/WriteMatches/                 # FactoryTalk Optix 1.4 工程
│       ├── Nodes/                            # Model / UI / CommDrivers / NetLogic YAML 定义
│       └── ProjectFiles/
│           ├── NetSolution/                  # GenerateHMI.cs / DigitalTwinServer.cs / AiWriterEngine.cs / RagKnowledgeEngine.cs
│           └── web/                          # 离线 Three.js 3D 孪生、Codex 风格 AI 书写与多模态 RAG 前端及离线索引
├── tools/
│   ├── verify.ps1                            # 自动化守卫：PLC/CSV/Optix 87 标签契约、GLB/SVG 一致性与 C# 0 警告编译
│   ├── build_writing_machine_glb.py          # 符合运动件层级契约的默认 .glb 模型生成器
│   ├── build_stroke_library.py               # MakeMeAHanzi GB2312 一级 3,755 汉字标准笔顺库构建脚本
│   └── build_rag_index.py                    # 离线多模态 RAG 索引与工程图谱打包脚本
├── docs/                                     # 架构决策记录 (ADR-0001~0012)、操作指南与 Optix 1.4 踩坑参考
└── GLOSSARY.md                               # 领域统一术语表
```

---

## 快速开始与验证

### 环境前提
- **PLC**：Rockwell Connected Components Workbench (CCW) v12+，目标硬件 Micro850（如 `2080-LC50-48QBB`，支持 PTO 轴控）。
- **HMI**：FactoryTalk Optix Studio `1.4.0.938`（内置 .NET 6 SDK）。
- **可选工具**：Python 3.11+（重新构建字库/RAG 索引或默认 `.glb`）、Blender 3.6+（编辑 `hmi/assets/writing_machine.blend`）。

### 在 Optix Studio 中预览（F5 离线即可体验全链路）
1. 使用 FactoryTalk Optix Studio 打开 [`hmi/project/WriteMatches/WriteMatches.optix`](hmi/project/WriteMatches/WriteMatches.optix)。
2. 在左侧项目树右键 `NetLogic / GenerateHMI` 依次执行：
   - **`BuildLightHMI`**（生成全部 7 屏画面、原生工业底座与 `Model/PLC_Interface`）
   - **`SetupOfflineMicro850AndBind`**（创建离线 Micro850 CIP 驱动并完成 87/87 标签绑定）
3. 按 **`F5`** 启动 Emulator：
   - 在 `04 3D 数字孪生` 中可体验离线演示或与真机同步；
   - 在 `05 AI 智能书写` 中可直接用自然语言测试离线标准笔顺规划（或点击「⚙ 模型配置」填入 DeepSeek / 通义千问 / OpenAI 兼容端点 / 本地 Ollama），审阅 2D/3D 虚拟试写后点击右侧原生按钮下发；
   - 在 `06 RAG 助手` 中可直接提问设备操作与故障排查、上传/粘贴图片或热导入自定义 `.md/.txt/.csv` 文档。

### 自动化校验与离线索引重建
```powershell
# 运行全量契约校验与 C# 0 警告编译（需本机安装 Optix 1.4 SDK）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify.ps1

# 可选：重新构建离线多模态 RAG 索引（当更新文档或工程图时）
python tools/build_rag_index.py

# 可选：重新生成默认十字滑台 .glb 模型
python tools/build_writing_machine_glb.py
```

---

## 参考文档
- 领域术语表：[GLOSSARY.md](GLOSSARY.md)
- 架构决策记录：[docs/adr/](docs/adr/)（`ADR-0001` ~ `ADR-0012`）
- PLC 与 ST 逻辑指南：[docs/guides/Draw_HNUST_Guide.md](docs/guides/Draw_HNUST_Guide.md)、[docs/guides/PLC_Complete_Reference.md](docs/guides/PLC_Complete_Reference.md)
- Optix CIP 绑定指南：[docs/guides/Optix_HMI_Binding_Guide.md](docs/guides/Optix_HMI_Binding_Guide.md)
- Blender 3D 模型替换指南：[docs/guides/Digital_Twin_Blender_Guide.md](docs/guides/Digital_Twin_Blender_Guide.md)
