using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.Extensions;

/// <summary>
///     提供针对 <see cref="AtkEventData" /> 的鼠标按键、修饰键与滚轮状态读取扩展属性。
/// </summary>
public static unsafe class AtkEventDataExtension
{
    extension
    (
        scoped in AtkEventData data
    )
    {
        /// <summary>
        ///     获取当前事件是否为鼠标左键点击。
        /// </summary>
        public bool IsLeftClick => data.MouseData.ButtonId is 0;

        /// <summary>
        ///     获取当前事件是否为鼠标右键点击。
        /// </summary>
        public bool IsRightClick => data.MouseData.ButtonId is 1;

        /// <summary>
        ///     获取当前事件是否未按下任何修饰键。
        /// </summary>
        public bool IsNoModifier => data.MouseData.Modifier is 0;

        /// <summary>
        ///     获取当前事件期间是否按住 Alt 键。
        /// </summary>
        public bool IsAltHeld => data.MouseData.Modifier.HasFlag(ModifierFlag.Alt);

        /// <summary>
        ///     获取当前事件期间是否按住 Ctrl 键。
        /// </summary>
        public bool IsControlHeld => data.MouseData.Modifier.HasFlag(ModifierFlag.Ctrl);

        /// <summary>
        ///     获取当前事件期间是否按住 Shift 键。
        /// </summary>
        public bool IsShiftHeld => data.MouseData.Modifier.HasFlag(ModifierFlag.Shift);

        /// <summary>
        ///     获取当前事件是否处于拖拽状态。
        /// </summary>
        public bool IsDragging => data.MouseData.Modifier.HasFlag(ModifierFlag.Dragging);

        /// <summary>
        ///     获取当前事件是否为滚轮向上滚动。
        /// </summary>
        public bool IsScrollUp => data.MouseData.WheelDirection >= 1;

        /// <summary>
        ///     获取当前事件是否为滚轮向下滚动。
        /// </summary>
        public bool IsScrollDown => data.MouseData.WheelDirection <= -1;

        /// <summary>
        ///     获取当前事件记录的鼠标屏幕坐标。
        /// </summary>
        public Vector2 MousePosition => new(data.MouseData.PosX, data.MouseData.PosY);

        /// <summary>
        ///     获取当前鼠标滚轮事件的有符号滚动量，正数表示向上，负数表示向下。
        /// </summary>
        public int ScrollValue => data.MouseData.WheelDirection;
    }
}
