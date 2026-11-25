# GhostLap 交接文档（Handoff）

更新：2026-11-25 · 仓库 `F:\AR\AR`（分支 main，工作区干净）

---

## 1. 当前状态一句话

澳门东望洋「幽灵圈速」AR Demo 已可运行：**CATS 合并后的全贴图城市**（438 材质、零贴图错位）+ 沿路面行驶的霓虹赛车线 + 1990 舒马赫/哈基宁双车 140.8s 幽灵圈 + 双语 HUD/VO。环境与赛道的**自动对齐已到极限**（NN 平均 1.7m），剩余偏差改用**手动编辑器**逐点修。
最新提交：`b47a1a5`（含用户手动拖点）+ `6f700d6`（编辑器近裁剪修复）+ `cf800ca`（手动编辑器本体）。

---

## 2. 仓库与产物

| 项 | 位置 |
|---|---|
| Unity 工程 | `F:\AR\AR`（Unity 2022.3.62f3 + Rokid UXR SDK 3.0.3） |
| 主场景 | `Assets/_Project/Scenes/Main.unity` |
| 环境 FBX（CATS 合并城市） | `Assets/_Project/Art/Track/guia_cats.fbx` + `Track/Textures/`（485 张，已入库） |
| 路面点云（吸附用） | `Assets/_Project/Art/Track/road_cats.fbx`（走廊 48k 面） |
| 中心线/遥测资产 | `Assets/_Project/Data/TrackCenterline.asset`、`TelemetryClip.asset` |
| 手动编辑器 | `Assets/_Project/Editor/GhostLapLineEditor.cs` |
| 管线工具 | `Assets/_Project/Editor/GhostLapTrackPipeline.cs`、`GhostLapSceneBuilder.cs` |
| 已构建 APK（旧版 v1.1） | `Builds/GhostLap.apk`（44MB，**早于 CATS 城市，需重出**） |
| Blender 源 + 合并脚本 | `F:\AR\REF\map.blend`（CATS 合并版，439 材质）、`F:\AR\Tools\Convert\`（全部导出/验证脚本） |

---

## 3. 手动编辑器（已随仓库提交，无需额外安装）

> 手动编辑器是 Unity **Editor 脚本**，就在仓库里（`Assets/_Project/Editor/GhostLapLineEditor.cs`）。
> 换机器 / 重新 clone 后打开工程即自动编译，菜单直接出现，**没有插件安装步骤**。

### 打开
Unity 菜单 **GhostLap → Line Editor (manual)**。

### 界面
- 窗口打开时会自动把 **Scene 视图近裁剪**修好（近 0.05m / 远 10000m，关动态裁剪），贴近看路面不再有物体消失。若又发生：点窗口里「修复近裁剪」按钮。
- Scene 视图显示整条线：
  - **青色圆点** = 可拖拽的线点（每 20 个点有白色编号）
  - **红色点** = 发车点
  - **黄色大点** = 当前选中点

### 操作流程
1. 在 Scene 视图**直接拖拽**圆点，把线摆到路面正确位置。默认锁定高度（只动 XZ），不会掉到楼下。
2. 需要加密点距的地方：选中点 → 「插入点」（在它与下一个点中间插一个）。
3. 多余的点：「删除点」。
4. 改完按顺序点四个按钮：
   - **1) 烘焙高程 (04)** ← 把改过的点吸到路面高度（必点）
   - **2) 重算曲率**
   - **3) 重算遥测 (02)** ← 圈速自动校准回 140.81s
   - **4) 重建霓虹带 (05)** ← 场景里的霓虹带/门架跟着新线重画
5. 拖拽每一步都可 **Ctrl+Z**；窗口关掉再开的新快照会覆盖旧快照。
6. 想整体反悔：**「恢复到打开编辑器时的状态」**（回到打开窗口那一刻）。

### 注意事项
- ⚠️ **不要再跑 `GhostLap → 00 Build All`**：它会重新 trace 并**覆盖所有手改点**。
  只有换环境资产等确需全量重建时才跑，跑完手改作废。
- 每次拖拽结束即自动写入 `TrackCenterline.asset`（可随时 Ctrl+S 或直接关场景，不会丢）。
- 编辑后记得按 1→2→3→4 重算，否则霓虹带/遥测还是旧的。

### 提交手改
`TrackCenterline.asset` 是普通文本资产，手改后直接 `git add -A && git commit` 即可（本次 b47a1a5 就是 15 个手改点）。

---

## 4. 自动管线（无手改时的完整流程）

菜单 **GhostLap → 00 Build All** 依次执行：
`01 赛道数据（trace→吸附→横向居中→曲率）` → `02 遥测` → `03 环境 buckets` → `03d atlas` → 其它 → `04 高程` → `05 霓虹带` → `06 车模` → `07 文案/VO` → `08 字体` → `09 场景`。

关键日志标记（Console 里看）：
- `centerline snapped: avg move X m (RoadCats, ...)` — 吸附均值（当前 2.71m）
- `TelemetryClip saved: lap 140.8Xs` — 遥测校准结果
- `elevation baked: N/M points resolved` — 高程命中
- `direct env: 1 renderers, null mats=0` — 城市材质无空引用
- `BUILD ALL COMPLETE`

### 批处理（不依赖 MCP/GUI，最稳）
```bat
"C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe" ^
  -batchmode -quit -projectPath F:\AR\AR ^
  -executeMethod GhostLap.EditorTools.GhostLapSceneBuilder.BuildAll ^
  -logFile F:\AR\Tools\Convert\batch_build_log.txt
```
（跑前确保没有其它 Unity 实例占用该工程，否则会「Project already open」崩溃。）

### 导出中心线/路面做离线校验
```bat
Unity.exe -batchmode -quit -projectPath F:\AR\AR ^
  -executeMethod GhostLap.EditorTools.GhostLapTrackPipeline.DumpCenterlineAndRoad
```
→ `F:\AR\Tools\Convert\cl_dump.json`，可用 `verify_centerline2.py` 出 NN 指标与叠加图。

---

## 5. 重新生成环境资产（仅当换 map.blend 时）

1. `F:\AR\REF\map.blend` 用 CATS 插件合并好的版本（439 槽位；干净基准是 `map - Copy.blend`，用户实验版备份在 `map_user_experiment_backup.blend`）。
2. 导出城市：`Tools/Convert/cats_glb_export.py` → `glb_to_fbx_cats.py`（GLB 往返链，坐标约定与旧 tex2 一致；**网格顶点导出 ×100 米制**）。
3. 导出路面走廊点云：`Tools/Convert/corridor_road_export.py` → 直接覆盖 `Assets/_Project/Art/Track/road_cats.fbx`。
4. Unity 里刷新资产后跑 00 Build All。

---

## 6. 出 APK

旧 APK 是 CATS 之前版本，**必须重出**。当前仓库里没有现成 Build 菜单项，用 Unity 的 File → Build Settings（Android，场景 `Main.unity`）或命令行 BuildPlayer 均可；构建前确认 Player Settings 里 Active Input Handling 与 Android 设置未变（`Devices/Docs/DEVICE_SETUP.md` 有真机安装步骤）。

---

## 7. 已知坑（踩过的，别重复）

| 坑 | 规避 |
|---|---|
| `00 Build All` 覆盖手改 | 手改期间只用 Line Editor 的四个重算按钮 |
| Scene 视图贴近后物体消失 | Line Editor 内置「修复近裁剪」（0.05 / 10000，关动态裁剪） |
| 两个 Unity 实例同开工程 → 崩溃 | 跑批处理前 `taskkill /F /IM Unity.exe` |
| MCP 桥 "Session not found" / 卡住 | 用批处理或重启 Unity；详见 `memory: unity-mcp-bridge-recovery` |
| 路面点云用「材质名过滤」只有 15k 面、赛道上到处空洞 | 用走廊法（trace 两侧 22m 水平面 + 高度剖面）得 48k 面全覆蓋 |
| 图匹配（Dijkstra）会让圈长虚增到 246s | 已回退，不要重启用；居中靠 `CenterlineLateralCentering` |
| 平铺贴图进 atlas 会糊/错位 | 已定为只合并 span≤4 的材质（CATS），别再放宽 |

---

## 8. 剩余目标

赛车线「零偏差」：自动对齐已到 NN 1.7m，剩余为**局部偏差**（个别弯角/路口），用手动编辑器逐段修，每段修完按 1→2→3→4 重算即可。修完出 APK 上真机验证 45fps 与佩戴对位。
