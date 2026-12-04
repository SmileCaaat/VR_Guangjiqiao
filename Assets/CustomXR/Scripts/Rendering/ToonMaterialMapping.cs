using System;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Rendering
{
    /// <summary>
    /// 原始 PBR 材质 ↔ 卡通材质的对照表。批量转换时写入，回滚时查表用。
    /// 存在 Toon 材质同目录下，随工程一起提交。
    /// </summary>
    [CreateAssetMenu(fileName = "ToonMapping", menuName = "CustomXR/Toon Material Mapping")]
    public class ToonMaterialMapping : ScriptableObject
    {
        [Serializable]
        public class Entry
        {
            public Material pbr;
            public Material toon;
        }

        public const string DefaultAssetPath = "Assets/CustomXR/Materials/Toon/ToonMapping.asset";

        public List<Entry> entries = new List<Entry>();

        public Material ToToon(Material pbr)
        {
            if (pbr == null)
            {
                return null;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].pbr == pbr)
                {
                    return entries[i].toon;
                }
            }

            return null;
        }

        public Material ToPbr(Material toon)
        {
            if (toon == null)
            {
                return null;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].toon == toon)
                {
                    return entries[i].pbr;
                }
            }

            return null;
        }

        public void Set(Material pbr, Material toon)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].pbr == pbr)
                {
                    entries[i].toon = toon;
                    return;
                }
            }

            entries.Add(new Entry { pbr = pbr, toon = toon });
        }
    }
}
