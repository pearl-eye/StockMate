using System.Numerics;
using FFXIVClientStructs.Expansion.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkResNode = FFXIVClientStructs.FFXIV.Component.GUI.AtkResNode;
using AtkUnitBase = FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase;

namespace FFXIVClientStructs.Expansion.Extensions;

/// <summary>
///     提供针对原生界面节点 <see cref="FFXIVClientStructs.FFXIV.Component.GUI.AtkResNode" /> 的几何变换、颜色、可见性与归属界面扩展方法。
/// </summary>
public static unsafe class AtkResNodeExtension
{
    extension
    (
        scoped ref AtkResNode node
    )
    {
        /// <summary>
        ///     获取或设置节点的局部位置，设置时更新节点状态。
        /// </summary>
        public Vector2 Position
        {
            get => new(node.X, node.Y);
            set => node.SetPositionFloat(value.X, value.Y);
        }

        /// <summary>
        ///     获取节点的屏幕位置。
        /// </summary>
        public Vector2 ScreenPosition => new(node.ScreenX, node.ScreenY);

        /// <summary>
        ///     获取或设置节点的局部尺寸，设置时更新节点状态。
        /// </summary>
        public Vector2 Size
        {
            get => new(node.GetWidth(), node.GetHeight());
            set
            {
                node.SetWidth((ushort)value.X);
                node.SetHeight((ushort)value.Y);
            }
        }

        /// <summary>
        ///     获取节点在父节点坐标系中的中心位置。
        /// </summary>
        public Vector2 Center => node.Position + (node.Size / 2.0f);

        /// <summary>
        ///     获取或设置节点的局部缩放，设置时更新节点状态。
        /// </summary>
        public Vector2 Scale
        {
            get => new(node.GetScaleX(), node.GetScaleY());
            set => node.SetScale(value.X, value.Y);
        }

        /// <summary>
        ///     获取或设置节点的旋转角度，单位为度，设置时将角度归入一周范围。
        /// </summary>
        public float RotationDegrees
        {
            get => node.GetRotationDegrees();
            set => node.SetRotationDegrees(value - ((int)(value / 360.0f) * 360.0f));
        }

        /// <summary>
        ///     获取或设置节点的变换原点，设置时更新节点状态。
        /// </summary>
        public Vector2 Origin
        {
            get => new(node.OriginX, node.OriginY);
            set => node.SetOrigin(value.X, value.Y);
        }

        /// <summary>
        ///     获取或设置节点自身的可见状态。
        /// </summary>
        public bool Visible
        {
            get => node.IsVisible();
            set => node.ToggleVisibility(value);
        }

        /// <summary>
        ///     获取或设置节点的 RGBA 颜色，各分量使用归一化数值。
        /// </summary>
        public Vector4 ColorVector
        {
            get => new(node.Color.R / 255.0f, node.Color.G / 255.0f, node.Color.B / 255.0f, node.Color.A / 255.0f);
            set => node.Color = new ByteColor
            {
                R = (byte)Math.Clamp(value.X * 255.0f, 0.0f, 255.0f),
                G = (byte)Math.Clamp(value.Y * 255.0f, 0.0f, 255.0f),
                B = (byte)Math.Clamp(value.Z * 255.0f, 0.0f, 255.0f),
                A = (byte)Math.Clamp(value.W * 255.0f, 0.0f, 255.0f)
            };
        }

        /// <summary>
        ///     获取或设置节点的加算颜色。
        /// </summary>
        /// <remarks>
        ///     各分量使用 0 到 1 之间的归一化数值。
        /// </remarks>
        public Vector3 AddColor
        {
            get => new Vector3(node.AddRed, node.AddGreen, node.AddBlue) / 255.0f;
            set
            {
                node.AddRed   = (short)(value.X * 255);
                node.AddGreen = (short)(value.Y * 255);
                node.AddBlue  = (short)(value.Z * 255);
            }
        }

        /// <summary>
        ///     获取或设置节点的乘算颜色。
        /// </summary>
        /// <remarks>
        ///     各分量使用 0 到 1 之间的归一化数值。
        /// </remarks>
        public Vector3 MultiplyColor
        {
            get => new Vector3(node.MultiplyRed, node.MultiplyGreen, node.MultiplyBlue) / 100.0f;
            set
            {
                node.MultiplyRed   = (byte)(value.X * 100.0f);
                node.MultiplyGreen = (byte)(value.Y * 100.0f);
                node.MultiplyBlue  = (byte)(value.Z * 100.0f);
            }
        }

        /// <summary>
        ///     检查节点自身及全部父节点，获取节点是否实际可见。
        /// </summary>
        public bool IsActuallyVisible
        {
            get
            {
                if (!node.Visible)
                    return false;

                var targetNode = node.ParentNode;

                while (targetNode is not null)
                {
                    if (!targetNode->Visible)
                        return false;
                    targetNode = targetNode->ParentNode;
                }

                return true;
            }
        }

        /// <summary>
        ///     将指定标志加入节点标志集合。
        /// </summary>
        /// <param name="flags">要加入的节点标志集合。</param>
        public void AddNodeFlag
        (
            params ReadOnlySpan<NodeFlags> flags
        )
        {
            foreach (var flag in flags)
                node.NodeFlags |= flag;
        }

        /// <summary>
        ///     从节点标志集合中移除指定标志。
        /// </summary>
        /// <param name="flags">要移除的节点标志集合。</param>
        public void RemoveNodeFlag
        (
            params ReadOnlySpan<NodeFlags> flags
        )
        {
            foreach (var flag in flags)
                node.NodeFlags &= ~flag;
        }

        /// <summary>
        ///     将指定标志加入节点绘制标志集合。
        /// </summary>
        /// <param name="flags">要加入的绘制标志集合。</param>
        public void AddDrawFlag
        (
            params ReadOnlySpan<DrawFlags> flags
        )
        {
            foreach (var flag in flags)
                node.DrawFlags |= (uint)flag;
        }

        /// <summary>
        ///     从节点绘制标志集合中移除指定标志。
        /// </summary>
        /// <param name="flags">要移除的绘制标志集合。</param>
        public void RemoveDrawFlag
        (
            params ReadOnlySpan<DrawFlags> flags
        )
        {
            foreach (var flag in flags)
                node.DrawFlags &= ~(uint)flag;
        }

        /// <summary>
        ///     使用整数坐标检查与节点的碰撞，可选择是否包含边界。
        /// </summary>
        /// <param name="x">水平坐标。</param>
        /// <param name="y">垂直坐标。</param>
        /// <param name="inclusive">是否包含边界。</param>
        /// <returns>命中节点时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool CheckCollision
        (
            short x,
            short y,
            bool  inclusive = true
        )
            => node.CheckCollisionAtCoords(x, y, inclusive);

        /// <summary>
        ///     使用向量坐标检查与节点的碰撞，可选择是否包含边界。
        /// </summary>
        /// <param name="position">目标坐标。</param>
        /// <param name="inclusive">是否包含边界。</param>
        /// <returns>命中节点时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool CheckCollision
        (
            Vector2 position,
            bool    inclusive = true
        )
            => node.CheckCollisionAtCoords((short)position.X, (short)position.Y, inclusive);

        /// <summary>
        ///     使用原生鼠标事件中的坐标检查与节点的碰撞，可选择是否包含边界。
        /// </summary>
        /// <param name="eventData">原生事件数据指针。</param>
        /// <param name="inclusive">是否包含边界。</param>
        /// <returns>命中节点时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool CheckCollision
        (
            AtkEventData* eventData,
            bool          inclusive = true
        )
            => node.CheckCollisionAtCoords(eventData->MouseData.PosX, eventData->MouseData.PosY, inclusive);

        /// <summary>
        ///     覆写节点时间线中的位置关键帧并将节点定位到指定坐标。
        /// </summary>
        /// <param name="x">目标水平坐标。</param>
        /// <param name="y">目标垂直坐标。</param>
        /// <remarks>
        ///     会自动覆写节点本身设置位置的时间线，对于很多界面很有效。
        /// </remarks>
        public void SetFixedPosition
        (
            float x,
            float y
        )
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr->Timeline != null)
                {
                    var resource = nodePtr->Timeline->Resource;

                    for (var animationIndex = 0; animationIndex < resource->AnimationCount; animationIndex++)
                    {
                        ref var positionGroup = ref resource->Animations[animationIndex].KeyGroups[0];
                        for (var keyFrameIndex = 0; keyFrameIndex < positionGroup.KeyFrameCount; keyFrameIndex++)
                            positionGroup.KeyFrames[keyFrameIndex].Value.Float2 = new(x, y);
                    }
                }

                nodePtr->SetPositionFloat(x, y);
            }
        }

        /// <summary>
        ///     计算节点沿父级链累积变换后的屏幕坐标。
        /// </summary>
        /// <returns>节点左上角屏幕坐标。</returns>
        public Vector2 GetPosition()
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return Vector2.Zero;

                var pos = new Vector2(nodePtr->X, nodePtr->Y);
                pos -= new Vector2(nodePtr->OriginX * (nodePtr->ScaleX - 1), nodePtr->OriginY * (nodePtr->ScaleY - 1));
                var par = nodePtr->ParentNode;

                while (par != null)
                {
                    pos *= new Vector2(par->ScaleX,                      par->ScaleY);
                    pos += new Vector2(par->X,                           par->Y);
                    pos -= new Vector2(par->OriginX * (par->ScaleX - 1), par->OriginY * (par->ScaleY - 1));
                    par =  par->ParentNode;
                }

                return pos;
            }
        }

        /// <summary>
        ///     计算节点沿父级链累积后的缩放倍率。
        /// </summary>
        /// <returns>累积缩放倍率。</returns>
        public Vector2 GetScale()
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return Vector2.One;
                var nodeToCheck = nodePtr;

                var scale = new Vector2(nodeToCheck->ScaleX, nodeToCheck->ScaleY);

                while (nodeToCheck->ParentNode != null)
                {
                    nodeToCheck =  nodeToCheck->ParentNode;
                    scale       *= new Vector2(nodeToCheck->ScaleX, nodeToCheck->ScaleY);
                }

                return scale;
            }
        }

        /// <summary>
        ///     计算节点应用累积缩放后的实际绘制尺寸。
        /// </summary>
        /// <returns>缩放后的宽高。</returns>
        public Vector2 GetSize()
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return Vector2.One;

                return new Vector2(nodePtr->Width, nodePtr->Height) * nodePtr->GetScale();
            }
        }

        /// <summary>
        ///     检查节点自身及全部祖先节点是否均处于可见状态。
        /// </summary>
        /// <returns>全部可见时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool GetVisibility()
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                var nodeToCheck = nodePtr;

                while (nodeToCheck != null)
                {
                    if (!nodeToCheck->IsVisible()) return false;
                    nodeToCheck = nodeToCheck->ParentNode;
                }
            }

            return true;
        }

        /// <summary>
        ///     直接设置节点宽高并标记重绘。
        /// </summary>
        /// <param name="size">目标宽高。</param>
        /// <returns>发生任意尺寸更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetSize(scoped in Vector2 size)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                var isAnyUpdate = false;

                if (size.X is >= ushort.MinValue and <= ushort.MaxValue)
                {
                    nodePtr->Width = (ushort)size.X;
                    isAnyUpdate    = true;
                }

                if (size.Y is >= ushort.MinValue and <= ushort.MaxValue)
                {
                    nodePtr->Height = (ushort)size.Y;
                    isAnyUpdate     = true;
                }

                if (isAnyUpdate)
                    nodePtr->DrawFlags |= 0x1;

                return isAnyUpdate;
            }
        }

        /// <summary>
        ///     将节点宽高同时设置为指定数值并标记重绘。
        /// </summary>
        /// <param name="value">目标边长。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetSize(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                if (value is < ushort.MinValue or > ushort.MaxValue)
                    return false;

                nodePtr->Width      =  (ushort)value;
                nodePtr->Height     =  (ushort)value;
                nodePtr->DrawFlags  |= 0x1;

                return true;
            }
        }

        /// <summary>
        ///     分别设置节点宽度与高度并标记重绘。
        /// </summary>
        /// <param name="width">目标宽度。</param>
        /// <param name="height">目标高度。</param>
        /// <returns>发生任意尺寸更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetSize(scoped in float width, scoped in float height)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                var isAnyUpdate = false;

                if (width is >= ushort.MinValue and <= ushort.MaxValue)
                {
                    nodePtr->Width = (ushort)width;
                    isAnyUpdate    = true;
                }

                if (height is >= ushort.MinValue and <= ushort.MaxValue)
                {
                    nodePtr->Height = (ushort)height;
                    isAnyUpdate     = true;
                }

                if (isAnyUpdate)
                    nodePtr->DrawFlags |= 0x1;

                return isAnyUpdate;
            }
        }

        /// <summary>
        ///     直接设置节点宽度并标记重绘。
        /// </summary>
        /// <param name="value">目标宽度。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetWidth(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                if (value is < ushort.MinValue or > ushort.MaxValue)
                    return false;

                nodePtr->Width     =  (ushort)value;
                nodePtr->DrawFlags |= 0x1;

                return true;
            }
        }

        /// <summary>
        ///     直接设置节点高度并标记重绘。
        /// </summary>
        /// <param name="value">目标高度。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetHeight(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return false;

                if (value is < ushort.MinValue or > ushort.MaxValue)
                    return false;

                nodePtr->Height    =  (ushort)value;
                nodePtr->DrawFlags |= 0x1;

                return true;
            }
        }

        /// <summary>
        ///     直接写入节点局部坐标并标记重绘。
        /// </summary>
        /// <param name="position">目标局部坐标。</param>
        public void SetPosition(scoped in Vector2 position)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return;

                nodePtr->X = position.X;
                nodePtr->Y = position.Y;

                nodePtr->DrawFlags |= 0x1;
            }
        }

        /// <summary>
        ///     将节点局部横纵坐标同时写入指定数值并标记重绘。
        /// </summary>
        /// <param name="value">目标坐标值。</param>
        public void SetPosition(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return;

                nodePtr->X = value;
                nodePtr->Y = value;

                nodePtr->DrawFlags |= 0x1;
            }
        }

        /// <summary>
        ///     直接写入节点局部横纵坐标并标记重绘。
        /// </summary>
        /// <param name="x">目标水平坐标。</param>
        /// <param name="y">目标垂直坐标。</param>
        public void SetPosition(scoped in float x, scoped in float y)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return;

                nodePtr->X = x;
                nodePtr->Y = y;

                nodePtr->DrawFlags |= 0x1;
            }
        }

        /// <summary>
        ///     直接写入节点局部水平坐标并标记重绘。
        /// </summary>
        /// <param name="value">目标水平坐标。</param>
        public void SetPositionX(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return;

                nodePtr->X = value;

                nodePtr->DrawFlags |= 0x1;
            }
        }

        /// <summary>
        ///     直接写入节点局部垂直坐标并标记重绘。
        /// </summary>
        /// <param name="value">目标垂直坐标。</param>
        public void SetPositionY(scoped in float value)
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                if (nodePtr == null) return;

                nodePtr->Y = value;

                nodePtr->DrawFlags |= 0x1;
            }
        }

        /// <summary>
        ///     获取当前节点所属的原生界面。
        /// </summary>
        /// <returns>所属原生界面指针；节点无效或未挂载时返回 <see langword="null" />。</returns>
        public AtkUnitBase* GetOwnerAddon()
        {
            fixed (AtkResNode* nodePtr = &node)
            {
                return nodePtr == null ?
                           null :
                           RaptureAtkUnitManager.Instance()->GetAddonByNode(nodePtr);
            }
        }
    }
}
