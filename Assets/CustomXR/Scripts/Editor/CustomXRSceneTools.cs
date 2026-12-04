using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace CustomXR.EditorTools
{
    /// <summary>
    /// CustomXR_Showroom 的场景工具：生成共享的「道具信息面板」prefab，并给展厅里的道具挂上
    /// <see cref="XRItemInfo"/> 与文案。可反复执行，用于把这个场景维护成基础开发场景。
    /// 菜单：Tools/CustomXR/Rebuild Item Info UI
    /// </summary>
    public static class CustomXRSceneTools
    {
        private const string PanelPrefabPath = "Assets/CustomXR/Prefabs/UI/ItemInfo Panel.prefab";
        private const string UiRootName = "CustomXR UI";
        private const string ShowroomRootName = "CustomXR Showroom";

        private struct ItemContent
        {
            public string ObjectName;
            public string Title;
            public string Category;
            public string Description;
            public string Usage;

            public ItemContent(string objectName, string title, string category, string description, string usage)
            {
                ObjectName = objectName;
                Title = title;
                Category = category;
                Description = description;
                Usage = usage;
            }
        }

        private static readonly ItemContent[] Contents =
        {
            new ItemContent("Cylinder", "圆柱", "抓取 · Grab",
                "最基础的抓取道具。Rigidbody + XRGrabInteractable 的标准组合，用来验证抓取手感与碰撞表现。",
                "握住扳机抓取，松开释放。"),
            new ItemContent("Torus", "圆环", "抓取 · Grab",
                "薄壁环形道具，带 XRGeneralGrabTransformer，可验证双手旋转与缩放。",
                "单手或双手抓取，双手拉开改变尺寸。"),
            new ItemContent("Pot", "陶罐", "抓取 · Grab",
                "体积较大的实体道具，用来检查抓取时的手部穿插、碰撞体贴合与重心表现。",
                "握住扳机抓取，可双手托举。"),
            new ItemContent("Blaser", "短枪", "抓取 · Grab",
                "长条握持型道具，适合作为工具、武器类交互的起点。",
                "抓取后自由调整朝向，验证握持姿态。"),
            new ItemContent("Blaser-Long", "长枪", "抓取 · Grab",
                "加长版握持道具，用来检查长物体抓取时的抓取点与旋转手感。",
                "单手或双手持握并旋转。"),
            new ItemContent("Torus-Cut", "剖切圆环", "抓取 · Grab",
                "半开放环形道具，碰撞体形状不规整，适合验证复杂形状的抓取稳定性。",
                "抓取、抛掷，观察碰撞反馈。"),
            new ItemContent("Push Button", "点按按钮", "点按 · Poke",
                "3D 按钮，靠手指或手柄前端直接插入触发，不需要按扳机。点一下就会弹出这块信息面板。",
                "用手指或手柄前端插入按钮区域按压。"),
            new ItemContent("Cube", "点按方块", "点按 · Poke",
                "点按方块，是 XRSimpleInteractable + Poke 交互层的最小实现。",
                "手指插入方块表面即可触发。"),
            new ItemContent("Teleport Anchor", "传送锚点", "传送 · Teleport",
                "基础传送点，射线指向后按扳机即可瞬移到锚点位置。",
                "用传送射线指向锚点，按扳机传送。"),
            new ItemContent("Snap Teleport Anchor", "吸附传送锚点", "传送 · Teleport",
                "带 Snap Volume 的传送点，落点靠近时会自动吸附到锚点中心，适合精确落位。",
                "射线指向锚点附近，按扳机传送。"),
            new ItemContent("Teleport Area", "传送区域", "传送 · Teleport",
                "自由传送区域，可以在这块地板范围内任意选点落地。",
                "射线指向区域内任意位置并按下扳机。"),
            new ItemContent("Climbing Wall", "攀爬墙", "攀爬 · Climb",
                "可攀爬墙体，抓住墙面后移动手柄就能带动身体移动。",
                "按住扳机抓住墙面，移动手柄攀爬。"),
            new ItemContent("Ladder", "梯子", "攀爬 · Climb",
                "逐级抓握向上攀爬的梯子，用来验证连续抓取之间的切换。",
                "交替抓握横档向上移动。"),
        };

        [MenuItem("Tools/CustomXR/Rebuild Item Info UI")]
        public static void RebuildAll()
        {
            BuildPanelPrefab();
            PlacePanelInScene();
            ApplyItemContent();

            var scene = SceneManager.GetActiveScene();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();

            Debug.Log("[CustomXR] 道具信息面板已重建，13 个道具文案已刷新，场景已保存。");
        }

        // ---------------- 面板 prefab ----------------

        private static void BuildPanelPrefab()
        {
            var folder = System.IO.Path.GetDirectoryName(PanelPrefabPath);
            if (!AssetDatabase.IsValidFolder(folder))
            {
                // Assets/CustomXR/Prefabs/UI 理论上已存在，缺失时补建
                var parent = System.IO.Path.GetDirectoryName(folder).Replace('\\', '/');
                var leaf = System.IO.Path.GetFileName(folder);
                if (!AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.CreateFolder(parent, leaf);
            }

            var root = CreatePanelHierarchy();

            PrefabUtility.SaveAsPrefabAsset(root, PanelPrefabPath);
            Object.DestroyImmediate(root);

            AssetDatabase.ImportAsset(PanelPrefabPath, ImportAssetOptions.ForceUpdate);
            Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
        }

        private static GameObject CreatePanelHierarchy()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");

            var root = new GameObject("ItemInfo Panel", typeof(RectTransform));
            root.layer = LayerMask.NameToLayer("UI");

            var rect = root.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(640f, 380f);
            rect.localScale = new Vector3(0.001f, 0.001f, 0.001f);
            rect.localPosition = new Vector3(0f, 1.45f, 2f);

            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 20;

            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;
            scaler.referencePixelsPerUnit = 100f;
            scaler.dynamicPixelsPerUnit = 12f;

            var group = root.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;

            // 底板
            var frame = CreateChild<Image>(root.transform, "Frame", font, rounded);
            Stretch(frame.rectTransform);
            frame.sprite = rounded;
            frame.type = Image.Type.Sliced;
            frame.pixelsPerUnitMultiplier = 1.6f;
            frame.color = new Color(0.043f, 0.063f, 0.106f, 0.94f);

            // 标题
            var title = CreateChild<Text>(root.transform, "Title", font, rounded);
            var titleRect = title.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.sizeDelta = new Vector2(-64f, 62f);
            titleRect.anchoredPosition = new Vector2(0f, -26f);
            title.font = font;
            title.fontSize = 34;
            title.fontStyle = FontStyle.Bold;
            title.color = new Color(0.95f, 0.97f, 1f, 1f);
            title.alignment = TextAnchor.MiddleLeft;
            title.text = "道具名称";

            // 标题下的强调线
            var accent = CreateChild<Image>(root.transform, "Accent", font, rounded);
            var accentRect = accent.rectTransform;
            accentRect.anchorMin = new Vector2(0f, 1f);
            accentRect.anchorMax = new Vector2(1f, 1f);
            accentRect.pivot = new Vector2(0.5f, 1f);
            accentRect.sizeDelta = new Vector2(-64f, 2f);
            accentRect.anchoredPosition = new Vector2(0f, -96f);
            accent.color = new Color(0.31f, 0.82f, 1f, 0.85f);

            // 正文
            var body = CreateChild<Text>(root.transform, "Body", font, rounded);
            var bodyRect = body.rectTransform;
            bodyRect.anchorMin = Vector2.zero;
            bodyRect.anchorMax = Vector2.one;
            bodyRect.offsetMin = new Vector2(32f, 28f);
            bodyRect.offsetMax = new Vector2(-32f, -116f);
            body.font = font;
            body.fontSize = 22;
            body.lineSpacing = 1.18f;
            body.color = new Color(0.82f, 0.87f, 0.93f, 1f);
            body.alignment = TextAnchor.UpperLeft;
            body.horizontalOverflow = HorizontalWrapMode.Wrap;
            body.verticalOverflow = VerticalWrapMode.Overflow;
            body.supportRichText = true;
            body.text = "分类\n\n说明文字\n\n操作提示";

            // 组件接线
            var panel = root.AddComponent<XRInfoPanel>();
            var so = new SerializedObject(panel);
            so.FindProperty("canvas").objectReferenceValue = canvas;
            so.FindProperty("group").objectReferenceValue = group;
            so.FindProperty("titleText").objectReferenceValue = title;
            so.FindProperty("bodyText").objectReferenceValue = body;
            so.ApplyModifiedPropertiesWithoutUndo();

            return root;
        }

        private static T CreateChild<T>(Transform parent, string name, Font font, Sprite sprite) where T : Graphic
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.localScale = Vector3.one;
            rect.localPosition = Vector3.zero;
            return go.AddComponent<T>();
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
        }

        // ---------------- 放进场景 ----------------

        private static void PlacePanelInScene()
        {
            var scene = SceneManager.GetActiveScene();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            if (prefab == null)
            {
                Debug.LogError("[CustomXR] 找不到面板 prefab：" + PanelPrefabPath);
                return;
            }

            var existingRoot = GameObject.Find(UiRootName);
            if (existingRoot != null)
                Object.DestroyImmediate(existingRoot);

            var uiRoot = new GameObject(UiRootName);
            SceneManager.MoveGameObjectToScene(uiRoot, scene);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, uiRoot.transform);
            instance.name = "ItemInfo Panel";
            instance.transform.localPosition = new Vector3(0f, 1.45f, 2f);
            instance.transform.localRotation = Quaternion.identity;

            var group = instance.GetComponent<CanvasGroup>();
            if (group != null)
                group.alpha = 0f;
        }

        // ---------------- 道具文案 ----------------

        private static void ApplyItemContent()
        {
            var showroom = GameObject.Find(ShowroomRootName);
            if (showroom == null)
            {
                Debug.LogError("[CustomXR] 找不到容器：" + ShowroomRootName);
                return;
            }

            var applied = 0;
            foreach (var content in Contents)
            {
                var target = showroom.transform.Find(content.ObjectName);
                if (target == null)
                {
                    Debug.LogWarning("[CustomXR] 场景里找不到道具：" + content.ObjectName);
                    continue;
                }

                var info = target.GetComponent<XRItemInfo>();
                if (info == null)
                    info = target.gameObject.AddComponent<XRItemInfo>();

                info.EditorSetContent(content.Title, content.Category, content.Description, content.Usage);
                EditorUtility.SetDirty(info);
                applied++;
            }

            Debug.Log("[CustomXR] 已写入 " + applied + " 个道具的信息文案。");
        }
    }
}
