using System;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 一行字幕。时间以对应音频片段的起始为 0 点。
    /// </summary>
    [Serializable]
    public struct SubtitleLine
    {
        [Tooltip("相对音频开头的显示时间（秒）")]
        public float start;

        [Tooltip("相对音频开头的结束时间（秒），留 0 表示延续到下一行")]
        public float end;

        [TextArea(1, 3)]
        public string text;
    }
}
