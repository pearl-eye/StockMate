using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.Extensions;

/// <summary>
///     提供针对原生界面 <see cref="AtkUnitBase" /> 的几何尺寸、位置、可见性与标题读取扩展方法。
/// </summary>
public static unsafe class AtkUnitBaseExtension
{
    extension(scoped ref AtkUnitBase addon)
    {
        /// <summary>
        ///     获取界面位置。
        /// </summary>
        public Vector2 Position => new(addon.X, addon.Y);

        /// <summary>
        ///     获取或设置界面大小，同时更新窗口节点及碰撞节点列表。
        /// </summary>
        public Vector2 Size
        {
            get
            {
                ushort width  = 0;
                ushort height = 0;
                addon.GetSize(&width, &height, false);
                return new Vector2(width, height);
            }
            set => addon.Resize(value);
        }

        /// <summary>
        ///     获取根节点大小；根节点不存在时返回零。
        /// </summary>
        public Vector2 RootSize => addon.RootNode is null ?
                                       Vector2.Zero :
                                       new Vector2(addon.RootNode->Width, addon.RootNode->Height);

        /// <summary>
        ///     获取界面及根节点是否均处于可见状态。
        /// </summary>
        public bool IsActuallyVisible =>
            addon.IsVisible             &&
            addon.RootNode is not null  &&
            addon.RootNode->IsVisible() &&
            (addon.VisibilityFlags & 5) is 0;

        /// <summary>
        ///     更新界面、窗口与标题栏碰撞节点的大小，并重建绘制和碰撞节点列表。
        /// </summary>
        /// <param name="newSize">新的界面宽度与高度。</param>
        public void Resize(Vector2 newSize)
        {
            var windowNode = addon.WindowNode;
            if (windowNode is null)
                return;

            addon.SetSize((ushort)newSize.X, (ushort)newSize.Y);

            windowNode->SetWidth((ushort)newSize.X);
            windowNode->SetHeight((ushort)newSize.Y);

            if (addon.WindowHeaderCollisionNode is not null)
                addon.WindowHeaderCollisionNode->SetWidth((ushort)(newSize.X - 14.0f));

            windowNode->Component->UldManager.UpdateDrawNodeList();
            addon.UpdateCollisionNodeList(false);
        }

        /// <summary>
        ///     将当前界面指针转换为指定的非托管类型指针。
        /// </summary>
        /// <typeparam name="T">目标非托管界面类型。</typeparam>
        /// <returns>转换后的指针；当前实例为空时返回 <see langword="null" />。</returns>
        public T* As<T>() where T : unmanaged
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return null;

                return (T*)addonPtr;
            }
        }

        /// <summary>
        ///     检查界面是否已可见且全部节点已加载完成。
        /// </summary>
        /// <returns>界面与节点均就绪时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool IsAddonAndNodesReady()
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                return addonPtr != null    &&
                       addonPtr->IsVisible &&
                       addonPtr->IsFullyLoaded();
            }
        }

        /// <summary>
        ///     直接设置界面的屏幕坐标。
        /// </summary>
        /// <param name="position">目标屏幕坐标。</param>
        /// <returns>发生任意坐标更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetPosition(scoped in Vector2 position)
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return false;

                var result = false;

                if (position.X is >= short.MinValue and <= short.MaxValue)
                {
                    addonPtr->X = (short)position.X;
                    result      = true;
                }

                if (position.Y is >= short.MinValue and <= short.MaxValue)
                {
                    addonPtr->Y = (short)position.Y;
                    result      = true;
                }

                return result;
            }
        }

        /// <summary>
        ///     将界面的横纵坐标同时设置为指定数值。
        /// </summary>
        /// <param name="value">目标坐标值。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetPosition(scoped in float value)
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return false;

                if (value is < short.MinValue or > short.MaxValue)
                    return false;

                addonPtr->X = (short)value;
                addonPtr->Y = (short)value;
                return true;
            }
        }

        /// <summary>
        ///     分别设置界面的水平与垂直坐标。
        /// </summary>
        /// <param name="x">目标水平坐标。</param>
        /// <param name="y">目标垂直坐标。</param>
        /// <returns>发生任意坐标更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetPosition(scoped in float x, scoped in float y)
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return false;

                var result = false;

                if (x is >= short.MinValue and <= short.MaxValue)
                {
                    addonPtr->X = (short)x;
                    result      = true;
                }

                if (y is >= short.MinValue and <= short.MaxValue)
                {
                    addonPtr->Y = (short)y;
                    result      = true;
                }

                return result;
            }
        }

        /// <summary>
        ///     设置界面的水平坐标。
        /// </summary>
        /// <param name="value">目标水平坐标。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetPositionX(scoped in float value)
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return false;

                if (value is < short.MinValue or > short.MaxValue)
                    return false;

                addonPtr->X = (short)value;
                return true;
            }
        }

        /// <summary>
        ///     设置界面的垂直坐标。
        /// </summary>
        /// <param name="value">目标垂直坐标。</param>
        /// <returns>发生更新时返回 <see langword="true" />；否则返回 <see langword="false" />。</returns>
        public bool SetPositionY(scoped in float value)
        {
            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (addonPtr == null) return false;

                if (value is < short.MinValue or > short.MaxValue)
                    return false;

                addonPtr->Y = (short)value;
                return true;
            }
        }

        /// <summary>
        ///     从窗口组件的主副标题文本节点读取当前窗口标题。
        /// </summary>
        /// <param name="windowNodeID">可选窗口节点 ID；为空时使用 <see cref="AtkUnitBase.WindowNode" />。</param>
        /// <param name="nodeIDs">可选主副标题文本节点 ID；为空时默认使用 (3, 4)。</param>
        /// <returns>窗口标题文本；界面未就绪时返回空字符串。</returns>
        public string GetWindowTitle(uint? windowNodeID = null, (uint MainTitleNodeID, uint SubTitleNodeID)? nodeIDs = null)
        {
            nodeIDs ??= (3, 4);

            fixed (AtkUnitBase* addonPtr = &addon)
            {
                if (!addonPtr->IsAddonAndNodesReady()) return string.Empty;

                var windowNode = windowNodeID != null ?
                                     (AtkComponentNode*)addonPtr->GetNodeById(windowNodeID.Value) :
                                     addonPtr->WindowNode;
                if (windowNode == null) return string.Empty;

                var mainTitle     = string.Empty;
                var mainTitleNode = (AtkTextNode*)windowNode->Component->UldManager.SearchNodeById(nodeIDs.Value.MainTitleNodeID);
                if (mainTitleNode != null)
                    mainTitle = mainTitleNode->GetText().ToString();

                var subTitle     = string.Empty;
                var subTitleNode = (AtkTextNode*)windowNode->Component->UldManager.SearchNodeById(nodeIDs.Value.SubTitleNodeID);
                if (subTitleNode != null)
                    subTitle = subTitleNode->GetText().ToString();

                return !string.IsNullOrWhiteSpace(subTitle) ?
                           subTitle :
                           mainTitle;
            }
        }
    }

    extension(nint ptr)
    {
        /// <summary>
        ///     将原生指针地址转换为 <see cref="AtkUnitBase" /> 指针。
        /// </summary>
        /// <returns>转换后的界面指针。</returns>
        public AtkUnitBase* ToAtkUnitBase() =>
            (AtkUnitBase*)ptr;
    }
}
