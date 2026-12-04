# CustomXR 资产层规范

本目录是**项目自定义 XR 资产的唯一存放根**。所有可交付的场景内容只允许引用 `Prefabs/` 下的资产。

参考范式：`Assets/Samples/XR Interaction Toolkit/3.3.2/Starter Assets/DemoScene.unity`
（XRI 3.3.2 + PICO Integration 3.4.0 + URP，纯 Action-based 输入，唯一输入资产 `XRI Default Input Actions.inputactions`）

---

## 1. 边界与只读区

**只读，禁止编辑 / 移动 / 删除：**

| 路径 | 原因 |
|---|---|
| `Assets/Samples/XR Interaction Toolkit/3.3.2/**` | Package Manager 导入的官方示例，重装或升级会整体覆盖 |
| `Library/PackageCache/**` | 包缓存，与 Samples 存在重复 GUID |
| `Packages/com.coplaydev.unity-mcp/**` | 嵌入式第三方包 |
| `Packages/com.unity.xr.picoxr/**` | PICO Integration 3.4.0，已作为**嵌入式包**整体纳入工程（原先是 `file:D:/Unity/Hub/Downloads` 的绝对路径引用，2026-11-22 改为自包含，便于分发） |

本目录下的 Prefab Variant **依赖** `Assets/Samples` 中的源 prefab。**升级或重装 Samples 前，必须先备份整个 `Assets/CustomXR`**，否则 13 个变体会同时断链。

---

## 2. 目录职责

| 目录 | 放什么 | 不放什么 |
|---|---|---|
| `Models/Grab|Poke|Teleport|Climb|UI|Environment/` | `.glb` / `.gltf` 源文件，按交互类别归类 | 不放 prefab、不放逻辑脚本 |
| `Prefabs/Grab|Poke|Teleport|Climb|UI/` | 场景可直接引用的 Prefab / Prefab Variant | 不放裸模型 |
| `Materials/` | 从 GLB 提取的独立 `.mat`（URP/Lit） | 不引用 glTF 的 sub-asset 材质 |
| `Textures/` | BaseColor / Normal / Mask 贴图 | — |
| `Audio/` | 交互音效 | — |
| `Animations/` | AnimationClip、AnimatorController | — |
| `Scenes/` | 自建场景（展示场景、资产验证场景） | 不放原样拷贝的 Samples 场景；基于 DemoScene 改的场景必须清空示例内容并改用本目录 Variant |
| `Presets/` | 导入预设、组件预设 | — |
| `Scripts/Editor/` | 导入后处理、资产校验工具 | 不放运行时依赖 |

---

## 3. 交互类别定义

| 类别 | 判定依据 | 交互层（`m_InteractionLayers`） |
|---|---|---|
| **Grab** | `Rigidbody` + `XRGrabInteractable` + `XRGeneralGrabTransformer` | bit0 = `1` |
| **Poke** | `XRSimpleInteractable` + `XRPokeFilter`（+ `XRPokeFollowAffordance`），**无 Rigidbody** | bit0 = `1` |
| **Teleport** | `TeleportationAnchor` / `TeleportationArea`（+ 可选 `XRInteractableSnapVolume`） | bit31 = `2147483648` |
| **Climb** | `ClimbInteractable`（+ `Rigidbody`，挂在 `Handles (Climbable)` 子节点上） | bit0 = `1` |
| **UI** | `Canvas` + `TrackedDeviceGraphicRaycaster` | — |
| **Gaze** | **不是目录**，而是交互物上的 `m_AllowGazeInteraction` / `m_AllowGazeAssistance` 开关 | 随宿主 |

注意：`GltfImporter` 的 `instantiationSettings.Layer` 是 **GameObject Layer**，与 XRI 的 **InteractionLayerMask** 完全无关，不要混淆。

---

## 4. 命名规则

- 目录：PascalCase，按交互类别
- 模型：`<Name>_<Variant>.glb`，PascalCase、ASCII、**不含空格**（例：`Pot_Industrial.glb`、`Wall_Ladder_01.glb`）
- 材质：`M_<Name>.mat`
- 贴图：`T_<Name>_BaseColor / _Normal / _Mask`
- Prefab：与源保持同名（`Torus.prefab` → 变体仍叫 `Torus.prefab`），便于追溯
- 一个 GLB = 一个可交付模型，不要把多个道具打进同一文件

---

## 5. GLB 导入步骤

1. 把 `.glb` 放到 `Models/<类别>/`，等待 Unity 导入
2. `read_console` 检查有无 `glTF import failed` 等错误
3. 选中导入后的材质 → **Extract** 到 `Materials/`，shader 改为 `Universal Render Pipeline/Lit`
4. 按下方「替换锚点」把网格挂到变体的 `Visuals` 层
5. 调整 `*_COL` 子节点的 Collider 尺寸以匹配新模型外包围盒
6. 进 Play Mode 用 XR Device Simulator 验证抓取/按压/传送

### gltfast 6.21.0 的能力边界（实测）

| 项 | 事实 | 应对 |
|---|---|---|
| scaleFactor | **无此选项** | glTF 规范 1 unit = 1 m，按 1:1 导入；尺寸不对请**改源文件**，不要用 `localScale` 掩盖 |
| 朝向 | Y-up / +Z forward，与 Unity 一致 | 源为 Z-up 时在导出阶段修正；不要旋转根节点（会破坏 Rigidbody 惯量与 attach 语义） |
| Read/Write | **无开关**，Mesh 默认 `isReadable=false` | 需要读顶点时在编辑器侧另存 Mesh |
| Generate Colliders | **不会自动生成** | 碰撞体一律手工维护在 `*_COL` 子节点 |
| 材质 | 默认是 glTF/PBR sub-asset | 必须 Extract 成独立 `.mat`，否则重导入丢引用 |

移动端预算建议：单模型 ≤ 20k tris、材质 ≤ 4、贴图 ≤ 2K。

---

## 6. 替换锚点（关键）

不同 prefab 的"可替换网格节点"并不统一，按此表操作：

| Prefab | 替换锚点 | 说明 |
|---|---|---|
| `Grab/Cylinder` `Grab/Torus` `Grab/Pot` `Grab/Blaser` `Grab/Blaser-Long` `Grab/Torus-Cut` | `Visuals` 的 `MeshFilter` + `MeshRenderer` | 根节点保留不动；`Visuals` 原 scale 为 0.25 |
| `Poke/Cube` | `Visuals` | — |
| `Poke/Push Button` | 子节点 `Emergency Stop Plate`、`EmergencyStop` 的 MeshRenderer | **`Visuals` 不要替换**：它是 `XRPokeFollowAffordance` 驱动的按压位移父节点 |
| `Teleport/Teleport Area` | 子节点 `Cube` 的 MeshFilter + MeshRenderer | 无 `Visuals` 节点；Collider 在同一 `Cube` 上，替换后需同步尺寸 |
| `Teleport/Teleport Anchor`、`Teleport/Snap Teleport Anchor` | `Visuals` | Snap 版的 `Snap Volume` 碰撞体不要动 |
| `Climb/Climbing Wall` | 子节点 `Wall` | 把手（`Sphere*`）由 `Handles (Climbable)` 上的 `ClimbInteractable` 管理，不要替换 |
| `Climb/Ladder` | `LeftSide/Cube`、`RightSide/Cube`、`RungSet Bottom|Top/Cylinder*`、`Top Handles (Climbable)/TopLeftBar|TopRightBar` | `ClimbInteractable` 挂在 `Handles (Climbable)` 与 `Top Handles (Climbable)` 子节点上 |

### 批量替换代码模板

```csharp
var root = PrefabUtility.LoadPrefabContents("Assets/CustomXR/Prefabs/Grab/Pot.prefab");
var visuals = root.transform.Find("Visuals");
var mf = visuals.GetComponent<MeshFilter>();
var mr = visuals.GetComponent<MeshRenderer>();

var assets = AssetDatabase.LoadAllAssetsAtPath("Assets/CustomXR/Models/Grab/Pot_Industrial.glb");
Mesh target = null;
for (int i = 0; i < assets.Length; i++) {
    var m = assets[i] as Mesh;
    if (m != null && m.name == "Pot_Industrial_LOD0") { target = m; break; }
}
if (target == null) return "ABORT: 未找到 Mesh sub-asset";

mf.sharedMesh = target;
mr.sharedMaterials = new Material[] {
    AssetDatabase.LoadAssetAtPath<Material>("Assets/CustomXR/Materials/M_PotIndustrial.mat")
};
PrefabUtility.SaveAsPrefabAsset(root, "Assets/CustomXR/Prefabs/Grab/Pot.prefab");
PrefabUtility.UnloadPrefabContents(root);
```

---

## 7. 必须保留的结构（红线）

改模型时以下任一项被破坏，交互会失效：

1. **≥ 1 个 Collider**：Grab 类的 `m_Colliders` 在源里是空数组（运行时自动收集子级 Collider），**不要手工填入**
2. **`Visuals` 节点及其 `MeshRenderer`**：`HighlightInteractionAffordance` 的 `m_Renderer` 与 `XRGrabInteractable.m_PredictedVisualsTransform` 依赖该对象
3. **Affordance 嵌套 prefab**：`Highlight Interaction Affordance` / `Color Affordance` 不可删
4. **Grab 三件套**：`Rigidbody` + `XRGrabInteractable` + `XRGeneralGrabTransformer`
5. **交互层数值**：Grab/Climb/Poke = `1`，Teleport = `2147483648`
6. **动态抓取物 Collider 必须 `convex = true`**（有 Rigidbody 时非凸 MeshCollider 非法）
7. **Blaser / Blaser-Long 的 `Attach Transform`**：换模型后需按新握持点重设 local pos/rot

---

## 8. 变体与断链

- 本目录 13 个 prefab 均为 **Prefab Variant**，源指向 `Assets/Samples/.../DemoSceneAssets/Prefabs/**`
- 判断方式：Prefab 模式标题栏显示 `<Name> (Variant)`；代码 `PrefabUtility.GetPrefabAssetType(asset) == PrefabAssetType.Variant`
- **断链症状**：Inspector 顶部显示 `Missing (Prefab)`；控制台出现 `Prefab has a missing script`
- **修复**：还原 Samples 目录后再次导入变体；无法还原时只能删除变体并重建

---

## 9. 禁止事项

- 不修改 `Assets/Samples/**`（包括其中的 prefab、材质、模型、场景）
- 不把 Samples 里的 prefab **复制**进本目录充当变体（会丢失继承关系，应用 Variant）
- 不在 Variant 里解包（Unpack）源 prefab
- 不删除源中存在的组件或子对象
- 不用 `localScale` 修正模型尺寸、不旋转根节点
- 不在运行时修改共享材质（会污染所有实例）

---

## 10. 展示场景 `Scenes/CustomXR_Showroom.unity`

由 `DemoScene.unity` 复制改造而来，采用同一套运行时范式，但可交互物**全部来自本目录的 13 个 Variant**。

**场景构成（6 个根对象）**

| 根对象 | 来源 | 说明 |
|---|---|---|
| `XR Origin (XR Rig)` | Samples prefab 实例（只读引用） | 手部/控制器、Near-Far、Poke、Teleport 交互器全在其中 |
| `XR Interaction Manager` | 场景内联 | 保留 DemoScene 原配置 |
| `EventSystem` | 场景内联 | 保留 XRUIInputModule + InputSystemUIInputModule 原配置 |
| `Teleportation Environment` | Samples prefab 实例（只读引用） | 提供 10×10 地板、传送区/非传送区、5 个传送锚点 |
| `Directional Light` | 从 Demo Environment 提出 | 保留原旋转 (50, 330, 0) |
| `CustomXR Showroom` | 场景内联容器 | 13 个 Variant 实例 |
| `CustomXR UI` | 场景内联容器 | 下挂 `ItemInfo Panel` 实例（`Prefabs/UI/ItemInfo Panel.prefab`），即点击道具弹出的信息面板 |

**摆位（世界坐标，地面 y=0.125）**

| 排 | Z | X 位置 | 内容 |
|---|---|---|---|
| 抓取排 | 2.20 | -3.0 / -1.8 / -0.6 / 0.6 / 1.8 / 3.0 | Cylinder、Torus、Pot、Blaser、Blaser-Long、Torus-Cut |
| 点按+传送排 | 3.60 | -2.4 / -1.2 / 0 / 1.2 / 2.4 | Push Button、Cube、Teleport Anchor、Snap Teleport Anchor、Teleport Area |
| 攀爬区 | 4.40 | -2.6 / 2.8 | Climbing Wall、Ladder |

**已从场景移除的示例内容**：`Demo Environment`（含 4 张展桌与说明面板）、`Interactables Sample`、`Poke Interactions Sample`、`Far Grab Samples`、`Climb Sample`、`Gaze Interactables`、`UI Sample`。它们都只是本场景的实例，`Assets/Samples` 中的原始资源未被改动。

**注意：实例级缩放。** DemoScene 里这些小道具靠实例缩放放大显示，Variant 默认是 1 倍，所以在场景里按「视觉最大边 ≈ 0.45–0.55 m」做了实例缩放（Climb 保持真实尺寸 3 m 墙 / 4 m 梯，Teleport Area 缩至 1.4×0.7 m）。这是**实例上的 localScale 覆盖**，不写回 prefab；替换模型后如果尺寸不合适，请改 GLB 导出单位，或只调 `Visuals` 子节点的缩放。

---

## 11. 道具信息面板（点击弹 UI）

`Assets/CustomXR/Scenes/CustomXR_Showroom.unity` 现在兼作**项目基础开发场景**，自带「选中道具 → 弹出信息面板」的交互。

**组成**

| 资产 / 脚本 | 职责 |
|---|---|
| `Prefabs/UI/ItemInfo Panel.prefab` | 全场共享的一块 World Space 画布（Canvas + CanvasGroup + 标题 + 强调线 + 正文），不含 GraphicRaycaster，纯展示、不挡射线 |
| `Scripts/XRItemInfo.cs` | 挂在**每个道具**上，保存 标题 / 分类 / 说明 / 操作 四项文案，监听该道具的交互事件 |
| `Scripts/XRInfoPanel.cs` | 面板控制器：负责摆位、朝向、淡入淡出；`Instance` 单例，全场只此一块 |
| `Scripts/Editor/CustomXRSceneTools.cs` | 编辑器工具，菜单 **Tools/CustomXR/Rebuild Item Info UI**，重建面板 prefab + 批量写入 13 个道具的文案 |

**触发时机**

`selectEntered`（抓取 / 点按按钮 / 选中传送锚点）与 `activated`（扳机激活）。勾选 `XRItemInfo.showOnHover` 可改为悬停即显示。

**摆位规则**（`XRInfoPanel` 上可调）

- 位置：道具中心沿「道具 → 使用者」水平方向偏移 `Radius + surfaceGap`（默认 0.34 m），形成面板浮在道具与使用者之间的效果
- 高度：面板中心夹在 `minHeight`(1.02) ~ `maxHeight`(1.78) m，避免小道具贴地、攀爬墙冲出视野
- 朝向：每帧 `LookRotation(面板位置 - 相机位置)`，始终正面朝向使用者；位置做指数平滑跟随，抓取移动时不抖
- 收起：松开后 `hideDelay`(1.8 s) 淡出；与使用者距离超过 `maxDistance`(4.5 m) 立即收起（传送后不会留在原地）
- 半径来源：`XRItemInfo` 用**仅 MeshRenderer** 的包围盒估算，避免高亮/指针渲染器把包围盒撑大

**中文字体**：面板 prefab 里存的是内置 `LegacyRuntime.ttf`（可序列化），运行时 `XRInfoPanel` 会检测字形并用 `Font.CreateDynamicFontFromOSFont` 换成系统 CJK 字体（Microsoft YaHei UI / PingFang SC / Noto Sans CJK SC / Source Han Sans CN / Droid Sans Fallback），换不到则保持内置字体。这样 Windows 编辑器与 Android 头显都不会出现方块字。

**给新道具加信息**：挂 `XRItemInfo`，填四项文案即可（`radiusOverride` 填 0 表示自动测量）。若要批量维护，把条目加进 `CustomXRSceneTools.Contents` 再跑一次菜单命令。

---

## 12. 变更记录

| 日期 | 变更 | 说明 |
|---|---|---|
| 2026-11-20 | 初始化目录结构 + 13 个 Prefab Variant | 基于 XRI 3.3.2 Starter Assets，未修改任何 Samples 文件 |
| 2026-11-20 | 新增 `Scenes/CustomXR_Showroom.unity` | 由 DemoScene 复制改造：保留 XR Rig / 交互管理器 / EventSystem / 传送地板，清空示例容器，摆放 13 个 Variant |
| 2026-11-22 | 新增道具信息面板，场景升级为基础开发场景 | 新增 `Prefabs/UI/ItemInfo Panel.prefab`、`Scripts/XRItemInfo.cs`、`Scripts/XRInfoPanel.cs`、`Scripts/Editor/CustomXRSceneTools.cs`；13 个道具全部挂 `XRItemInfo` 并写入文案；场景新增 `CustomXR UI` 根对象 |
| 2026-11-22 | 手柄位姿修复配套 | XR Origin 上禁用 `XRInputModalityManager`（PICO 手部追踪会把手柄节点 SetActive(false)）；新增 `Scripts/XRLegacyPoseFallback.cs`，OpenXR 位姿未进 InputSystem 时用 legacy XR 位姿兜底 |
| 2026-11-22 | 工程自包含化（用于分发给学生） | PICO SDK 由 `file:D:/Unity/Hub/Downloads` 改为嵌入式 `Packages/com.unity.xr.picoxr`；`manifest.json` 显式锁定 `com.unity.xr.interaction.toolkit: 3.3.2`（原先只是 PICO SDK 的间接依赖，重解析会掉到 2.0.0）；`EditorBuildSettings` 首位场景改为 `CustomXR_Showroom.unity` |
