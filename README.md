# 广济桥 VR（Guangji Bridge VR）

潮州广济桥（湘子桥）的 VR 沉浸式体验工程。以「桥」为线索串起若干民俗互动：算命、卖酒、浮桥铺板、闲谈、杂货铺、画师、排队人物。

> Unity **6000.3.16f1** ｜ URP 17.3 ｜ XR Interaction Toolkit 3.3.2 ｜ OpenXR + PICO 串流/一体机

---

## 环境要求

| 项 | 要求 |
|---|---|
| Unity | **6000.3.16f1**（建议严格同版本，避免序列化差异） |
| 平台 | Windows 10/11 x64（编辑器） |
| 设备 | PICO 头显（USB 调试 或 PICO Connect 串流）；无头显时用 XR Device Simulator |
| 打包 | Android Build Support + OpenJDK + Android SDK/NDK |

PICO SDK 已内嵌在 `Packages/com.unity.xr.picoxr/`，无需另配。

---

## ⚠️ 素材不在仓库里

本仓库**只托管工程与代码**，模型、贴图、音频、视频等美术素材均未提交（体积过大）。clone 之后工程能打开、脚本能编译，但资源会大面积显示 missing，属正常现象。

需要把素材放回下列位置（`.meta` 已随仓库保留，路径和文件名对上即可自动恢复引用，无需重新绑定）：

```
Assets/CustomXR/Models/                       各交互的 fbx / glb
Assets/CustomXR/Interactions/*/Models/        Zahuopu、Huashi、Paidui、Chaguan、Talking…
Assets/CustomXR/Interactions/*/Textures/
Assets/CustomXR/Interactions/*/Audio/         语音 mp3
Assets/CustomXR/Interactions/Puqiao/Video/    浮桥开场 CG
Assets/CustomXR/{Textures,Water,Terrain,Fonts}/
Assets/BretwaldaGames/                        第三方中式建筑素材包
```

被 `.gitignore` 排除的扩展名：

```
fbx tga psd glb gltf cubemap tif exr hdr png jpg jpeg mp3 wav ogg mp4 mov ttf otf apk pdb
```

> 素材目前是**单点存储**，务必自行备份到网盘或移动硬盘。

---

## 打开与运行

1. Unity Hub → Add project from disk → 选中本目录，用 6000.3.16f1 打开
2. 首次导入需联网拉取 registry 包，5～15 分钟
3. 打开主场景：

```
Assets/CustomXR/Scenes/GJQ_Minguo.unity
```

4. 无头显时开 `Window > XR > XR Device Simulator` 模拟手柄；测试移动请移 `XR Origin (XR Rig)`，**不要动 Main Camera 的 localPosition**（必须保持 `(0,0,0)`）

---

## 目录结构

```
Assets/CustomXR/
├─ Scenes/GJQ_Minguo.unity        主场景（民国广济桥）
├─ Interactions/                  按主题分包，每个含 Scripts/Prefabs/Materials/Textures/Audio/Data
│   ├─ Suanming/    算命名
│   ├─ Maijiu/      卖酒（腰间酒葫芦）
│   ├─ Puqiao/      浮桥铺板 + 开场 CG + 船夫
│   ├─ Talking/     闲谈居民
│   ├─ Chaguan/     茶馆老板送酒
│   ├─ Zahuopu/     杂货铺老板
│   ├─ Huashi/      画师递画
│   └─ Paidui/      排队人物
├─ Models/  Prefabs/  Materials/  Textures/  Audio/  Animations/  Shaders/
└─ Scripts/  Editor/

Docs/          设计与流程文档（浮桥位姿、开场流程、铺板交互等）
Tools/         辅助脚本（Python 位姿烘焙等）
```

---

## 主要玩法

| 模块 | 触发方式 | 关键行为 |
|---|---|---|
| 浮桥开场 | 走到桥头触发盒 | 船夫喊话 → 播 CG 影片 → 邀你铺板 |
| 浮桥铺板 | 抓取 `QIAOBAN_1~9` | 缺口 ghost 提示，松手吸附锁定，9 组铺满撤空气墙 |
| 卖酒 | 与酒保交互 | 腰间取葫芦递出 |
| 杂货铺 | 进店 6 m | 老板起身招呼 → 铁牛图渐显 → 获得道具 |
| 画师 | 进 6 m → 点「递画」 | 画像淡入停留 3 s 后淡出，语音继续 |

更细的交互时序见 `Docs/` 下各文档。

---

## 打包到 PICO

1. `File > Build Profiles` → 切 **Android**
2. Player Settings 设包名、最低 API 29
3. XR Plug-in Management → Android 页签勾选 **PICO**
4. 头显开开发者模式，USB 连接，`Build And Run`

---

## 版本管理说明

- 分支 `main`，Unity 生成目录（`Library`、`Temp`、`Logs`、`UserSettings`）与 `Backup`、`Screenshots` 已被忽略
- `.gitattributes` 为 Unity YAML 指定了 `merge=unityyamlmerge`，**clone 到新机器需重配合并驱动**，否则场景/预制体冲突时无法智能合并：

```bash
git config merge.unityyamlmerge.driver "'C:/Program Files/Unity/Hub/Editor/6000.3.16f1/Editor/Data/Tools/UnityYAMLMerge.exe' merge -h -p --force --fallback none %O %B %A %A"
```

日常提交：

```bash
git add -A && git commit -m "改动说明" && git push
```
