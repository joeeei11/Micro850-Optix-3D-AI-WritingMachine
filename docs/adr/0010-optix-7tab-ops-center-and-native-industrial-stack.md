---
Status: accepted
---

# 扩展七标签页骨架新增 `07 运维中心` 并启用 Optix 原生工业底座与全栈双语

将 `WriteMatches.optix` 底部导航由 6 Tab 扩展为紧凑 **7 Tab**，新增独立页面 `Screen07_OpsCenter`（`07 运维中心`，内设「实时/历史报警」「配方 & 作业历史」「操作审计日志」「系统与接口」4 个紧凑子页签），全面激活 FactoryTalk Optix `1.4.0.938` 内置工业模块（`FTOptix.Alarm`、`FTOptix.Recipe`、`FTOptix.SQLiteStore`、`FTOptix.DataLogger`、`FTOptix.OPCUAServer`、`Security/Users` 与 `Translations`），同时守住 `.NET 6` 单进程零外置服务红线。权限采用三级 RBAC（开机/F5 默认免密登录 `Operator`，参数/软限位/配方/知识库修改提权至 `Engineer`，LLM API Key 的 DPAPI 加密配置、OPC UA 与审计日志管理提权至 `Admin`）；顶部常驻栏规范化为**软中止 STOP (DI-21)**（符合 IEC 60204-1 术语边界），并增加全局活动报警角标与当前角色徽章；中/英双语在 Optix 原生层（`LocalizationDictionary`）与 Web 层（04/05/06 屏）全栈实时同步。

## Considered Options

- **维持 6 Tab 并将报警/配方/权限塞入顶部弹窗与各页角落**：不改既有底栏，但 `1024 × 600` 空间下报警历史表、SQLite 作业明细、配方编辑与审计日志挤在弹窗内可读性差，难以呈现完整工业运维闭环。
- **开机强制登录墙（未登录全只读）**：更贴近制药/严格产线，但会阻碍课程答辩与 F5 一键演示流畅度；改为默认 `Operator` 自动登录、高风险写操作按需提权。
- **仅做 Optix 原生控件中英切换，Web 页面保持纯中文**：工作量更小，但切英文后 04/05/06 屏语言割裂，影响国际工业软件演示质感。

## Consequences

- `WriteMatches.optix` 需显式引入 `Alarm`、`Recipe`、`SQLiteStore`、`DataLogger`、`OPCUAServer` 等 Optix `1.4.0.938` 原生模块依赖，且同步更新 Figma 7-Tab 视觉规范与 `Screen07_OpsCenter` 预览图。
- 报警记录打通与 `Screen06_RagChat` 的只读联动：点击任意报警的「问 RAG 诊断」可将报警码与当前工况注入 RAG 对话，同时保持 Web/RAG 对 PLC 零写权限的安全边界不变。
- `llm_config.json` 的 API Key 升级为 Windows DPAPI 加密存储，且 `127.0.0.1:8765` 本地服务增加同源与会话 Token 校验。
