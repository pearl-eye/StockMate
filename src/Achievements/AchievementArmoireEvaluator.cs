using System;
using System.Collections.Generic;

namespace StockMate.Achievements;

/// <summary>
/// 成就奖励与收藏柜纯逻辑判定器（无游戏运行时依赖，便于独立单元测试）。
/// </summary>
public static class AchievementArmoireEvaluator
{
    /// <summary>
    /// 从成就表的 Unknown1 / Unknown2 列解析奖励领取位图索引与来源列（255 表示未使用）。
    /// </summary>
    public static (int RewardIndex, AchievementRewardBitmapSource Source) ResolveRewardBitIndex(
        byte unknown1,
        byte unknown2,
        int capacityBits)
    {
        if (unknown1 != byte.MaxValue)
        {
            return unknown1 < capacityBits
                ? (unknown1, AchievementRewardBitmapSource.Unknown1)
                : (-1, AchievementRewardBitmapSource.Unknown1);
        }

        if (unknown2 != byte.MaxValue)
        {
            return unknown2 < capacityBits
                ? (unknown2, AchievementRewardBitmapSource.Unknown2)
                : (-1, AchievementRewardBitmapSource.Unknown2);
        }

        return (-1, AchievementRewardBitmapSource.Unknown);
    }

    /// <summary>
    /// 读取成就奖励位图中指定索引的位值。
    /// </summary>
    public static bool ReadRewardBitmapBit(ReadOnlySpan<byte> bitmap, int rewardIndex)
    {
        if (rewardIndex < 0)
        {
            return false;
        }

        var byteIndex = rewardIndex >> 3;
        if (byteIndex >= bitmap.Length)
        {
            return false;
        }

        return (bitmap[byteIndex] & (1 << (rewardIndex & 7))) != 0;
    }

    /// <summary>
    /// 将投影台（PrismBoxItemIds）中的原始物品 ID 归一化为基础物品 ID（去除 HQ 1_000_000 偏移）。
    /// </summary>
    public static uint NormalizePrismBoxItemId(uint rawItemId)
    {
        if (rawItemId == 0)
        {
            return 0;
        }

        return rawItemId >= 1_000_000u ? rawItemId % 1_000_000u : rawItemId;
    }

    /// <summary>
    /// 将 UIState.IsItemActionUnlocked 的底层返回值映射为强类型解锁状态。
    /// </summary>
    public static ItemUnlockStatus MapActionUnlockResult(long rawResult) => rawResult switch
    {
        1 => ItemUnlockStatus.Unlocked,
        2 => ItemUnlockStatus.NotUnlocked,
        4 => ItemUnlockStatus.NotApplicable,
        _ => ItemUnlockStatus.Unknown,
    };

    /// <summary>
    /// 根据成就达成、奖励领取、是否可入收藏柜、收藏柜缓存/实时状态、当前持有位置、失物管理人回购与消耗品解锁状态给出唯一分类。
    /// </summary>
    public static AchievementRewardState DetermineState(
        bool completed,
        bool claimed,
        bool canStoreInArmoire,
        bool hasCabinetData,
        bool inArmoire,
        bool heldAnywhere,
        bool canRepurchase,
        ItemUnlockStatus unlockStatus)
    {
        if (!completed)
        {
            return AchievementRewardState.NotCompleted;
        }

        if (canStoreInArmoire)
        {
            if (inArmoire)
            {
                return AchievementRewardState.InArmoire;
            }

            if (!claimed)
            {
                return AchievementRewardState.Unclaimed;
            }

            if (!hasCabinetData)
            {
                return AchievementRewardState.ClaimedCabinetUnknown;
            }

            return heldAnywhere
                ? AchievementRewardState.ClaimedPendingStore
                : AchievementRewardState.ClaimedMissing;
        }

        // 非收藏柜奖励（坐骑 / 宠物 / 陆行鸟装甲 / 九宫幻卡 / 庭具等）
        if (unlockStatus == ItemUnlockStatus.Unlocked)
        {
            return AchievementRewardState.CompletedResolved;
        }

        if (!claimed)
        {
            return AchievementRewardState.Unclaimed;
        }

        if (unlockStatus == ItemUnlockStatus.NotUnlocked)
        {
            return heldAnywhere
                ? AchievementRewardState.ClaimedUnused
                : AchievementRewardState.ClaimedMissing;
        }

        if (canRepurchase && !heldAnywhere)
        {
            return AchievementRewardState.ClaimedMissing;
        }

        return AchievementRewardState.CompletedResolved;
    }

    /// <summary>
    /// 基于「已明确确认领取」的样本（已入收藏柜、当前持有中、或已解锁使用）统计 Unknown1 / Unknown2 两组位值，
    /// 用于实机运行期校验奖励领取位图极性。
    /// </summary>
    public static RewardBitmapDiagnostic BuildBitmapDiagnostic(IEnumerable<AchievementRewardStatus> statuses)
    {
        var unk1Bit1 = 0;
        var unk1Bit0 = 0;
        var unk2Bit1 = 0;
        var unk2Bit0 = 0;

        foreach (var status in statuses)
        {
            if (!status.Completed || status.Entry.RewardIndex < 0)
            {
                continue;
            }

            var provenClaimed = status.InArmoire
                || status.UnlockStatus == ItemUnlockStatus.Unlocked
                || status.HeldLocations.Count > 0;
            if (!provenClaimed)
            {
                continue;
            }

            if (status.Entry.RewardBitmapSource == AchievementRewardBitmapSource.Unknown1)
            {
                if (status.RawRewardBit)
                {
                    unk1Bit1++;
                }
                else
                {
                    unk1Bit0++;
                }
            }
            else if (status.Entry.RewardBitmapSource == AchievementRewardBitmapSource.Unknown2)
            {
                if (status.RawRewardBit)
                {
                    unk2Bit1++;
                }
                else
                {
                    unk2Bit0++;
                }
            }
        }

        return new RewardBitmapDiagnostic(unk1Bit1, unk1Bit0, unk2Bit1, unk2Bit0);
    }
}
