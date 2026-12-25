using System.Numerics;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Extensions;

internal static unsafe class AtkColorExtension
{
    extension(scoped ref AtkResNode node)
    {
        internal ColorHelpers.HsvaColor ColorHsva
        {
            get => ColorHelpers.RgbaToHsv(node.ColorVector);
            set => node.Color = ColorHelpers.HsvToRgb(value).ToByteColor();
        }

        internal ColorHelpers.HsvaColor AddColorHsva
        {
            get => ColorHelpers.RgbaToHsv(new Vector4(node.AddColor, 1.0f));
            set => node.AddColor = ColorHelpers.HsvToRgb(value).ToVector3();
        }

        internal ColorHelpers.HsvaColor MultiplyColorHsva
        {
            get => ColorHelpers.RgbaToHsv(new Vector4(node.MultiplyColor, 1.0f));
            set => node.MultiplyColor = ColorHelpers.HsvToRgb(value).ToVector3();
        }
    }

    extension(uint color)
    {
        internal Vector4 ToVector4()
        {
            var rgba = new ByteColor { RGBA = color };
            return new Vector4(rgba.R / 255.0f, rgba.G / 255.0f, rgba.B / 255.0f, rgba.A / 255.0f);
        }

        internal Vector4 ReverseToVector4()
        {
            var r = ((color >> 24) & 0xFF) / 255.0f;
            var g = ((color >> 16) & 0xFF) / 255.0f;
            var b = ((color >> 8)  & 0xFF) / 255.0f;
            var a = (color         & 0xFF) / 255.0f;
            return new Vector4(r, g, b, a);
        }
    }

    extension(Vector4 color)
    {
        internal Vector3 ToVector3() =>
            new(color.X, color.Y, color.Z);

        internal Vector4 Invert() =>
            color with
            {
                X = 1.0f - color.X,
                Y = 1.0f - color.Y,
                Z = 1.0f - color.Z
            };

        internal ByteColor ToByteColor() =>
            new()
            {
                R = (byte)Math.Clamp(color.X * 255.0f, 0.0f, 255.0f),
                G = (byte)Math.Clamp(color.Y * 255.0f, 0.0f, 255.0f),
                B = (byte)Math.Clamp(color.Z * 255.0f, 0.0f, 255.0f),
                A = (byte)Math.Clamp(color.W * 255.0f, 0.0f, 255.0f)
            };

        internal uint ToUInt() =>
            color.ToByteColor().RGBA;
    }

    extension(ByteColor color)
    {
        internal Vector4 ToVector4() =>
            new(color.R / 255.0f, color.G / 255.0f, color.B / 255.0f, color.A / 255.0f);
    }
}
