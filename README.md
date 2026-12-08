# Micro850 三轴自动写字机 · Optix HMI、3D 数字孪生与 AI/RAG 智能工控系统

面向 **Rockwell Micro850 PLC** 与 **FactoryTalk Optix 1.4** 的一体化智能桌面写字系统，集成了三轴点位运动控制、Z 轴四键示教标定、100% 离线 Blender + Three.js 3D 数字孪生、自然语言大模型流式路径规划与内嵌式轻量化多模态 RAG 运维问答助手。

> **目标读者**：工业自动化 / PLC 组态工程师、罗克韦尔 Micro850 + Optix 学习者与智能制造课程设计开发者。

---

## 核心功能一览

### 1. Micro850 PLC 三轴运动控制与 Z 轴示教（`plc/`）
- **双写字作业零冲突共存**：保留原有梯形图「中」字流程（`DI-22`），新增结构化文本 POU [`Draw_HNUST.st`](plc/st/Draw_HNUST.st) 实现 `"HNUST"`（8 笔 25 节点）与 AI 动态轨迹（最高 100 节点）表驱动执行引擎。
- **斜线同步比例调速**：无硬件圆弧/直线插补条件下，通过实时计算斜线段长度比值动态配平 `speed1 / speed2`，并在结束或急停时原子恢复原速。
- **Z 轴四键免测距示教标定**：通过 `DI-24`/`DI-25` 微步点动对刀、`DI-26` 记录两点并自动区分底层落笔位（`Z_Bottom`）与顶层安全位（`Z_Top`）、`DI-27` 自动计算中层抬笔位（`Z_Mid`）并归中待命。
- **100 节点动态轨迹通道**：新增 `HMI_DynX/Y/Pen/Diag[1..100]`、`HMI_DynCount` 与 `HMI_StartDyn`，PLC 侧强制执行纸面坐标安全钳位（`X ∈ [0..80]`、`Y ∈ [0..60]` mm）并复用 `CanStart` 互锁与 `DI-21` 急停保护。

### 2. FactoryTalk Optix 1.4 六屏浅色工业组态（`hmi/`）
采用 **Model-First** 架构与单一事实源设计时脚本 [`GenerateHMI.cs`](hmi/project/WriteMatches/ProjectFiles/NetSolution/GenerateHMI.cs)，一键生成 `1024 × 600` 六屏浅色工业界面并完成 **63 个 Micro850 CIP 标签**（含 35 个 `HMI_*` 标签与 4 组 100 元数组）自动绑定：

| 页面 | 功能定位 |
|---|---|
| **01 主监控与作业** | XY 实时轨迹底图监视、`"HNUST"` / `"中"` 字软硬双控触发、上电置零（`DI-19`）与故障复位（`DI-20`） |
| **02 Z 轴示教标定** | Z 轴丝杆剖面可视化、微步点动对刀、两点记录与中层归中一键确认 |
| **03 参数与 I/O 诊断** | 字形尺寸/延时在线调参、三轴 `Status/Done` 监视与 `DI-19~27` / `DO-18` 硬件诊断 |
| **04 3D 数字孪生** | 本地离线 Three.js + Blender 5.3 十字滑台模型实时同步、随纸面运动 3D 墨迹、视角预设与离线演示 |
| **05 AI 智能书写** | Codex 极简流式对话规划 + 3,755 常用汉字离线标准笔顺库 + 2D/3D 虚拟试写 + 右侧原生两阶段确认下发 |
| **06 RAG 助手** | 内嵌 .NET 6 轻量化多模态 RAG（BM25 + 中英文分词 + 可选 Embedding RRF）、工程图谱召回、图片上传识图、Live PLC 工况诊断与 `.md/.txt/.csv` 热上传 |

#### 六屏界面预览（1024 × 600 浅色工业组态 · 统一 6-Tab 导航）

| 01 主监控与作业 | 02 Z 轴示教标定 |
| :---: | :---: |
| ![01 主监控与作业](hmi/assets/previews/01_main_light.png) | ![02 Z 轴示教标定](hmi/assets/previews/02_z_cal_light.png) |
| **03 参数与 I/O 诊断** | **04 3D 数字孪生** |
| ![03 参数与 I/O 诊断](hmi/assets/previews/03_params_io_light.png) | ![04 3D 数字孪生](hmi/assets/previews/04_digital_twin_light.png) |
| **05 AI 智能书写** | **06 RAG 工业知识库** |
| ![05 AI 智能书写](hmi/assets/previews/05_ai_writer_light.png) | ![06 RAG 工业知识库](hmi/assets/previews/06_rag_chat_light.png) |

### 3. 工业安全与隐私边界
- **两阶段确认下发**：`04 3D 孪生`、`05 AI 书写` 与 `06 RAG 助手` 的本地 HTTP 服务（`127.0.0.1:8765`）**绝不通过 HTTP 直接写入 PLC**；AI 轨迹下发必须由用户审阅 2D/3D 试写后，点击右侧 **Optix 原生确认按钮** 调用 `CommitPendingPlanToPLC()`，校验急停与 `CanStart` 后执行（F5 无真机时自动启动本机 30 Hz 运动学仿真实现全屏联动）。
- **100% 离线优先 & 密钥防泄露**：Three.js `0.160.0`、3,755 常用汉字标准笔顺库、145 块知识库索引与 8 张多模态工程图全部本地离线部署（零外网 CDN）；大模型 API Key 仅保存于本机 `.gitignore` 忽略的 `llm_config.json` 中，HTTP 静态文件服务对其返回 `403 Forbidden`，前端界面仅显示脱敏掩码。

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
│   ├── verify.ps1                            # 自动化守卫：PLC/CSV/Optix 63 标签契约、GLB/SVG 一致性与 C# 0 警告编译
│   ├── build_writing_machine_glb.py          # 符合运动件层级契约的默认 .glb 模型生成器
│   ├── build_stroke_library.py               # MakeMeAHanzi GB2312 一级 3,755 汉字标准笔顺库构建脚本
│   └── build_rag_index.py                    # 离线多模态 RAG 索引与工程图谱打包脚本
├── docs/                                     # 架构决策记录 (ADR-0001~0008)、操作指南与 Optix 1.4 踩坑参考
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
   - **`BuildLightHMI`**（生成全部 6 屏画面与 `Model/PLC_Interface`）
   - **`SetupOfflineMicro850AndBind`**（创建离线 Micro850 CIP 驱动并完成 63/63 标签绑定）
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
- 架构决策记录：[docs/adr/](docs/adr/)（`ADR-0001` ~ `ADR-0008`）
- PLC 与 ST 逻辑指南：[docs/guides/Draw_HNUST_Guide.md](docs/guides/Draw_HNUST_Guide.md)、[docs/guides/PLC_Complete_Reference.md](docs/guides/PLC_Complete_Reference.md)
- Optix CIP 绑定指南：[docs/guides/Optix_HMI_Binding_Guide.md](docs/guides/Optix_HMI_Binding_Guide.md)
- Blender 3D 模型替换指南：[docs/guides/Digital_Twin_Blender_Guide.md](docs/guides/Digital_Twin_Blender_Guide.md)
