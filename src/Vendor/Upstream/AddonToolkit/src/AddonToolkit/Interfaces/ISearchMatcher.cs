namespace AddonToolkit.Interfaces;

/// <summary>
///     定义 <see cref="Addons.SearchAddon{T,TNode}" /> 使用的搜索匹配器接口。
/// </summary>
public interface ISearchMatcher<T> : IDisposable
{
    /// <summary>
    ///     根据输入查询词返回按相关度排序的匹配项。
    /// </summary>
    IEnumerable<T> Search(string query);
}
