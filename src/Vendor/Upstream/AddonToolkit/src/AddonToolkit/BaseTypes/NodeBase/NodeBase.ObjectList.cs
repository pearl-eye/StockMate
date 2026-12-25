using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    internal bool AddToObjectList
    (
        ref AtkUldManager manager
    )
    {
        if (!manager.HasObjectList)
            return false;

        var nodes   = new List<nint>();
        var resNode = ResNode;

        if (resNode is not null)
            nodes.Add((nint)resNode);

        foreach (var child in GetLocalChildren(this))
        {
            if (child.ResNode is null)
                continue;

            nodes.Add((nint)child.ResNode);
        }

        if (manager.AddNodesToObjectList(CollectionsMarshal.AsSpan(nodes)) is 0)
            return false;

        if (SuppressNativeUpdate)
            return false;

        manager.UpdateDrawNodeList();

        return true;
    }

    private bool RemoveFromObjectList
    (
        ref AtkUldManager manager
    )
    {
        if (!manager.HasObjectList)
            return false;

        var nodes   = new HashSet<nint>();
        var resNode = ResNode;

        if (resNode is not null)
            nodes.Add((nint)resNode);

        foreach (var child in GetLocalChildren(this))
        {
            if (child.ResNode is null)
                continue;

            nodes.Add((nint)child.ResNode);
        }

        if (nodes.Count is 0)
            return false;

        if (manager.RemoveNodesFromObjectList(nodes) is 0)
            return false;

        if (SuppressNativeUpdate)
            return false;

        manager.UpdateDrawNodeList();

        return true;
    }
}
