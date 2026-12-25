namespace FFXIVClientStructs.Expansion.FFXIV.Client.System.Input;

/// <summary>
///     输入服务向 Windows 输入法发送的组合文本操作。
/// </summary>
public enum TextServiceCompositionAction
{
    /// <summary>发送 CPS_COMPLETE，请求提交当前组合文本。</summary>
    Complete = 0,

    /// <summary>关闭候选列表，依次请求转换和撤销转换；撤销请求失败时取消组合。</summary>
    ConvertAndRevert = 1,

    /// <summary>关闭候选列表并取消组合文本。</summary>
    Cancel = 2
}
