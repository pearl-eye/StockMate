using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.Extensions;

public static unsafe class AtkCollisionNodeExtension
{
    extension(scoped ref AtkCollisionNode target)
    {
        /// <summary>
        ///     使用指定事件数据向碰撞节点所属界面派发事件。
        /// </summary>
        /// <param name="eventData">原生事件指针。</param>
        public void Click(AtkEvent* eventData)
        {
            fixed (AtkCollisionNode* ptr = &target)
            {
                if (ptr == null) return;
                ptr->AtkResNode.GetOwnerAddon()->ReceiveEvent(eventData->State.EventType, (int)eventData->Param, eventData);
            }
        }

        /// <summary>
        ///     查找并触发碰撞节点上登记的鼠标点击事件。
        /// </summary>
        public void Click()
        {
            fixed (AtkCollisionNode* ptr = &target)
            {
                if (ptr == null) return;

                var btnRes = ptr->AtkResNode;
                var evt    = btnRes.AtkEventManager.Event;

                while (evt->State.EventType != AtkEventType.MouseClick)
                    evt = evt->NextEvent;

                btnRes.GetOwnerAddon()->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt);
            }
        }
    }
}
