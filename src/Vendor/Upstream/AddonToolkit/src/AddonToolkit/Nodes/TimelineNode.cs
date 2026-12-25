using AddonToolkit.BaseTypes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Nodes;

public class TimelineNode<T> : ResNode where T : NodeBase, new()
{
    public TimelineNode()
    {
        ContentNode = new T();
        ContentNode.AttachNode(this);
    }

    public T ContentNode { get; }

    public Timeline LabelsetTimeline
    {
        set => AddTimeline(value);
    }

    public Timeline ContentTimeline
    {
        set => ContentNode.AddTimeline(value);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        ContentNode.Size = Size;
    }
}
