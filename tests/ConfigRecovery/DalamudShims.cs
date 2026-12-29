namespace Dalamud.Configuration;

/// <summary>
/// 供纯 C# 配置恢复测试使用的轻量接口声明，避免测试项目绑定本地 Dalamud 运行时路径。
/// </summary>
public interface IPluginConfiguration
{
    int Version { get; set; }
}
