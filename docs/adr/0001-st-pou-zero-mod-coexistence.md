---
Status: accepted
---

# 新增 ST POU 零改动复用底层轴控接口

在不修改既有 `Main` 与 `Action` 梯形图代码的前提下，新增独立的 ST 程序 POU 直接读写全局轴控接口（`Pos1~3`、`Move1~3`、`Done1~3`、`speed1~2`、`Status1~3`、`Stop`）以实现 `"HNUST"` 书写作业。经核查，`Action` 在空闲态（`Step = 0` 且 `Next.0 = FALSE`）不向上述全局接口写入，因此零改动共存可行，避免了回归破坏既有“中”字课程设计程序的风险。

## Consequences

- 两个作业 POU 之间没有集中式硬件仲裁器；`Action.Step` 为局部变量无法被 ST 直接读取。
- ST POU 必须在启动前执行尽力互斥检测（检查 `Move1~3`、`_IO_EM_DI_22`、`Start.0` 等空闲状态）并在急停/掉使能时主动清理自身占用状态；操作规程上禁止同时触发 `I-22` 与 `I-23`。
