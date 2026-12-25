using System;
using System.Collections.Generic;
using System.Globalization;

namespace StockMate.Automation;

internal sealed class AutomationTaskLog
{
    private const int MaxRecentLogs = 80;

    internal List<string> RecentLogs { get; } = [];
    internal List<string> SkippedDetails { get; } = [];

    internal void RecordSkipped(string detail)
    {
        if (!this.SkippedDetails.Contains(detail))
        {
            this.SkippedDetails.Add(detail);
            this.AppendLog($"跳过 {detail}");
        }
    }

    internal void AppendLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        this.RecentLogs.Add($"[{timestamp}] {message}");
        if (this.RecentLogs.Count > MaxRecentLogs)
        {
            this.RecentLogs.RemoveAt(0);
        }
    }
}
