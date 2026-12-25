using AddonToolkit.Classes;
using AddonToolkit.Interfaces;

namespace AddonToolkit.Internal.Classes;

internal sealed class DefaultSearchMatcher<T>
(
    IReadOnlyList<T>                    items,
    Func<T, IEnumerable<SearchField>>   fieldsProvider
) : ISearchMatcher<T>
{
    private readonly (T Item, SearchField[] Fields)[] entries =
        [.. items.Select(item => (item, fieldsProvider(item).ToArray()))];

    public IEnumerable<T> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return items;

        var trimmed = query.Trim();
        var scored  = new List<(T Item, int Score)>();

        foreach (var (item, fields) in entries)
        {
            var bestScore = 0;

            foreach (var field in fields)
            {
                if (string.IsNullOrEmpty(field.Text))
                    continue;

                if (field.Text.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                    bestScore = Math.Max(bestScore, field.Weight * 3);
                else if (field.Text.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
                    bestScore = Math.Max(bestScore, field.Weight * 2);
                else if (field.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                    bestScore = Math.Max(bestScore, field.Weight);
            }

            if (bestScore > 0)
                scored.Add((item, bestScore));
        }

        scored.Sort(static (left, right) => right.Score.CompareTo(left.Score));
        return scored.Select(static entry => entry.Item);
    }

    public void Dispose() { }
}
