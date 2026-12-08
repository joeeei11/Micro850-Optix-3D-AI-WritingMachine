# 3D 数字孪生模型（`writing_machine.glb`）Blender 导入与美化替换指南

本指南用于说明如何在 Blender 中打开、美化或替换为自定义机械外观的写字机 `.glb` 模型，并在 FactoryTalk Optix 画面 `04 3D 数字孪生` 中**零代码修改热重载**生效。

---

## 1. 运动件层级契约（Kinematic Node Contract）

Three.js 渲染引擎（`ProjectFiles/web/app.js`）按节点名称自动绑定运动副。只要导出后的 `.glb` 遵守以下 4 条约定，替换任何精模都无需修改前端或 C# 代码：

| 节点名称 | 角色 | 父子层级 | 运动方向（Three.js / glTF 右手 Y-Up） |
|---|---|---|---|
| `BaseFrame` | 固定底座、下层 Y 导轨、后立柱与步进电机 | 根节点下 | 静止不动 |
| `AxisY` | 下层十字滑台（含上层 X 导轨与 X 电机） | 根节点下（或 `AxisX` 下，前端自动兼容） | 沿 glTF `Z` 轴平移 `-Pos2` |
| `AxisX` | 上层工作台板与压纸夹 | `AxisY` 子节点 | 沿 glTF `X` 轴平移 `-Pos1` |
| `PaperBed` | 书写纸面（3D 墨迹自动挂载为其子节点） | `AxisX` 子节点 | 随 `AxisX` 同步移动；**局部原点 `(0, 0, 0)` 必须位于纸面上表面的书写原点 `(0, 0)`** |
| `AxisZ` | 立柱笔架、悬臂与记号笔 | 根节点下 | 沿 glTF `+Y` 轴上下升降；**静止位（未平移时）笔尖刚好触碰 `PaperBed` 纸面** |

> [!IMPORTANT]
> **公制尺度约定**：严格使用真实公制 **`1 m = 1000 mm`**（例如 `110 mm × 80 mm` 的纸面在 Blender 中尺寸为 `0.11 m × 0.08 m`）。切勿将毫米直接当米导出，否则模型会放大 1000 倍超出相机视野。

---

## 2. 在 Blender 中导入与编辑步骤

1. **导入基础模型**：
   - 打开 Blender（建议 3.6 LTS 或 4.x），删除默认立方体（Cube）。
   - 菜单栏：`File` → `Import` → `glTF 2.0 (.glb/.gltf)`，选择本仓库主资产：
     `hmi/assets/writing_machine.glb`
2. **检查大纲视图（Outliner）层级**：
   - 确认可以看到 `WritingMachineRoot` → `BaseFrame`、`AxisY` → `AxisX` → `PaperBed`、`AxisZ`。
   - 美化时可直接编辑各节点的网格、倒角、材质或将细化子零件（如拖链、联轴器、铝型材槽）设为对应运动节点的子物体（Parent）。
3. **验证坐标原点与缩放**：
   - 保持 `PaperBed` 的物体原点在纸面上表面书写 `(0, 0)` 处，`AxisZ` 的笔尖在默认状态下刚好接触纸面。
   - 若执行了整体缩放，请确保所有运动节点执行 `Ctrl + A` → `Apply Scale`（不要对带位移的 `PaperBed`/`AxisZ` 盲目 `Apply Location`）。
4. **重新导出 `.glb`**：
   - 菜单栏：`File` → `Export` → `glTF 2.0 (.glb/.gltf)`。
   - 导出设置：
     - Format: **glTF Binary (`.glb`)**
     - Transform: 勾选 **`+Y Up`**（默认已勾选）
     - Data → Mesh: 勾选 `Apply Modifiers`、`Normals`
     - Material: `Export`
   - 先覆盖保存到 `hmi/assets/writing_machine.glb`，再同步复制一份到：
     `hmi/project/WriteMatches/ProjectFiles/web/models/writing_machine.glb`

---

## 3. 在 FactoryTalk Optix 中热重载预览

1. 保持 Optix Studio / Emulator（F5）运行，切换到画面 **`04 3D 数字孪生`**。
2. 点击右侧快捷控制条底部的 **「刷新 3D 视图」** 按钮（调用 `WebBrowser.Refresh()`，前端自动附带时间戳防缓存参数重新请求 `writing_machine.glb`）。
3. 建议在替换完成后运行一次仓库校验脚本，确认两份 `.glb` 哈希一致：
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify.ps1
   ```

---

## 4. 一键恢复默认工程模型

如果编辑过程中改乱了层级或尺度，随时可以运行生成器脚本重新生成干净的默认模型并同步部署：

```powershell
python tools/build_writing_machine_glb.py
```
