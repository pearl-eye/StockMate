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

public readonly record struct WhitelistAddResult(
    int AddedToGroupCount,
    int AlreadyInGroupCount,
    int NewlyProtectedCount,
    int NotesUpdatedCount)
{
    public bool Changed => this.AddedToGroupCount > 0 || this.NotesUpdatedCount > 0;

    public string FormatSummary(string groupName)
    {
        if (this.AddedToGroupCount == 0)
        {
            return this.NotesUpdatedCount > 0
                ? $"已更新 {this.NotesUpdatedCount} 条备注。"
                : $"所选物品均已在「{groupName}」中。";
        }

        var existing = this.AlreadyInGroupCount > 0 ? $"，另有 {this.AlreadyInGroupCount} 种已在该组" : string.Empty;
        return $"已将 {this.AddedToGroupCount} 种物品加入「{groupName}」{existing}。";
    }
}

public sealed partial class ManualOverrideStore
{
    private readonly List<WhitelistGroupDefinition> groups = [];

    public IReadOnlyList<WhitelistGroupDefinition> Groups => this.groups;

    public WhitelistGroupDefinition DefaultGroup => this.groups.First(static group => group.IsDefault);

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

        return this.FindGroup(groupId)?.Name ?? "分组已失效";
    }

    public WhitelistGroupDefinition? FindGroupByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var cleaned = NormalizeGroupName(name);
        return this.groups.FirstOrDefault(g => string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase));
    }

    public WhitelistGroupDefinition CreateGroup(string name)
    {
        var cleaned = NormalizeGroupName(name);
        if (this.FindGroupByName(cleaned) is { } existing)
        {
            return existing.Clone();
        }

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

    public WhitelistGroupDefinition GetOrCreateGroupByName(string name) => this.CreateGroup(name);

    public bool RenameGroup(string groupId, string newName)
    {
        var target = this.FindGroup(groupId);
        if (target is null)
        {
            return false;
        }

        var cleaned = NormalizeGroupName(newName);
        if (string.Equals(target.Name, cleaned, StringComparison.Ordinal)
            || this.groups.Any(g => g != target && string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase)))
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
        this.RemoveGroupMemberships(this.entries.Keys.ToList(), groupId);
        this.organizationRules?.RemoveWhitelistGroupReferences(groupId);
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

        var requested = (groupIds ?? []).Select(static id => id?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        var normalized = requested.Where(id => this.FindGroup(id) is not null).ToList();
        if (requested.Count > 0 && normalized.Count == 0)
        {
            return false;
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
            && entry.GroupIds.Count == normalized.Count
            && entry.GroupIds.All(normalized.Contains))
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

    public WhitelistAddResult AddRangeToGroup(
        IEnumerable<uint> itemIds,
        string groupId = BuiltInWhitelistGroups.DefaultGroupId,
        string? appendTagNote = null)
    {
        if (this.FindGroup(groupId) is null)
        {
            return default;
        }

        var cleanedTag = NormalizeNoteTag(appendTagNote);

        var addedToGroup = 0;
        var alreadyInGroup = 0;
        var notesUpdated = 0;
        var newlyProtected = 0;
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
                entry = new ManualItemOverrideEntry { ItemId = itemId };
                this.entries[itemId] = entry;
            }

            var entryChanged = false;
            if (!entry.GroupIds.Contains(groupId, StringComparer.Ordinal))
            {
                entry.GroupIds.Add(groupId);
                if (!entry.IsProtected)
                {
                    newlyProtected++;
                }

                entry.IsProtected = true;
                if (entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty)
                {
                    entry.VerdictOverride = ManualVerdictOverride.None;
                }

                addedToGroup++;
                entryChanged = true;
            }
            else
            {
                alreadyInGroup++;
            }

            if (CanAppendNote(entry.Note, cleanedTag))
            {
                entry.Note = entry.Note.Length == 0
                    ? cleanedTag
                    : $"{entry.Note}；{cleanedTag}";
                notesUpdated++;
                entryChanged = true;
            }

            if (entryChanged)
            {
                entry.UpdatedAtUtc = now;
            }
        }

        var result = new WhitelistAddResult(addedToGroup, alreadyInGroup, newlyProtected, notesUpdated);
        if (result.Changed)
        {
            this.Revision++;
        }

        return result;
    }

    internal bool CanAppendNote(uint itemId, string note) =>
        CanAppendNote(this.Get(itemId)?.Note ?? string.Empty, NormalizeNoteTag(note));

    private static bool CanAppendNote(string existing, string tag) =>
        tag.Length > 0 && existing.Length + 1 + tag.Length <= 120 && !existing.Contains(tag, StringComparison.Ordinal);

    private static string NormalizeNoteTag(string? note)
    {
        var tag = note?.Trim() ?? string.Empty;
        return tag.Length > 64 ? tag[..64] : tag;
    }

    public int RemoveRangeFromGroup(IEnumerable<uint> itemIds, string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return 0;
        }

        var removedCount = this.RemoveGroupMemberships(itemIds, groupId);
        if (removedCount > 0)
        {
            this.Revision++;
        }

        return removedCount;
    }

    private int RemoveGroupMemberships(IEnumerable<uint> itemIds, string? groupId)
    {
        var removedCount = 0;
        var now = DateTime.UtcNow;
        foreach (var itemId in itemIds)
        {
            if (itemId == 0 || !this.entries.TryGetValue(itemId, out var entry))
            {
                continue;
            }

            if (groupId is null)
            {
                if (!entry.IsProtected && entry.GroupIds.Count == 0)
                {
                    continue;
                }

                entry.GroupIds.Clear();
            }
            else if (!entry.GroupIds.Remove(groupId))
            {
                continue;
            }

            entry.IsProtected = entry.GroupIds.Count > 0;
            entry.UpdatedAtUtc = now;
            this.CleanupIfEmpty(itemId, entry);
            removedCount++;
        }

        return removedCount;
    }

    public List<WhitelistGroupDefinition> ExportGroups() =>
        this.groups.Select(static g => g.Clone()).ToList();

    public static List<WhitelistGroupDefinition> NormalizeGroups(IEnumerable<WhitelistGroupDefinition>? source)
    {
        var result = new List<WhitelistGroupDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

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

            result.Add(new WhitelistGroupDefinition
            {
                GroupId = id,
                Name = NormalizeGroupName(raw.Name, id == BuiltInWhitelistGroups.DefaultGroupId ? BuiltInWhitelistGroups.DefaultGroupName : "未命名分组"),
            });
        }

        if (!seen.Contains(BuiltInWhitelistGroups.DefaultGroupId))
        {
            result.Insert(0, new WhitelistGroupDefinition
            {
                GroupId = BuiltInWhitelistGroups.DefaultGroupId,
                Name = BuiltInWhitelistGroups.DefaultGroupName,
            });
        }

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
