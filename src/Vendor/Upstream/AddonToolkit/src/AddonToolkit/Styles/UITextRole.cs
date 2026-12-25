namespace AddonToolkit.Styles;

/// <summary>界面文字的语义用途，由界面风格决定字体、字号、行距、配色与文字标记。</summary>
public enum UITextRole
{
    /// <summary>独立窗口的主标题。</summary>
    Title,

    /// <summary>窗口副标题或标题栏补充说明。</summary>
    Subtitle,

    /// <summary>内容区域的分组或分区标题。</summary>
    Heading,

    /// <summary>内容区域的正文与常规说明。</summary>
    Body,

    /// <summary>次级弱化说明、辅助提示或附属信息。</summary>
    Secondary,

    /// <summary>强调文本、关键数值或状态高亮。</summary>
    Accent,

    /// <summary>常规操作按钮上的文字。</summary>
    Button,

    /// <summary>强调主按钮上的文字。</summary>
    PrimaryButton,

    /// <summary>输入框或数值框中的当前输入文字。</summary>
    Input,

    /// <summary>输入框为空时的占位提示文字。</summary>
    Placeholder
}
