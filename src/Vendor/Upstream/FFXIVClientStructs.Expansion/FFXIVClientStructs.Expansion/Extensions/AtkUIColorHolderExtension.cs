using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.Extensions;

/// <summary>
///     提供针对 <see cref="AtkUIColorHolder" /> 的主题颜色读取扩展方法。
/// </summary>
public static unsafe class AtkUIColorHolderExtension
{
    extension(scoped ref AtkUIColorHolder atkUIColorHolder)
    {
        /// <summary>
        ///     获取当前界面舞台的 <see cref="AtkUIColorHolder" /> 单例指针。
        /// </summary>
        /// <returns>颜色表持有器指针。</returns>
        public static AtkUIColorHolder* Instance() =>
            AtkStage.Instance()->AtkUIColorHolder;

        /// <summary>
        ///     获取指定 UIColor 行号的浮点颜色。
        /// </summary>
        /// <param name="colorID">UIColor 行号。</param>
        /// <param name="useThemeColor">是否按当前界面颜色主题解析；为 <see langword="false" /> 时始终返回默认暗色主题列的颜色。</param>
        /// <returns>各分量范围为零到一的 RGBA 颜色。</returns>
        public Vector4 GetColorVector4(uint colorID, bool useThemeColor = true)
        {
            var color = new ByteColor { RGBA = atkUIColorHolder.GetColor(useThemeColor, colorID) };
            return new Vector4(color.R / 255.0f, color.G / 255.0f, color.B / 255.0f, color.A / 255.0f);
        }

        /// <summary>
        ///     获取指定 UIColor 行号的整数颜色。
        /// </summary>
        /// <param name="colorID">UIColor 行号。</param>
        /// <param name="useThemeColor">是否按当前界面颜色主题解析；为 <see langword="false" /> 时始终返回默认暗色主题列的颜色。</param>
        /// <returns>按游戏原生格式打包的 RGBA 颜色。</returns>
        public uint GetColorUInt(uint colorID, bool useThemeColor = true) =>
            atkUIColorHolder.GetColor(useThemeColor, colorID);

        /// <summary>
        ///     获取指定 UIColor 行号的字节颜色。
        /// </summary>
        /// <param name="colorID">UIColor 行号。</param>
        /// <param name="useThemeColor">是否按当前界面颜色主题解析；为 <see langword="false" /> 时始终返回默认暗色主题列的颜色。</param>
        /// <returns>各分量以字节表示的 RGBA 颜色。</returns>
        public ByteColor GetColorByte(uint colorID, bool useThemeColor = true) =>
            new()
            {
                RGBA = atkUIColorHolder.GetColor(useThemeColor, colorID)
            };
    }
}
