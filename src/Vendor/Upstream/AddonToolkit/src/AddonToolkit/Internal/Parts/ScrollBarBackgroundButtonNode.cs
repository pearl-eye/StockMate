using AddonToolkit.BaseTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class ScrollBarBackgroundButtonNode : ComponentNode<AtkComponentButton, AtkUldComponentDataButton>
{
    public ScrollBarBackgroundButtonNode()
    {
        SetInternalComponentType(ComponentType.Button);

        Component->ButtonBGNode = CollisionNode;

        Data->Nodes[0] = 0;
        Data->Nodes[1] = CollisionNode.NodeID;

        InitializeComponentEvents();
    }
}
