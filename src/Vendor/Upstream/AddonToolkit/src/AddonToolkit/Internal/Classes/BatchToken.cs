using AddonToolkit.Nodes;

namespace AddonToolkit.Internal.Classes;

internal readonly struct BatchToken
(
    ColorPickerNode owner
) : IDisposable
{
    public void Dispose() => owner.EndBatchUpdate();
}
