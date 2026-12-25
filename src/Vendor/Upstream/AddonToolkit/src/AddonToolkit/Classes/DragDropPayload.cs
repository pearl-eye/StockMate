using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Classes;

public unsafe class DragDropPayload : ICloneable
{
    public DragDropType Type { get; set; } = DragDropType.Nothing;

    public short ReferenceIndex { get; set; }

    public int Int1 { get; set; }

    public int Int2 { get; set; } = -1;

    public ReadOnlySeString Text { get; set; }

    public bool IsEmpty =>
        Type is DragDropType.Nothing &&
        Int2 < 0                     &&
        Text.IsEmpty;

    public DragDropPayload() =>
        Clear();

    public DragDropPayload(DragDropPayload source)
    {
        Type           = source.Type;
        ReferenceIndex = source.ReferenceIndex;
        Int1           = source.Int1;
        Int2           = source.Int2;
        Text           = source.Text;
    }

    public static implicit operator DragDropPayload(AtkDragDropInterface* dragDropInterface) =>
        FromDragDropInterface(dragDropInterface);

    public static DragDropPayload FromAction(uint actionID) =>
        new()
        {
            Type = actionID > CRAFTING_ACTION_THRESHOLD ?
                       DragDropType.CraftingAction :
                       DragDropType.Action,
            Int2 = (int)actionID
        };

    public static DragDropPayload FromGeneralAction(uint generalActionID) =>
        new()
        {
            Type = DragDropType.GeneralAction,
            Int2 = (int)generalActionID
        };

    public static DragDropPayload FromItem(uint itemID) =>
        new()
        {
            Type = DragDropType.Item,
            Int2 = (int)itemID
        };

    public static DragDropPayload FromMacro
    (
        int              macroIndex,
        bool             isShared = false,
        ReadOnlySeString text     = default
    ) =>
        new()
        {
            Type = DragDropType.Macro,
            Int1 = isShared ?
                       1 :
                       0,
            Int2 = macroIndex,
            Text = text
        };

    public static DragDropPayload FromDragDropInterface(AtkDragDropInterface* dragDropInterface)
    {
        var payloadContainer = dragDropInterface->GetPayloadContainer();

        return new DragDropPayload
        {
            Type           = dragDropInterface->DragDropType,
            ReferenceIndex = dragDropInterface->DragDropReferenceIndex,
            Int1           = payloadContainer->Int1,
            Int2           = payloadContainer->Int2,
            Text           = payloadContainer->Text.AsReadOnlySeString()
        };
    }

    public void ToDragDropInterface
    (
        AtkDragDropInterface* dragDropInterface,
        bool                  writeToPayloadContainer = true
    )
    {
        dragDropInterface->DragDropType           = Type;
        dragDropInterface->DragDropReferenceIndex = ReferenceIndex;

        if (!writeToPayloadContainer)
            return;

        var payloadContainer = dragDropInterface->GetPayloadContainer();
        payloadContainer->Clear();
        payloadContainer->Int1 = Int1;
        payloadContainer->Int2 = Int2;

        if (Text.IsEmpty)
            payloadContainer->Text.Clear();
        else
        {
            using var _ = SeStringBuilder.Rent(out var builder);

            builder.Append(Text);
            payloadContainer->Text.SetString(builder.GetViewAsSpan());
        }
    }

    public void Clear()
    {
        Type           = DragDropType.Nothing;
        ReferenceIndex = 0;
        Int1           = 0;
        Int2           = -1;
        Text           = default;
    }

    public DragDropPayload Clone() =>
        new(this);

    object ICloneable.Clone() =>
        Clone();

    #region 常量

    private const uint CRAFTING_ACTION_THRESHOLD = 10_0000;

    #endregion
}
