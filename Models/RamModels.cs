namespace ManagerPC.Models;

public sealed class RamSnapshot
{
    public DateTime CapturedAt { get; init; } = DateTime.Now;
    public long TotalBytes { get; init; }
    public long AvailableBytes { get; init; }
    public int MemoryLoadPercent { get; init; }
    public long CommitTotalBytes { get; init; }
    public long CommitLimitBytes { get; init; }
    public long SystemCacheBytes { get; init; }
    public long KernelPagedBytes { get; init; }
    public long KernelNonPagedBytes { get; init; }
    public long PageSizeBytes { get; init; } = 4096;
    public uint ProcessCount { get; init; }
    public uint ThreadCount { get; init; }
    public uint HandleCount { get; init; }

    public long UsedBytes => Math.Max(0, TotalBytes - AvailableBytes);
    public double UsedPercent => TotalBytes > 0
        ? Math.Round((double)UsedBytes / TotalBytes * 100.0, 1)
        : 0;

    public string PercentText => $"{UsedPercent:0.0}%";
    public string BarColor => UsedPercent >= 85 ? "#EF4444" : UsedPercent >= 70 ? "#F59E0B" : "#22C55E";
    public string UsedDisplay => FormatHelper.FormatBytes(UsedBytes);
    public string AvailableDisplay => FormatHelper.FormatBytes(AvailableBytes);
    public string TotalDisplay => FormatHelper.FormatBytes(TotalBytes);
    public string SystemCacheDisplay => FormatHelper.FormatBytes(SystemCacheBytes);
    public string CommitDisplay => $"{FormatHelper.FormatBytes(CommitTotalBytes)} / {FormatHelper.FormatBytes(CommitLimitBytes)}";
    public string CompactSummaryText => $"Đang dùng {UsedDisplay} / {TotalDisplay}  •  Khả dụng {AvailableDisplay}";
    public string DashboardDetailText => $"Dùng {UsedDisplay} / {TotalDisplay} • Trống {AvailableDisplay}";

    public string HealthAdvice => UsedPercent >= 85
        ? "RAM đang gần đầy (>85%) — dễ gây giật lag, nên giải phóng ngay!"
        : UsedPercent >= 70
            ? "Mức dùng RAM khá cao — có thể giải phóng để máy chạy mượt hơn."
            : "Bộ nhớ RAM ở trạng thái thoải mái.";
}

public sealed class ProcessMemoryGroupItem
{
    public string ProcessName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public List<int> ProcessIds { get; init; } = new();
    public int ProcessCount => ProcessIds.Count;
    public long TotalWorkingSetBytes { get; init; }
    public long TotalPrivateBytes { get; init; }
    public double RamSharePercent { get; init; }
    public bool IsProtectedSystem { get; init; }
    public bool IsCurrentApp { get; init; }

    public bool CanTrim => !IsProtectedSystem;
    public string WorkingSetDisplay => FormatHelper.FormatBytes(TotalWorkingSetBytes);
    public string PrivateDisplay => $"Riêng tư: {FormatHelper.FormatBytes(TotalPrivateBytes)}";
    public string RamShareDisplay => $"{RamSharePercent:0.0}% RAM";
    public string CountBadgeText => ProcessCount > 1
        ? $"{ProcessCount} tiến trình"
        : $"PID {(ProcessIds.Count > 0 ? ProcessIds[0] : 0)}";

    public string StatusBadgeText => IsProtectedSystem
        ? "🔒 Bảo vệ hệ thống"
        : IsCurrentApp
            ? "ManagerPC"
            : string.Empty;

    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadgeText);
}

public sealed class RamOptimizeOptions
{
    public bool TrimProcessWorkingSets { get; set; } = true;
    public bool PurgeLowPriorityStandbyList { get; set; } = true;
    public bool CombineMemoryLists { get; set; } = true;
    public bool TrimSystemFileCache { get; set; } = true;
    public bool PurgeAllStandbyAndModified { get; set; } = false;

    public bool HasAnyEnabled =>
        TrimProcessWorkingSets ||
        PurgeLowPriorityStandbyList ||
        CombineMemoryLists ||
        TrimSystemFileCache ||
        PurgeAllStandbyAndModified;
}

public sealed class RamOptimizeStepResult
{
    public string Name { get; init; } = string.Empty;
    public bool Succeeded { get; init; }
    public bool RequiresAdminAndMissing { get; init; }
    public string Detail { get; init; } = string.Empty;

    public string StatusIcon => Succeeded ? "✓" : (RequiresAdminAndMissing ? "🛡" : "⚠");
    public string StatusColor => Succeeded ? "#4ADE80" : (RequiresAdminAndMissing ? "#FBBF24" : "#94A3B8");
}

public sealed class RamOptimizeResult
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public RamSnapshot Before { get; init; } = new();
    public RamSnapshot After { get; init; } = new();
    public long FreedPhysicalBytes { get; init; }
    public long ProcessWorkingSetSavedBytes { get; init; }
    public long CacheReducedBytes { get; init; }
    public long CombinedMemoryBytes { get; init; }
    public int ProcessesTrimmed { get; init; }
    public int ProcessesSkipped { get; init; }
    public bool IsAutoTriggered { get; init; }
    public string? TargetProcessName { get; init; }
    public bool AnyStepNeededAdmin { get; init; }
    public List<RamOptimizeStepResult> Steps { get; } = new();

    public string FreedDisplay => FormatHelper.FormatBytes(FreedPhysicalBytes);

    public string SummaryHeadline
    {
        get
        {
            string prefix = IsAutoTriggered
                ? "Tự động giải phóng RAM"
                : !string.IsNullOrWhiteSpace(TargetProcessName)
                    ? $"Thu gọn RAM cho {TargetProcessName}"
                    : "Giải phóng RAM hoàn tất";

            if (FreedPhysicalBytes > 0)
            {
                return $"{prefix}: giải phóng {FreedDisplay} (từ {Before.PercentText} → {After.PercentText})";
            }

            if (ProcessWorkingSetSavedBytes > 0)
            {
                return $"{prefix}: đã thu gọn {FormatHelper.FormatBytes(ProcessWorkingSetSavedBytes)} Working Set ({ProcessesTrimmed} tiến trình) • RAM hiện tại {After.PercentText}";
            }

            if (CacheReducedBytes > 0)
            {
                return $"{prefix}: đã dọn {FormatHelper.FormatBytes(CacheReducedBytes)} bộ đệm chờ • RAM hiện tại {After.PercentText}";
            }

            return $"{prefix}: bộ nhớ đã được tối ưu gọn ({ProcessesTrimmed} tiến trình) • RAM hiện tại {After.PercentText}";
        }
    }
}
