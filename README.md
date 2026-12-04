# CustomXR 基础范式工程

一套可直接运行、可直接改的 XR 交互教学工程。基于 **XR Interaction Toolkit 3.3.2 + PICO Integration 3.4.0 + URP**，用一块展厅场景演示四类基础交互（抓取 / 点按 / 传送 / 攀爬）与「点击道具弹信息面板」。

> 版本：v1.0（2026-11-22）｜Unity 6000.3.28f1

---

## 1. 环境要求

| 项 | 要求 |
|---|---|
| Unity 版本 | **6000.3.28f1**（必须同版本或更高 6000.3.x，用 Hub 安装） |
| 操作系统 | Windows 10/11 x64（工程内 PICO SDK 含 Windows 平台插件） |
| 磁盘 | 首次导入后工程约 **3–5 GB**（含 Library 缓存），请留足空间 |
| 网络 | 首次打开需联网，Unity 要下载 registry 包（XRI、OpenXR、URP 等，约 200–400 MB） |
| 真机运行 | Android Build Support + OpenJDK + Android SDK & NDK（Unity Hub 里勾选安装） |

**PICO Integration SDK 3.4.0 已内嵌**在 `Packages/com.unity.xr.picoxr/`，不需要你另外下载或配置路径。

---

## 2. 打开工程

1. Unity Hub → **Add** → **Add project from disk** → 选中本文件夹
2. 用 **6000.3.28f1** 打开（Hub 里可能提示版本不一致，选已安装的 6000.3.x 即可，但建议严格同版本）
3. 首次导入会编译包、导入官方示例，**5–15 分钟**属正常，期间不要中断
4. 导入完成后打开场景：

```
Assets/CustomXR/Scenes/CustomXR_Showroom.unity
```

该场景已排在 **Build Settings 第 0 位**，打包时默认就是它。若编辑器没自动打开，手动双击即可。

**运行前建议**：没有头显时，用 `Window > XR > XR Device Simulator` 在编辑器里模拟手柄（左键/右键分别控制左右手，WASD 移动）。

---

## 3. 场景里有什么

6 个根对象，一层层看就懂了：

| 根对象 | 作用 |
|---|---|
| `XR Origin (XR Rig)` | XR 玩家本体。头显、左右手柄、近/远抓取、Poke、传送射线这些交互器全在里面 |
| `XR Interaction Manager` | 交互总调度，全场景只能有一个 |
| `EventSystem` | UI 输入（XRUIInputModule + InputSystemUIInputModule） |
| `Teleportation Environment` | 10×10 地板 + 传送区 + 5 个传送锚点 |
| `Directional Light` | 方向光 |
| `CustomXR Showroom` | **13 个可交互道具**，就是你要改的东西 |
| `CustomXR UI` | 信息面板实例（`ItemInfo Panel`） |

13 个道具分三排摆放：

- **抓取排**（z=2.20）：Cylinder、Torus、Pot、Blaser、Blaser-Long、Torus-Cut
- **点按 + 传送排**（z=3.60）：Push Button、Cube、Teleport Anchor、Snap Teleport Anchor、Teleport Area
- **攀爬区**（z=4.40）：Climbing Wall、Ladder

每个道具上都挂了 `XRItemInfo` 组件，填了标题 / 分类 / 说明 / 操作四项文案。**选中（抓取、按压、选中传送锚点）就会弹出信息面板**，面板出现在道具朝你这一侧，跟随移动，松手 1.8 秒后淡出。

---

## 4. 目录导览

```
Assets/CustomXR/          ← 你自己的一切资产都放这里
├─ Models/{Grab,Poke,Teleport,Climb,UI,Environment}/    .glb 源模型，按交互类别归
├─ Prefabs/{Grab,Poke,Teleport,Climb,UI}/              场景引用的 Prefab / Variant
├─ Materials/  Textures/  Audio/  Animations/  Presets/
├─ Scenes/CustomXR_Showroom.unity                      基础开发场景
├─ Scripts/          XRItemInfo.cs / XRInfoPanel.cs / XRLegacyPoseFallback.cs
├─ Scripts/Editor/   CustomXRSceneTools.cs（批量重建面板与文案）
└─ README.md         ★ 资产层规范，动手前务必读一遍
```

**只读区（不要改，升级包会整体覆盖）**

- `Assets/Samples/XR Interaction Toolkit/3.3.2/**` —— 官方示例，13 个 Variant 的源 prefab 在这里
- `Packages/com.unity.xr.picoxr/**` —— PICO SDK
- `Packages/com.coplaydev.unity-mcp/**` —— 附带的可选工具（AI 编辑器桥接），用不到可以完全无视

⚠️ **13 个 Prefab 都是 Variant（变体），继承自官方示例。** 别在变体上 Unpack，也别删源里的组件，否则交互直接失效。

---

## 5. 四类交互的骨架（照着改就行）

| 类别 | 必备组件 | 交互层 `m_InteractionLayers` | 有无 Rigidbody |
|---|---|---|---|
| **Grab 抓取** | `XRGrabInteractable` + `XRGeneralGrabTransformer` + `XRGrabInteractable` 同节点 `Rigidbody` | `1` | 有 |
| **Poke 点按** | `XRSimpleInteractable` + `XRPokeFilter`(+`XRPokeFollowAffordance`) | `1` | 无 |
| **Teleport 传送** | `TeleportationAnchor` / `TeleportationArea` | `2147483648` | 无 |
| **Climb 攀爬** | `ClimbInteractable`（挂在 `Handles (Climbable)` 子节点） | `1` | 有 |

统一的三层结构（照抄现有 Prefab 最省事）：

```
道具根节点      Rigidbody + XRGrabInteractable + XRGeneralGrabTransformer
├─ Visuals      MeshFilter + MeshRenderer     ← 换模型只动这里
├─ <Name>_COL   Collider                      ← 碰撞体单独一个子节点
└─ Highlight Interaction Affordance（嵌套 prefab，别删）
```

几个容易踩的坑：

- `m_Colliders` 在源里是**空数组**，运行时自动收集子级 Collider，**不要手工填**
- 有 Rigidbody 时 Collider 必须 `convex = true`
- `Visuals` 节点不能删：高亮的 `m_Renderer` 和抓取的 `m_PredictedVisualsTransform` 都指着它
- 交互层数值写错 = 射线/手完全没反应，这是最高频的"失效"原因

---

## 6. 第一个练习：换成自己的模型

1. 把 `.glb` 放进 `Models/<类别>/`，等 Unity 导入（看 Console 有没有 `glTF import failed`）
2. 材质的 shader 改成 `Universal Render Pipeline/Lit`，Extract 成独立 `.mat` 放到 `Materials/`
3. 把网格挂到目标 Prefab 的 `Visuals`（不同 Prefab 的替换锚点不一样，见 `Assets/CustomXR/README.md` 第 6 节表格）
4. 调 `*_COL` 子节点 Collider 尺寸，贴合新模型
5. 进 Play Mode 验证抓取 / 按压 / 传送

**尺寸别用 `localScale` 硬拉**：glTF 规范 1 unit = 1 m，尺寸不对请改导出单位或只调 `Visuals` 子节点缩放，根节点缩放会破坏 Rigidbody 惯量与抓取附着。

**给新道具加信息面板**：挂上 `XRItemInfo`，填四项文案即可（`radiusOverride` 填 0 = 自动测量包围盒）。想批量维护，把条目加进 `CustomXRSceneTools.Contents`，再跑菜单 **Tools > CustomXR > Rebuild Item Info UI**。

---

## 7. 打包到 PICO 头显

1. `File > Build Profiles` → 切 **Android**
2. Player Settings：包名（`com.xxx.xxx`）、最低 API 29
3. XR Plug-in Management → Android 页签勾选 **PICO**（场景已配好 PXR Loader）
4. PICO 头显打开开发者模式，USB 连接，`Build And Run`

串流调试（走 PC 端 SteamVR / PICO Connect）也能跑，但注意下面第 8 节的手柄问题。

---

## 8. 已知问题与预设修复

工程里已经内置了两处针对性修复，遇到相关现象先别急着改代码：

**① 手柄按钮正常、但位置不跟手**

两个原因都已处理：
- `XR Origin` 上的 `XRInputModalityManager` **已禁用**。PICO 会同时上报手部追踪，该组件会判定"切到手模式"并把 `Left/Right Controller` 节点 `SetActive(false)`，手柄就彻底不跟踪了。本工程只用 6DoF 手柄，所以关掉它。
- `Scripts/XRLegacyPoseFallback.cs`（挂在 `CustomXR Showroom/XR Pose Fallback`）：某些 OpenXR 运行时下位姿没进 InputSystem（按钮走另一套通道所以正常）。这个脚本检测到原生位姿不可用时，会先禁用 `TrackedPoseDriver`（否则它每帧把零位姿写回去），再用 legacy XR 位姿驱动手柄；原生位姿可用时完全不插手。

**② 中文字显示成方块**

面板运行时会把内置 `LegacyRuntime.ttf` 换成系统 CJK 字体（Microsoft YaHei UI / PingFang SC / Noto Sans CJK SC…）。PC 端正常；打包到 Android 时若仍缺字形，把一份中文 `.ttf` 放进工程并在 `XRInfoPanel` 里指定。

**③ 人掉进地板下面**

场景初值 `XR Origin` y=0.4、地板顶面 y=0.125，靠重力落位。若出现 CharacterController 一直不 grounded 一路下坠，把 `Teleportation Environment` 的地板碰撞体加厚即可（薄碰撞体 + 重力容易隧穿）。

**④ Prefab 显示 `Missing (Prefab)`**

变体断链，通常是重装或升级了 XRI Samples。恢复 `Assets/Samples` 后重新导入变体；无法恢复只能重建。**升级 Samples 前先备份整个 `Assets/CustomXR`。**

---

## 9. 上手顺序建议

1. 先只运行，把 13 个道具都摸一遍，感受四类交互的差别
2. 读 `Assets/CustomXR/README.md` 第 3、5、7 节（类别定义、GLB 导入、红线）
3. 复制一个现成 Prefab 改成自己的道具（比从零搭快得多）
4. 再尝试改 `XRItemInfo` 文案、调 `XRInfoPanel` 的 `surfaceGap` / `minHeight` / `hideDelay` 看面板行为变化
5. 最后才动脚本逻辑

有疑问先看 Console 的红色报错——绝大多数"没反应"都是交互层数值或 Collider 的问题。
