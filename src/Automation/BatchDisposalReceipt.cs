namespace StockMate.Automation;

internal enum DisposalResult { Unreadable, Waiting, Removed, Conflict }

internal static class DisposalReceipt
{
    internal static bool Unchanged(DisposalCell[] before, DisposalCell[] observed) =>
        Compare(before, observed, null) == DisposalResult.Waiting;

    // 只比较可读格位。其他页缺失时仍要保留原格已空的证据，整仓完整性由结算时另行核验。
    internal static DisposalResult Compare(DisposalCell[] before, DisposalCell[] observed, DisposalCell? expected)
    {
        var result = expected == null ? DisposalResult.Waiting : DisposalResult.Unreadable;
        var index = 0;
        foreach (var cell in observed)
        {
            while (index < before.Length && (before[index].Container != cell.Container || before[index].Slot != cell.Slot)) index++;
            if (index == before.Length) return DisposalResult.Conflict;
            var original = before[index++];
            if (original == cell)
            {
                if (original == expected) result = DisposalResult.Waiting;
                continue;
            }
            if (original != expected || cell != new DisposalCell(original.Container, original.Slot, 0, 0, false, false))
                return DisposalResult.Conflict;
            result = DisposalResult.Removed;
        }
        return result;
    }

    internal static bool ExactPayment(DisposalMoney before, DisposalMoney after, int quantity, uint price)
    {
        var amount = (long)quantity * price;
        return amount > 0 && ((after.Player == before.Player && (long)after.Retainer - before.Retainer == amount)
            || (after.Retainer == before.Retainer && (long)after.Player - before.Player == amount));
    }
}
