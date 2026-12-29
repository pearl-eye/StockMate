using System;
using System.Collections.Generic;
using System.Linq;

namespace StockMate.Rules;

/// <summary>
/// 内置白名单分组常量标识。
/// </summary>
public static class BuiltInWhitelistGroups
{
    public const string DefaultGroupId = "default";
    public const string DefaultGroupName = "默认白名单";
    public const string SpecialWeaponsGroupId = "__builtin_special_weapons__";
    public const string SpecialWeaponsGroupName = "特殊武器";

    public static string NewGroupId() => $"wlg_{Guid.NewGuid().ToString("N")[..10]}";
}

/// <summary>
/// 玩家可管理的单个白名单分组定义（默认白名单不可删除）。
/// </summary>
public sealed class WhitelistGroupDefinition
{
    public string GroupId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool IsDefault => string.Equals(this.GroupId, BuiltInWhitelistGroups.DefaultGroupId, StringComparison.Ordinal);

    public WhitelistGroupDefinition Clone() => new()
    {
        GroupId = this.GroupId,
        Name = this.Name,
    };
}

public sealed partial class ManualOverrideStore
{
    private readonly List<WhitelistGroupDefinition> groups = [];

    public IReadOnlyList<WhitelistGroupDefinition> Groups => this.groups;

    public WhitelistGroupDefinition? FindGroup(string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return null;
        }

        return this.groups.FirstOrDefault(g => string.Equals(g.GroupId, groupId, StringComparison.Ordinal));
    }

    public string GetGroupName(string? groupId)
    {
        if (string.Equals(groupId, BuiltInWhitelistGroups.SpecialWeaponsGroupId, StringComparison.Ordinal))
        {
            return BuiltInWhitelistGroups.SpecialWeaponsGroupName;
        }

        return this.FindGroup(groupId)?.Name ?? BuiltInWhitelistGroups.DefaultGroupName;
    }

    public WhitelistGroupDefinition CreateGroup(string name)
    {
        var cleaned = NormalizeGroupName(name);
        var id = BuiltInWhitelistGroups.NewGroupId();
        while (this.groups.Any(g => string.Equals(g.GroupId, id, StringComparison.Ordinal)))
        {
            id = BuiltInWhitelistGroups.NewGroupId();
        }

        var created = new WhitelistGroupDefinition
        {
            GroupId = id,
            Name = cleaned,
        };
        this.groups.Add(created);
        this.Revision++;
        return created.Clone();
    }

    public WhitelistGroupDefinition GetOrCreateGroupByName(string name)
    {
        var cleaned = NormalizeGroupName(name);
        var existing = this.groups.FirstOrDefault(g => string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase));
        return existing is not null ? existing.Clone() : this.CreateGroup(cleaned);
    }

    public bool RenameGroup(string groupId, string newName)
    {
        var target = this.FindGroup(groupId);
        if (target is null)
        {
            return false;
        }

        var cleaned = NormalizeGroupName(newName);
        if (string.Equals(target.Name, cleaned, StringComparison.Ordinal))
        {
            return false;
        }

        target.Name = cleaned;
        this.Revision++;
        return true;
    }

    public bool MoveGroup(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= this.groups.Count)
        {
            return false;
        }

        var clamped = Math.Clamp(toIndex, 0, this.groups.Count - 1);
        if (clamped == fromIndex)
        {
            return false;
        }

        var item = this.groups[fromIndex];
        this.groups.RemoveAt(fromIndex);
        this.groups.Insert(clamped, item);
        this.Revision++;
        return true;
    }

    public bool DeleteGroup(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)
            || string.Equals(groupId, BuiltInWhitelistGroups.DefaultGroupId, StringComparison.Ordinal))
        {
            return false;
        }

        var idx = this.groups.FindIndex(g => string.Equals(g.GroupId, groupId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        this.groups.RemoveAt(idx);
        var now = DateTime.UtcNow;
        foreach (var itemId in this.entries.Keys.ToList())
        {
            var entry = this.entries[itemId];
            if (entry.GroupIds.RemoveAll(g => string.Equals(g, groupId, StringComparison.Ordinal)) > 0)
            {
                entry.IsProtected = entry.GroupIds.Count > 0;
                entry.UpdatedAtUtc = now;
                this.CleanupIfEmpty(itemId, entry);
            }
        }

        this.Revision++;
        return true;
    }

    public int GetGroupItemCount(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return 0;
        }

        var count = 0;
        foreach (var entry in this.entries.Values)
        {
            if (entry.IsProtected && entry.GroupIds.Contains(groupId, StringComparer.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    public HashSet<uint> GetGroupItemIds(string groupId)
    {
        var result = new HashSet<uint>();
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return result;
        }

        foreach (var entry in this.entries.Values)
        {
            if (entry.IsProtected && entry.GroupIds.Contains(groupId, StringComparer.Ordinal))
            {
                result.Add(entry.ItemId);
            }
        }

        return result;
    }

    public IReadOnlyList<string> GetItemGroupIds(uint itemId)
    {
        return itemId > 0 && this.entries.TryGetValue(itemId, out var entry) && entry.IsProtected
            ? entry.GroupIds
            : [];
    }

    public bool IsInGroup(uint itemId, string groupId)
    {
        return itemId > 0
            && !string.IsNullOrWhiteSpace(groupId)
            && this.entries.TryGetValue(itemId, out var entry)
            && entry.IsProtected
            && entry.GroupIds.Contains(groupId, StringComparer.Ordinal);
    }

    public bool SetItemGroups(uint itemId, IEnumerable<string>? groupIds)
    {
        if (itemId == 0)
        {
            return false;
        }

        var validSet = this.groups.Select(static g => g.GroupId).ToHashSet(StringComparer.Ordinal);
        var normalized = new List<string>();
        foreach (var raw in groupIds ?? [])
        {
            if (!string.IsNullOrWhiteSpace(raw) && validSet.Contains(raw) && !normalized.Contains(raw, StringComparer.Ordinal))
            {
                normalized.Add(raw);
            }
        }

        if (!this.entries.TryGetValue(itemId, out var entry))
        {
            if (normalized.Count == 0)
            {
                return false;
            }

            this.entries[itemId] = new ManualItemOverrideEntry
            {
                ItemId = itemId,
                IsProtected = true,
                GroupIds = normalized,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            this.Revision++;
            return true;
        }

        var nextProtected = normalized.Count > 0;
        var nextOverride = nextProtected && entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty
            ? ManualVerdictOverride.None
            : entry.VerdictOverride;

        if (entry.IsProtected == nextProtected
            && entry.VerdictOverride == nextOverride
            && entry.GroupIds.SequenceEqual(normalized, StringComparer.Ordinal))
        {
            return false;
        }

        entry.GroupIds = normalized;
        entry.IsProtected = nextProtected;
        entry.VerdictOverride = nextOverride;
        entry.UpdatedAtUtc = DateTime.UtcNow;
        this.CleanupIfEmpty(itemId, entry);
        this.Revision++;
        return true;
    }

    public (int AddedToGroupCount, int AlreadyInGroupCount, int NotesUpdatedCount) AddRangeToGroup(
        IEnumerable<uint> itemIds,
        string? groupId,
        string? appendTagNote = null)
    {
        var resolvedGroupId = this.ResolveValidGroupId(groupId);
        var cleanedTag = (appendTagNote ?? string.Empty).Trim();
        if (cleanedTag.Length > 64)
        {
            cleanedTag = cleanedTag[..64];
        }

        var addedToGroup = 0;
        var alreadyInGroup = 0;
        var notesUpdated = 0;
        var anyMutated = false;
        var now = DateTime.UtcNow;
        var seen = new HashSet<uint>();

        foreach (var itemId in itemIds)
        {
            if (itemId == 0 || !seen.Add(itemId))
            {
                continue;
            }

            if (!this.entries.TryGetValue(itemId, out var entry))
            {
                this.entries[itemId] = new ManualItemOverrideEntry
                {
                    ItemId = itemId,
                    IsProtected = true,
                    GroupIds = [resolvedGroupId],
                    Note = cleanedTag,
                    UpdatedAtUtc = now,
                };
                addedToGroup++;
                if (cleanedTag.Length > 0)
                {
                    notesUpdated++;
                }

                anyMutated = true;
                continue;
            }

            var entryChanged = false;
            if (!entry.GroupIds.Contains(resolvedGroupId, StringComparer.Ordinal))
            {
                entry.GroupIds.Add(resolvedGroupId);
                addedToGroup++;
                entryChanged = true;
            }
            else
            {
                alreadyInGroup++;
            }

            if (!entry.IsProtected)
            {
                entry.IsProtected = true;
                entryChanged = true;
            }

            if (entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty)
            {
                entry.VerdictOverride = ManualVerdictOverride.None;
                entryChanged = true;
            }

            if (cleanedTag.Length > 0 && !entry.Note.Contains(cleanedTag, StringComparison.Ordinal))
            {
                var combined = string.IsNullOrWhiteSpace(entry.Note)
                    ? cleanedTag
                    : $"{entry.Note}；{cleanedTag}";
                if (combined.Length > 120)
                {
                    combined = combined[..120];
                }

                if (!string.Equals(entry.Note, combined, StringComparison.Ordinal))
                {
                    entry.Note = combined;
                    notesUpdated++;
                    entryChanged = true;
                }
            }

            if (entryChanged)
            {
                entry.UpdatedAtUtc = now;
                anyMutated = true;
            }
        }

        if (anyMutated)
        {
            this.Revision++;
        }

        return (addedToGroup, alreadyInGroup, notesUpdated);
    }

    public int RemoveRangeFromGroup(IEnumerable<uint> itemIds, string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return 0;
        }

        var removedCount = 0;
        var now = DateTime.UtcNow;
        foreach (var itemId in itemIds)
        {
            if (itemId == 0 || !this.entries.TryGetValue(itemId, out var entry))
            {
                continue;
            }

            if (entry.GroupIds.RemoveAll(g => string.Equals(g, groupId, StringComparison.Ordinal)) == 0)
            {
                continue;
            }

            entry.IsProtected = entry.GroupIds.Count > 0;
            entry.UpdatedAtUtc = now;
            this.CleanupIfEmpty(itemId, entry);
            removedCount++;
        }

        if (removedCount > 0)
        {
            this.Revision++;
        }

        return removedCount;
    }

    public List<WhitelistGroupDefinition> ExportGroups() =>
        this.groups.Select(static g => g.Clone()).ToList();

    public static List<WhitelistGroupDefinition> NormalizeGroups(IEnumerable<WhitelistGroupDefinition>? source)
    {
        var result = new List<WhitelistGroupDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        WhitelistGroupDefinition? defaultGroup = null;

        foreach (var raw in source ?? [])
        {
            if (raw is null)
            {
                continue;
            }

            var id = (raw.GroupId ?? string.Empty).Trim();
            if (id.Length == 0 || string.Equals(id, BuiltInWhitelistGroups.SpecialWeaponsGroupId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!seen.Add(id))
            {
                continue;
            }

            var norm = new WhitelistGroupDefinition
            {
                GroupId = id,
                Name = NormalizeGroupName(raw.Name, id == BuiltInWhitelistGroups.DefaultGroupId ? BuiltInWhitelistGroups.DefaultGroupName : "未命名分组"),
            };

            if (norm.IsDefault)
            {
                defaultGroup = norm;
            }
            else
            {
                result.Add(norm);
            }
        }

        defaultGroup ??= new WhitelistGroupDefinition
        {
            GroupId = BuiltInWhitelistGroups.DefaultGroupId,
            Name = BuiltInWhitelistGroups.DefaultGroupName,
        };
        result.Insert(0, defaultGroup);
        return result;
    }

    public static (List<ManualItemOverrideEntry> Entries, List<WhitelistGroupDefinition> Groups) NormalizeAll(
        IEnumerable<ManualItemOverrideEntry>? sourceEntries,
        IEnumerable<WhitelistGroupDefinition>? sourceGroups)
    {
        var normGroups = NormalizeGroups(sourceGroups);
        var validGroupIds = normGroups.Select(static g => g.GroupId).ToHashSet(StringComparer.Ordinal);
        var normEntries = NormalizeEntries(sourceEntries, validGroupIds);
        return (normEntries, normGroups);
    }

    private string ResolveValidGroupId(string? groupId)
    {
        if (!string.IsNullOrWhiteSpace(groupId)
            && this.groups.Any(g => string.Equals(g.GroupId, groupId, StringComparison.Ordinal)))
        {
            return groupId;
        }

        return BuiltInWhitelistGroups.DefaultGroupId;
    }

    private static string NormalizeGroupName(string? rawName, string fallback = "未命名分组")
    {
        var trimmed = (rawName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return fallback;
        }

        return trimmed.Length > 36 ? trimmed[..36] : trimmed;
    }
}
