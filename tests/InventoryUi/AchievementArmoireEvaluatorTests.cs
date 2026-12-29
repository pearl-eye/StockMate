using System;
using System.Collections.Generic;
using StockMate.Achievements;
using Xunit;

namespace StockMate.Tests;

public sealed class AchievementArmoireEvaluatorTests
{
    [Theory]
    [InlineData((byte)0, (byte)255, 16, 0, AchievementRewardBitmapSource.Unknown1)]
    [InlineData((byte)15, (byte)255, 16, 15, AchievementRewardBitmapSource.Unknown1)]
    [InlineData((byte)16, (byte)255, 16, -1, AchievementRewardBitmapSource.Unknown1)]
    [InlineData((byte)255, (byte)7, 16, 7, AchievementRewardBitmapSource.Unknown2)]
    [InlineData((byte)255, (byte)16, 16, -1, AchievementRewardBitmapSource.Unknown2)]
    [InlineData((byte)255, (byte)255, 16, -1, AchievementRewardBitmapSource.Unknown)]
    [InlineData((byte)0, (byte)0, 0, -1, AchievementRewardBitmapSource.Unknown1)]
    public void ResolveRewardBitIndex_HandlesBoundariesAndSentinel255(
        byte u1,
        byte u2,
        int capacityBits,
        int expectedIndex,
        AchievementRewardBitmapSource expectedSource)
    {
        var (index, source) = AchievementArmoireEvaluator.ResolveRewardBitIndex(u1, u2, capacityBits);
        Assert.Equal(expectedIndex, index);
        Assert.Equal(expectedSource, source);
    }

    [Fact]
    public void ReadRewardBitmapBit_HandlesNegativeEmptyAndExactBitBoundaries()
    {
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit(ReadOnlySpan<byte>.Empty, 0));
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit([0xFF], -1));

        ReadOnlySpan<byte> bitmap = [0b1000_0001, 0b0000_0100]; // bits 0, 7, 10 set
        Assert.True(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 0));
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 1));
        Assert.True(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 7));
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 8));
        Assert.True(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 10));
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 15));
        Assert.False(AchievementArmoireEvaluator.ReadRewardBitmapBit(bitmap, 16)); // exact out-of-bounds
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(12345u, 12345u)]
    [InlineData(999_999u, 999_999u)]
    [InlineData(1_000_000u, 0u)]
    [InlineData(1_004_567u, 4567u)]
    [InlineData(2_004_567u, 4567u)]
    public void NormalizePrismBoxItemId_StripsHighQualityOffset(uint raw, uint expected)
    {
        Assert.Equal(expected, AchievementArmoireEvaluator.NormalizePrismBoxItemId(raw));
    }

    [Theory]
    [InlineData(1L, ItemUnlockStatus.Unlocked)]
    [InlineData(2L, ItemUnlockStatus.NotUnlocked)]
    [InlineData(4L, ItemUnlockStatus.NotApplicable)]
    [InlineData(0L, ItemUnlockStatus.Unknown)]
    [InlineData(-1L, ItemUnlockStatus.Unknown)]
    [InlineData(99L, ItemUnlockStatus.Unknown)]
    public void MapActionUnlockResult_MapsKnownAndUnknownValues(long raw, ItemUnlockStatus expected)
    {
        Assert.Equal(expected, AchievementArmoireEvaluator.MapActionUnlockResult(raw));
    }

    [Theory]
    // 未达成
    [InlineData(false, false, true, true, false, false, false, ItemUnlockStatus.Unknown, AchievementRewardState.NotCompleted)]
    // 可入收藏柜路径
    [InlineData(true, false, true, true, true, false, false, ItemUnlockStatus.NotApplicable, AchievementRewardState.InArmoire)]
    [InlineData(true, false, true, true, false, false, false, ItemUnlockStatus.NotApplicable, AchievementRewardState.Unclaimed)]
    [InlineData(true, true, true, false, false, false, false, ItemUnlockStatus.NotApplicable, AchievementRewardState.ClaimedCabinetUnknown)]
    [InlineData(true, true, true, true, false, true, false, ItemUnlockStatus.NotApplicable, AchievementRewardState.ClaimedPendingStore)]
    [InlineData(true, true, true, true, false, false, true, ItemUnlockStatus.NotApplicable, AchievementRewardState.ClaimedMissing)]
    // 非收藏柜消耗品/道具路径
    [InlineData(true, false, false, true, false, false, false, ItemUnlockStatus.Unlocked, AchievementRewardState.CompletedResolved)]
    [InlineData(true, false, false, true, false, false, false, ItemUnlockStatus.NotUnlocked, AchievementRewardState.Unclaimed)]
    [InlineData(true, true, false, true, false, true, false, ItemUnlockStatus.NotUnlocked, AchievementRewardState.ClaimedUnused)]
    [InlineData(true, true, false, true, false, false, false, ItemUnlockStatus.NotUnlocked, AchievementRewardState.ClaimedMissing)]
    [InlineData(true, true, false, true, false, false, true, ItemUnlockStatus.NotApplicable, AchievementRewardState.ClaimedMissing)]
    [InlineData(true, true, false, true, false, true, true, ItemUnlockStatus.NotApplicable, AchievementRewardState.CompletedResolved)]
    [InlineData(true, true, false, true, false, false, false, ItemUnlockStatus.Unknown, AchievementRewardState.CompletedResolved)]
    public void DetermineState_CoversFullDecisionMatrix(
        bool completed,
        bool claimed,
        bool canStoreInArmoire,
        bool hasCabinetData,
        bool inArmoire,
        bool heldAnywhere,
        bool canRepurchase,
        ItemUnlockStatus unlockStatus,
        AchievementRewardState expected)
    {
        var actual = AchievementArmoireEvaluator.DetermineState(
            completed, claimed, canStoreInArmoire, hasCabinetData, inArmoire, heldAnywhere, canRepurchase, unlockStatus);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildBitmapDiagnostic_CountsOnlyCompletedAndProvenClaimedEntriesWithValidIndex()
    {
        static AchievementRewardEntry Entry(uint id, int idx, AchievementRewardBitmapSource src) =>
            new(id, $"成就{id}", "", 1, "", 1, "", "", 10, idx, src, 1000 + id, $"道具{id}", 0, "", 1, "", null, 0);

        var statuses = new List<AchievementRewardStatus>
        {
            // 未达成：忽略
            new() { Entry = Entry(1, 0, AchievementRewardBitmapSource.Unknown1), Completed = false, InArmoire = true, RawRewardBit = true },
            // 索引无效：忽略
            new() { Entry = Entry(2, -1, AchievementRewardBitmapSource.Unknown1), Completed = true, InArmoire = true, RawRewardBit = true },
            // 未被证明已领取：忽略
            new() { Entry = Entry(3, 1, AchievementRewardBitmapSource.Unknown1), Completed = true, InArmoire = false, UnlockStatus = ItemUnlockStatus.NotUnlocked, RawRewardBit = true },
            // Unknown1, bit=1（已入柜）
            new() { Entry = Entry(4, 2, AchievementRewardBitmapSource.Unknown1), Completed = true, InArmoire = true, RawRewardBit = true },
            // Unknown1, bit=0（持有中）
            new() { Entry = Entry(5, 3, AchievementRewardBitmapSource.Unknown1), Completed = true, HeldLocations = ["背包"], RawRewardBit = false },
            // Unknown2, bit=1（已解锁）
            new() { Entry = Entry(6, 4, AchievementRewardBitmapSource.Unknown2), Completed = true, UnlockStatus = ItemUnlockStatus.Unlocked, RawRewardBit = true },
            // Unknown2, bit=0（已入柜）
            new() { Entry = Entry(7, 5, AchievementRewardBitmapSource.Unknown2), Completed = true, InArmoire = true, RawRewardBit = false },
        };

        var diag = AchievementArmoireEvaluator.BuildBitmapDiagnostic(statuses);
        Assert.Equal(1, diag.Unknown1Bit1Samples);
        Assert.Equal(1, diag.Unknown1Bit0Samples);
        Assert.Equal(1, diag.Unknown2Bit1Samples);
        Assert.Equal(1, diag.Unknown2Bit0Samples);
        Assert.Equal(4, diag.TotalSamples);
        Assert.False(diag.HasPolarityAnomaly);
    }
}
