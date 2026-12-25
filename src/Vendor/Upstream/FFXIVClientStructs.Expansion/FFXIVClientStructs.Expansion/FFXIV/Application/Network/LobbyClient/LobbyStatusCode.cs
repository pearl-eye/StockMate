using NativeLobbyStatusCode = FFXIVClientStructs.FFXIV.Application.Network.LobbyClient.LobbyStatusCode;

namespace FFXIVClientStructs.Expansion.FFXIV.Application.Network.LobbyClient;

/// <summary>
///     大厅服务器返回的状态码与附加错误信息。
/// </summary>
[GenerateInterop]
[Inherits<NativeLobbyStatusCode>]
[StructLayout(LayoutKind.Explicit, Size = 128)]
public unsafe partial struct LobbyStatusCode
{
    /// <summary>
    ///     状态码附带的整型参数。
    /// </summary>
    [FieldOffset(4)]
    public int Param;
}
