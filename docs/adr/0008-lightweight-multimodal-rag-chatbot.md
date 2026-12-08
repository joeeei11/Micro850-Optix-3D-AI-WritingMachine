---
Status: accepted
---

# 采用内嵌 .NET 6 轻量化多模态混合 RAG 与 Live PLC Grounding 实现工业知识库问答页

在 `WriteMatches.optix` 中新增独立第 6 标签页 `Screen06_RagChat`（`06 RAG 助手`，全宽 `988 × 464` 嵌入 `WebBrowser`；底栏统一升级为 6 Tab），将**轻量化多模态 RAG** 引擎（`RagKnowledgeEngine.cs`）直接内嵌于现有 Optix `RuntimeNetLogic`（`DigitalTwinServer.cs`，`127.0.0.1:8765`）中，**零外部向量数据库、零额外 Python 常驻进程**。构建期由 `tools/build_rag_index.py` 将仓库内全部技术规范、ADR、操作手册、ST 源码与 I/O 变量表切块为离线索引 `ProjectFiles/web/data/rag_index.json`，并关联 8 张工程原理图与 3D 渲染图（`ProjectFiles/web/rag_media/`）。问答流程严格执行 **Retrieve → Augment → Generate（先检索后回答）**：SSE 流式先推送 Top-K 命中原文、相关度评分、召回的工程图与只读 `Model/PLC_Interface` **实时工况快照（Live PLC Grounding）**，再流式输出带 `[1][2]` 引用标号的解答；支持用户上传/粘贴图片进行多模态视觉提问、支持画面内热上传 `.md/.txt/.csv` 文档实时入库、支持可选 OpenAI 兼容 `/embeddings` RRF 融合，且断网或未配 Key 时无缝降级为离线引用抽取回答。全链路严格保持对 PLC **100% 只读**，守住 `ADR-0006` / `ADR-0007` 安全边界。

## Considered Options

- **外部独立 Python RAG 服务（FastAPI + Chroma/FAISS + 本地 BGE/CLIP 权重）**：语义向量检索能力更重，但需额外维护 Python 服务生命周期并下载数百 MB~GB 模型文件，现场答辩启动链路脆弱；改为 .NET 6 内嵌 BM25 + 中英文二元分词 + 可选在线 Embedding RRF 融合，按 F5 即秒级就绪。
- **合并进 `Screen05_AIWriter` 作为子模式标签**：可维持 5 Tab 底栏，但在 `1024 × 600` 下难以同时展示完整对话与右侧 Top-K 检索证据/多模态工程图谱；改为独立第 6 页并采用紧凑 6 Tab 底栏，使「检索证据透明可视化」成为独立展示亮点。
- **仅做纯文本 RAG（不支持图谱召回与图片上传）**：无法复用已有的 3D 写字机渲染图、XY/Z 原理图与 HMI 示意图，演示直观度不如双向多模态方案。

## Consequences

- `MainWindow` 底栏升级为 6 Tab（`01 主监控` ~ `06 RAG 助手`），Figma 浅色预览与 `GenerateHMI.cs` 同步保持 6 页一致。
- 复用本地 `llm_config.json`（`.gitignore` 保护），新增可选 `embeddingModel` 字段；自定义热上传文档保存于 `ProjectFiles/web/data/custom_docs/` 并实时建索引。
- `tools/verify.ps1` 同步校验 `RagKnowledgeEngine.cs`、`rag_index.json` 索引块与多模态图谱完整性、前端零外网 CDN 及 `WriteMatches.csproj` 0 警告编译。
