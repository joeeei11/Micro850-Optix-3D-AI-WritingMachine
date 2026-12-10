<div align="center">

<img src="hmi/assets/previews/writing_machine_blender_render.png" alt="Micro850 3-Axis Writing Machine" width="760" />

# Micro850-Optix-3D-AI-WritingMachine

**面向 Rockwell Micro850 PLC 与 FactoryTalk Optix 1.4 的全栈智能三轴写字机系统**  
<sub>三轴点位运动控制 · Model-First 七屏组态 · 100% 离线 3D 数字孪生 · 流式 AI 书写 · 内嵌多模态 RAG · AutoCAD 电气原理图</sub>

<p>
  <img src="https://img.shields.io/badge/PLC-Rockwell%20Micro850-C41E3A?style=flat-square" alt="Micro850" />
  <img src="https://img.shields.io/badge/HMI-FactoryTalk%20Optix%201.4-005596?style=flat-square" alt="Optix 1.4" />
  <img src="https://img.shields.io/badge/Runtime-.NET%206%20%7C%20C%23-512BD4?style=flat-square" alt=".NET 6" />
  <img src="https://img.shields.io/badge/3D%20Twin-Three.js%20%2B%20Blender-049EF4?style=flat-square" alt="Three.js" />
  <img src="https://img.shields.io/badge/Protocol-EtherNet%2FIP%20CIP%20%7C%20OPC%20UA-0F766E?style=flat-square" alt="CIP & OPC UA" />
  <img src="https://img.shields.io/badge/ECAD-AutoCAD%205--Sheet-D97706?style=flat-square" alt="AutoCAD" />
</p>

[核心技术](#核心技术) · [系统架构](#系统架构) · [界面与图纸效果](#界面与图纸效果) · [技术栈与协议](#技术栈与协议) · [快速运行](#快速运行)

</div>

---

## 核心技术

| 模块 | 核心能力与工程指标 |
|---|---|
| **Micro850 运动控制** | 3 POU 零冲突架构（既有 `Main` / `Action` 零修改），`MC_ReadActualPosition` + `MC_ReadAxisError` 实测反馈、斜线速度比插补、Z 轴四键示教与三点平面调平（±2.5 mm 限幅） |
| **CNC 运行与安全保护** | 作业暂停/断点续写（`State 60`）、单步模式、空跑验证、25%–200% 进给倍率、1500 ms 双态通信心跳看门狗、Z 轴软件行程钳位（`[-35, +25] mm`） |
| **混合双模式轨迹通道** | ≤100 节点单包原子下发；>100 节点（最高 1,200 点）按抬笔边界自动分片，经 `Seq / Checksum / Ack / IsLastBatch` 原子握手续传 |
| **Optix 1.4 工业底座** | `GenerateHMI.cs` 代码化生成 7 屏 `1024×600` 组态、87 个 CIP 标签（59 个 `HMI_*`）、8 条 `DigitalAlarm`、SQLite 历史/审计、Recipe、OPC UA `:4840` 与三级 RBAC |
| **离线 3D 数字孪生** | 本地托管 Three.js `0.160.0` + Blender 5.3 十字滑台（`1m = 1000mm`），SSE 实时推流、3D 安全包络盒、幽灵轨迹预演、三角面片墨迹渲染与 2,000 帧回放 |
| **AI 智能书写引擎** | LLM 流式多轮规划 + 3,755 汉字离线标准笔顺库 + 触摸手写签名板 + `.svg`/`.gcode` 导入 + Douglas-Peucker 抽稀 + 两阶段原生确认下发 |
| **多模态 RAG 运维助手** | 零外部数据库 .NET 6 混合检索（BM25 + RRF + 同义词扩展）、163 离线切片 + 8 张工程图卡、英文 PDF/MD 热上传、Live PLC 快照注入与报警一键联动 |
| **安全闸门与自动化守卫** | `ADR-0012` Web 窄写三重闸门（白名单 + RBAC PIN + 状态守卫）、DPAPI 密钥加密、同源 `Origin` 校验、`verify.ps1` 全量静态与 0 警告编译校验 |

---

## 系统架构

```mermaid
flowchart TB
    subgraph L5["L5 · 离线 Web 智能应用层 (Qt WebEngine · 127.0.0.1:8765)"]
        W1["04 3D 数字孪生<br/>Three.js + SSE + 2000帧回放"]
        W2["05 AI 智能书写<br/>LLM流式 + 3755字库 + 签名/SVG"]
        W3["06 多模态 RAG<br/>163切片 BM25+RRF + Live快照"]
        W4["07 运维中心 Web<br/>OEE/耗材/审计 + ADR-0012闸门"]
    end

    subgraph L4["L4 · FactoryTalk Optix 1.4 原生工业底座 (.NET 6)"]
        N1["01–03 原生组态 (1024×600)<br/>Hold / 单步 / 空跑 / 三点调平"]
        N2["原生工业套件<br/>8 Alarm · SQLite · Recipe · OPC UA · RBAC"]
        N3["两阶段确认下发 & DPAPI 密钥加密"]
    end

    L3["L3 · EtherNet/IP (CIP) 实时总线 — 87 Tags (59 HMI_*) · 1200点分片握手"]

    subgraph L2["L2 · Rockwell Micro850 (2080-LC50-48QBB)"]
        P1["Main (LD) · 底层轴控 (零修改)"]
        P2["Action (LD) · 原“中”字 (零修改)"]
        P3["Draw_HNUST (ST) · 实测反馈/看门狗/分片"]
    end

    L1["L1 · 电气硬件与执行机构 (5页 AutoCAD 原理图 · AC220V→DC24V · 急停 · 3×PTO · 4mm丝杆滑台)"]

    L5 <--> L4
    L4 <--> L3
    L3 <--> L2
    L2 <--> L1
```

---

## 界面与图纸效果

### 七屏 Optix 1.4 浅色工业组态（1024 × 600）

| 01 主监控与作业 | 02 Z 轴示教与三点调平 | 03 参数与 I/O 诊断 |
| :---: | :---: | :---: |
| ![01 主监控与作业](hmi/assets/previews/01_main_light.png) | ![02 Z 轴示教标定](hmi/assets/previews/02_z_cal_light.png) | ![03 参数与 I/O 诊断](hmi/assets/previews/03_params_io_light.png) |
| **04 3D 数字孪生** | **05 AI 智能书写** | **06 RAG 工业助手** |
| ![04 3D 数字孪生](hmi/assets/previews/04_digital_twin_light.png) | ![05 AI 智能书写](hmi/assets/previews/05_ai_writer_light.png) | ![06 RAG 工业知识库](hmi/assets/previews/06_rag_chat_light.png) |

<div align="center">

**07 运维中心（报警联动 RAG · 配方 · SQLite OEE/耗材 · 审计日志 · RBAC）**

<img src="hmi/assets/previews/07_ops_center_light.png" alt="07 运维中心" width="520" />

</div>

### 五页 AutoCAD 电气原理图（`docs/electrical/`）

| 01 封面与 IEC 图例 | 02 主电源与急停安全回路 | 03 Micro850 I/O 与预留限位 |
| :---: | :---: | :---: |
| ![01 封面图例](docs/electrical/previews/01_Cover_Legend.png) | ![02 主电源与急停](docs/electrical/previews/02_Power_Safety.png) | ![03 PLC I/O](docs/electrical/previews/03_PLC_IO.png) |
| **04 三轴 PTO 与步进驱动** | **05 网络拓扑与端子 BOM** | |
| ![04 三轴 PTO](docs/electrical/previews/04_Motion_PTO_Axes.png) | ![05 网络与 BOM](docs/electrical/previews/05_Network_Terminal_BOM.png) | |

---

## 技术栈与协议

| 层次 | 技术选型与协议 |
|---|---|
| **PLC / 运动控制** | Rockwell Micro850 (`2080-LC50-48QBB`), CCW v12+ (ST / LD), 三轴高速 PTO (`PUL/DIR`) |
| **HMI / 后端引擎** | FactoryTalk Optix `1.4.0.938`, .NET 6 C#, `HttpListener` SSE, Windows DPAPI (`crypt32.dll`) |
| **通信与数据持久化** | EtherNet/IP (CIP), OPC UA Server (`:4840`), Optix `SQLiteStore` |
| **3D / 前端交互** | Blender 5.3 (`.glb`), Three.js `0.160.0`, HTML5 Canvas 手写板, `.svg` / `.gcode` 解析 |
| **AI / RAG 生态** | OpenAI 兼容接口 (DeepSeek / Qwen / Ollama 等), 3,755 汉字笔顺库, BM25 + RRF 混合检索 |
| **电气 CAD** | AutoCAD Electrical (`.dwg` / `.dxf` 5 页全套原理图) |

---

## 快速运行

### 1. Optix Studio 离线全链路预览
1. 使用 FactoryTalk Optix Studio `1.4.0.938` 打开 [`hmi/project/WriteMatches/WriteMatches.optix`](hmi/project/WriteMatches/WriteMatches.optix)。
2. 右键 `NetLogic / GenerateHMI` 依次执行 `BuildLightHMI` → `SetupOfflineMicro850AndBind`。
3. 按 `F5` 启动 Emulator。

### 2. 自动化契约校验与资产构建
```powershell
# 全量校验（87 CIP 标签、ADR-0012 安全守卫、JS 语法、GLB/SVG 一致性、C# 0 警告编译）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify.ps1

# 可选：重建离线资源
python tools/build_rag_index.py
python tools/build_writing_machine_glb.py
```

---

## 仓库结构与文档

```text
├── plc/            # Micro850 ST 源码 (Draw_HNUST.st) 与 CCW/Optix 变量导出表
├── hmi/            # Optix 1.4 工程、C# NetLogic、离线 Three.js/AI/RAG 前端与预览图
├── docs/
│   ├── electrical/ # 5 页 AutoCAD 电气原理图 (.dwg / .dxf / previews)
│   ├── adr/        # 12 篇架构决策记录 (ADR-0001 ~ ADR-0012)
│   └── guides/     # PLC、CIP 绑定与 Blender 模型替换参考
├── tools/          # verify.ps1 自动化守卫与离线索引/模型构建脚本
└── GLOSSARY.md     # 领域术语表
```
