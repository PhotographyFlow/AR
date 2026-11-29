# GhostLap 交接文档（Handoff）

更新：2026-11-26 · 仓库 `F:\AR\AR`（分支 main，工作区干净）
远端：**https://github.com/PhotographyFlow/AR**（Git LFS；clone 前先 `git lfs install`）

---

## 1. 当前状态一句话

澳门东望洋「幽灵圈速」AR Demo 已可完整运行：**CATS 合并的全贴图城市**（438 材质、零贴图错位）+ 沿路面行驶的霓虹赛车线 + 1990 舒马赫/哈基宁双车 140.8s 幽灵圈 + **开场运镜（0DoF 俯视 → 推近 → 倾斜 → 无缝交还 3DoF）** + 永远置顶的双语 HUD + 中文旁白/字幕。

**下一步重点：① 旁白换成 AI 配音（音质升级）；② 葡京弯等事件讲解的内容打磨。**（见第 8 节）

---

## 2. 仓库与产物

| 项 | 位置 |
|---|---|
| Unity 工程 | `F:\AR\AR`（Unity 2022.3.62f3 + Rokid UXR SDK 3.0.3） |
| 主场景 | `Assets/_Project/Scenes/Main.unity` |
| 环境 FBX（CATS 合并城市） | `Assets/_Project/Art/Track/guia_cats.fbx` + `Track/Textures/`（485 张） |
| 路面点云（吸附用） | `Assets/_Project/Art/Track/road_cats.fbx`（trace 走廊，48k 面） |
| 中心线/遥测资产 | `Assets/_Project/Data/TrackCenterline.asset`、`TelemetryClip.asset` |
| 手动编辑器 | `Assets/_Project/Editor/GhostLapLineEditor.cs` |
| 管线工具 | `Assets/_Project/Editor/GhostLapTrackPipeline.cs`、`GhostLapSceneBuilder.cs` |
| HUD 置顶着色器 | `Assets/_Project/Art/Shaders/UiOverlay.shader`（已加入 Always Included Shaders） |
| 文案 / VO | `F:\AR\Tools\Content\strings.json`、`Assets/_Project/Content/VO/*.wav` |
| 开场文字稿 | `Docs/INTRO_SCRIPT.md`（连读全文：中文配音 / 中英字幕） |
| Blender 源 + 脚本 | `F:\AR\REF\map.blend`（CATS 合并版，439 材质）、`F:\AR\Tools\Convert\`（导出/验证脚本） |
| APK | `Builds/GhostLap.apk`（44MB，**早于 CATS 城市，需重出**） |

> 注意：GitHub 历史曾为满足 100MB 单文件限制做过一次全量重写（移除了 178MB 的废弃实验资产 `Env_TexArrayArr.asset`），本地旧副本的提交哈希与远端不同，以本仓库为准。

---

## 3. 开场运镜（v1.9 之后新增）

`OverviewMode.PlayIntro()` 的四段式，全部参数可在 `Services/Modes` 的 **OverviewMode** Inspector 上调：

| 阶段 | 参数 | 默认 | 说明 |
|---|---|---|---|
| ① 0DoF 俯视定格 | `introHoldSeconds` / `introStartDistance` / `introStartScaleK` | 0.5s / 2.1m / 0.5× | 沙盘临时挂到相机下（**真 0DoF**：内容跟随头部，设备上也成立），旋转 -90° 使顶面朝人 = 正俯视赛道图 |
| ② 推近 | `introZoomSeconds` / `introZoomDistance` | 2.0s / 1.55m | 距离 2.1→1.55m 同时缩放 0.5×→1×；旁白从此刻开始播 |
| ③ 倾斜 | `introTiltSeconds` / `introTiltEndDeg` | 2.2s / -38° | 从 -90°（正俯视）倾到 -38°（斜俯视 3D），仍是头锁定 |
| ④a 交还 3DoF | — | — | `SetParent(世界, 保留位姿)` **原地冻结**——0DoF 最后一帧就是 3DoF 第一帧，无跳变 |
| ④b 放平落位 | `introSettleSeconds` | 3.0s | 平滑把地图从斜板放到水平桌面（`0` = 保持斜板）。世界锚定的斜板一转头就会看成“画面歪了”，放平后任何朝向地平线都是平的 |

补充：
- 旁白结束后 `Overview.Enter()` 会**跳过重新摆放**（`_introAnchored` 一次性标记），避免第二次跳变。
- 3DoF 期间如果地图不在视野中，按 **Recenter** 会把它重新摆回面前桌面。
- 想回到标准桌面构图（沙盘平放于身前 1.8m、低 0.9m）：按 **Recenter**。
- PC 预览的头部俯仰由 `EditorHeadRotator.startPitch` 决定（**Unity 里 X 正向 = 低头**，别写负数）。设备上由真实头追控制，此组件 `Update` 在非编辑器下不生效。
- 3DoF 初始视角 = 倾斜后的板状地图悬在身前，属预期效果。

### 3DoF 拉近 / 推远（2026-11-29）

真机是 3DoF：人往前走画面不会变，所以必须提供“把沙盘拉过来”的输入：

- **上下滑动触摸板**：向上拉近、向下推远，按指数缩放（`pullZoomRate`），距离夹在 `minViewDistance`(0.8m)–`maxViewDistance`(3.2m)。
- **A / X 键**：在近景（`nearViewDistance` 0.95m）与标准 1.8m 之间切换。
- 拉近时 `eyeDrop` 按 `eyeDrop / viewDistance` 的比例同步缩小，地图始终保持在视野中央（不会越拉越低出画面）。
- HUD 提示文案已改为：「射线选弯道光柱 · 上下滑动或按 A 拉近沙盘」。

### 强光下的可读性

- **城市自发光**：`OverviewMode.Init()` 把城市里所有 Standard 材质换成 `GhostLap/UnlitTextureBoost`（`environmentBoost` 默认 1.35），不再依赖场景光照，室外强光下也亮。
  - 该着色器已加入 `GraphicsSettings.asset` 的 Always Included Shaders；换机/重装工程别把它从列表里删掉，否则出包 `Shader.Find` 会返回 null。
  - 光学透视（Rokid）是叠加显示：**深色衬板/透明黑不会压暗真实背景**，唯一有效的办法是提高模型自身亮度（自发光）。不要再加“暗色背景板”指望提对比。
- 开关在 **OverviewMode** Inspector：`brightenEnvironment` / `environmentBoost`。

### 葡京弯剧场转场（模型“飞走”修复）

旧实现 `ZoomTo(1f, 20m, ...)` 把锚点从沙盘里的位置（视线下 27°、斜 18°）直接推到正前方 20m：3DoF 无法移动相机，结果整座城市向远处/上方飞走，抬头才看得到。

现在 `TheaterMode.ZoomToRealScale()`：

| 项 | 做法 |
|---|---|
| 缩放 | 以 `anchorLocal`（葡京弯锚点，即用户刚点选的光柱）为**世界锚点**原地放大 1:1500 → 1:1 |
| 位置 | 锚点从当前位置平滑移到 `theaterAnchorDistance`(3.0m) / `theaterAnchorDrop`(1.5m)，与沙盘视角基本重合（都是视线下约 27°） |
| 旋转 | 当前姿态 → `ApproachRotation`（赛道行进方向对齐视线）用 Slerp，绕同一锚点旋转，没有瞬切 |
| 退出 | 不再起 1.4s 的 ZoomTo 协程（会和 `Overview.Enter()` 抢位姿）；`AppController.ToOverview` 直接由 Overview 重新摆位 |
| Recenter | 剧场内按 Y 走 `Theater.RecenterInFront()`，保持 1:1 把锚点放回眼前，不再缩回沙盘 |

相关可调参数都在 **TheaterMode** Inspector：`theaterAnchorDistance`、`theaterAnchorDrop`、`zoomSeconds`。



- HUD 是相机子物体（世界空间 Canvas），已在 `HudController.Awake` 中：
  1. 平面拉到 **0.9m**（缩放等比补偿，屏幕字号不变）；
  2. **所有 Text/Image 的材质替换为 `GhostLap/UiOverlay`**（`ZTest Always`），无论模型多近都不会遮挡文字。
- 该着色器已加入 `ProjectSettings/GraphicsSettings.asset` 的 **Always Included Shaders**，出包不会被剥离。

---

## 4. 手动编辑器（已随仓库提交，无需额外安装）

> 是 Unity **Editor 脚本**，在仓库里；换机器 clone 后打开工程自动编译，菜单直接出现。

### 打开
Unity 菜单 **GhostLap → Line Editor (manual)**。

### 界面
- 打开窗口会自动修好 **Scene 视图近裁剪**（近 0.05m / 远 10000m，关动态裁剪）——贴近看路面不再有物体消失；也可点窗口里的「修复近裁剪」。
- 青色圆点 = 可拖拽的线点（每 20 个点编号）；红点 = 发车点；黄点 = 选中点。

### 操作
1. Scene 视图**直接拖点**（默认锁定高度只动 XZ）。
2. 「插入点」/「删除点」调整点距（发车点与弯道索引自动平移）。
3. 改完按顺序点四个按钮：
   - **1) 烘焙高程 (04)** ← 必点
   - **2) 重算曲率**
   - **3) 重算遥测 (02)** ← 圈速校准回 140.81s
   - **4) 重建霓虹带 (05)**
4. Ctrl+Z 单步撤销；「恢复到打开编辑器时的状态」整体回滚。

### 注意
- ⚠️ **不要再跑 `GhostLap → 00 Build All`**：会重新 trace 并覆盖所有手改点。
- 拖拽结束即自动写入 `TrackCenterline.asset`，直接 `git add -A && git commit` 即可提交手改。

---

## 5. 自动管线（无手改时的完整流程）

菜单 **GhostLap → 00 Build All** 依次执行：
`01 赛道数据（trace→吸附→横向居中→曲率）` → `02 遥测` → `03 环境 buckets` → `03d atlas` → 其它 → `04 高程` → `05 霓虹带` → `06 车模` → `07 文案/VO` → `08 字体` → `09 场景`。

关键日志标记（Console）：
- `centerline snapped: avg move X m (RoadCats, ...)` — 吸附均值
- `TelemetryClip saved: lap 140.8Xs` — 遥测校准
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
（跑前确保没有其它 Unity 实例占用工程，否则「Project already open」崩溃。）

### 导出中心线与路面做离线校验
```bat
Unity.exe -batchmode -quit -projectPath F:\AR\AR ^
  -executeMethod GhostLap.EditorTools.GhostLapTrackPipeline.DumpCenterlineAndRoad
```
→ `F:\AR\Tools\Convert\cl_dump.json`，配合 `verify_centerline2.py` 出 NN 指标与叠加图。

---

## 6. 重新生成环境资产（仅当换 map.blend 时）

1. `F:\AR\REF\map.blend` 为 CATS 合并版（439 槽位；干净基准 `map - Copy.blend`，用户实验版备份 `map_user_experiment_backup.blend`）。
2. 导出城市：`Tools/Convert/cats_glb_export.py` → `glb_to_fbx_cats.py`（GLB 往返链；**网格顶点导出 ×100 米制**，GLB 链会统一做 X 镜像，输入用 blend 局部坐标）。
3. 导出路面走廊点云：`Tools/Convert/corridor_road_export.py` → 覆盖 `Assets/_Project/Art/Track/road_cats.fbx`。
4. Unity 刷新后跑 00 Build All。

---

## 7. 出 APK

旧 APK 早于 CATS 城市，**必须重出**。用 File → Build Settings（Android，场景 `Main.unity`）或命令行 BuildPlayer。构建前确认：
- `ProjectSettings/GraphicsSettings.asset` 里 UiOverlay 仍在 Always Included Shaders；
- Player Settings 的 Active Input Handling 与 Android 配置未变（安装步骤见 `Docs/DEVICE_SETUP.md`）。

---

## 8. 下一步（重点）

### ① 旁白换成 AI 配音（开场已完成）
- **工作副本在 `sound/tts/intro.wav`（不在 Assets 里，Unity 不会自动导入）**；工程实际播放的是 `Assets/_Project/Resources/intro_full.wav`（当前 Gemini TTS「Fenrir」，24kHz 单声道，78.94s）。
- **改完只需替换 `sound/tts/intro.wav`**：`GhostLapIntroVoice`（`Assets/_Project/Editor/GhostLapIntroVoice.cs`）会在编辑器获得焦点时检测源文件更新并自动复制到 Resources；也可手动点菜单 **GhostLap → Sync Intro VO**。不要再直接改 Resources 里的文件（会被下次同步覆盖）。
- 字幕：`NarrationPlayer.PlayIntroFull` 播整条，字幕按 9 段切换，段长来自音频静音检测（`ffmpeg silencedetect`），写在 `strings.json` 的 `vo_len`（导入器支持该字段覆盖）。**换录音后若总时长变化大**，重跑 `Tools/Convert/retime_intro.py`（改边界/总长）→ `write_intro_asset.py`，或改完 `strings.json` 后跑 `GhostLap → 07 Import Strings + VO`。
- 其余 VO（`b01~b05` 葡京弯五拍、弯道/引导）仍是 Microsoft Huihui TTS，可按同样方式逐条替换 `Assets/_Project/Content/VO/*.wav`；`NarrationPlayer` 按音频实际长度调度，无需改代码。
- 注意：AI 配音建议统一音量（约 -3dBFS 峰值）、去首尾静音；中英字幕文本在 `sub_zh / sub_en`，开场文字稿见 `Docs/INTRO_SCRIPT.md`（已含新 AI 版全文与提示词）。

### ② 详细事件讲解打磨
- 事件主体：`strings.json` 的 `lisboa`（1990 舒马赫 vs 哈基宁，5 拍节奏）与 `corners`（12 个弯位介绍）+ `guide`（6 个引导站）。
- 考据底稿：`F:\AR\Tools\Content\research_report.md`；评委一页纸/90s 演示脚本在同目录。
- 打磨方向：每拍信息密度、口播与画面节奏对齐（`TheaterMode` 的 beats 时间轴）、葡京弯接触瞬间的镜头构图、关键数据（2:20.88 杆位 / 2:20.81 最快圈 / 26 万观众等）在字幕里呈现。

### ③ 收尾
- 赛车线仍有个别局部偏差：用手动编辑器逐段修（改完 1→2→3→4）。
- 出 APK 上真机：验证 45fps、佩戴对位、Recenter 行为、HUD 可读性。

---

## 9. 已知坑（踩过的，别重复）

| 坑 | 规避 |
|---|---|
| `00 Build All` 覆盖手改 | 手改期间只用 Line Editor 的四个重算按钮 |
| Scene 视图贴近后物体消失 | Line Editor 内置「修复近裁剪」 |
| **Unity 俯仰符号写反** | Unity 里 X 正向旋转 = 低头；`startPitch` 用正值 |
| HUD 被城市遮挡 | 已用 UiOverlay 着色器（ZTest Always）+ 0.9m 平面；不要再把 HUD 放回 2m |
| 开场 0DoF→3DoF 跳变 | 先原地冻结（零跳变）再平滑放平；**不要直接切姿态** |
| 3DoF 转头时画面“歪” | 世界锚定的斜板会看成 roll；已加 `introSettleSeconds` 放平，别设 0 |
| 剧场转场“模型整个飞走” | 不要再用 20m 外的锚点做 dolly（3DoF 相机不动，等价于模型飞走、还抬出视野）；用 `ZoomToRealScale` 绕锚点原地放大 |
| 强光下模型发黑 | 城市必须是自发光贴图（UnlitTextureBoost）而不是仅环境光的 Standard；光学透视下暗色衬板无效 |
| 两个 Unity 实例同开工程 → 崩溃 | 跑批处理前 `taskkill /F /IM Unity.exe` |
| MCP 桥 "Session not found" / 卡住 | 用批处理或重启 Unity；详见 memory `unity-mcp-bridge-recovery` |
| 路面点云按材质名过滤只有 15k 面、赛道有大洞 | 用走廊法（trace 两侧 22m 水平面 + 高度剖面）48k 面全覆盖 |
| 图匹配（Dijkstra）让圈长虚增到 246s | 已回退，不要重启；横向居中靠 `CenterlineLateralCentering` |
| 平铺贴图进 atlas 会糊/错位 | 只合并 span≤4 的材质（CATS），别再放宽 |
| clone 后贴图缺失 | 先 `git lfs install`，再 clone |
