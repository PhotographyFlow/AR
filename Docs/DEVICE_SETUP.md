# 幽灵圈速 Ghost Lap — 真机安装与演示指南（Rokid AR Lite）

## 一、安装 APK

1. Station 2 开启开发者模式：设置 → 关于连点版本号 7 次 → 打开 USB 调试。
2. 用 **数据线**（注意部分零售线只能充电）连接 Station 2 与电脑。
3. adb 位于 Unity 自带 SDK：
   ```
   "C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe" install -r F:\AR\AR\Builds\GhostLap.apk
   ```
   无线方式：`adb connect <Station IP>:5555` 后同上。
4. 在 Station 2 应用列表启动 **GhostLap**。

## 二、演示金路径（90 秒）

| 时间 | 画面 | 听到/看到 |
|---|---|---|
| 0-10s | 标题「幽灵圈速 · 东望洋传奇」 | 自动进入序幕 |
| 10-35s | 沙盘逐段点亮，旁白讲赛道 1954 起源 | 序幕 VO（9 段，约 74s）|
| 35-60s | 总览模式：幽灵车跑圈 + 实时 HUD | 手柄射线指向弯道光柱可选弯 |
| 60-75s | 射线选「葡京弯」→ 卡片 → 「进入葡京弯剧场」 | 转场放大至 1:1 真实赛道 |
| 75-160s | 五幕剧场：棋局→追逐→慢放接触→带伤冲线→起点与传奇 | 每幕 ~22s 中文 VO |
| 160s+ | 尾声卡片 + 自由模式 | 左右滑=时间轴，上下滑=旋转沙盘 |

## 三、操作（Station 2 手柄）

- **瞄准**：注视（头看向哪里即选哪里）
- **OK/扳机**：选择
- **触摸板滑动**：剧场内=时间轴/旋转沙盘
- **A**：下一站（引导模式）/ 快进
- **B/返回**：返回上一级
- **Y**：回正视角

## 四、已知限制（见 F:\AR\ISSUES.md）

- AR Lite 无 6DoF/摄像头 → 无手势/图像识别（输入层已抽象，换 Max Pro 可启用）
- 剧场接触瞬间的镜头构图仍可打磨（详见 ISSUES #4）
