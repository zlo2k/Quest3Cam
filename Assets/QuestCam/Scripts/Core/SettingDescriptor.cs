using System;

namespace QuestCam
{
    /// <summary>One row in the settings screen: a label, a list of choices and how to apply one.</summary>
    public struct SettingDescriptor
    {
        public string Label;
        public string[] Options;
        public int Current;
        public Action<int> Apply;
    }
}
