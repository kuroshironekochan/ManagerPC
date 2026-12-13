using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ManagerPC.Models;

public enum CleanGroup
{
    JunkFolder,
    TempFile,
    OldWindowsUpdate
}

public enum CleanupExecutionKind
{
    DirectoryContents,
    FilePatternInDirectory,
    RecycleBin,
    WindowsUpdateDownload,
    DismComponentCleanup
}

public enum UnusedCategory
{
    BrokenDownload,
    OldInstaller,
    OldArchiveOrIso,
    GpuShaderAndDriverCache,
    BrowserAndAppCache,
    DeveloperPackageCache,
    OldBackupOrFirmware,
    LargeUnusedDownload
}

public enum RiskLevel
{
    Safe,
    ReviewRecommended
}

public sealed class FileEntryInfo
{
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime LastModified { get; init; }
    public DateTime LastAccessed { get; init; }
    public string SizeDisplay => FormatHelper.FormatBytes(SizeBytes);
    public string LastModifiedDisplay => LastModified == DateTime.MinValue ? "-" : LastModified.ToString("dd/MM/yyyy HH:mm");
}

public sealed class CleanTargetItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private long _totalBytes;
    private int _fileCount;
    private string _statusText = "Chưa quét";
    private bool _isScanned;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public CleanGroup Group { get; init; }
    public CleanupExecutionKind ExecutionKind { get; init; }
    public string Description { get; init; } = string.Empty;
    public string SafetyNote { get; init; } = string.Empty;
    public bool RequiresAdmin { get; init; }
    public bool DefaultSelected { get; init; } = true;
    public List<string> TargetPaths { get; init; } = new();
    public string? FileSearchPattern { get; init; }
    public int? MinimumAgeDays { get; init; }
    public bool IsCommandBased => ExecutionKind == CleanupExecutionKind.DismComponentCleanup;

    public List<FileEntryInfo> PreviewFiles { get; set; } = new();
    public bool PreviewTruncated { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (_totalBytes != value)
            {
                _totalBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeDisplay));
                OnPropertyChanged(nameof(HasData));
            }
        }
    }

    public int FileCount
    {
        get => _fileCount;
        set
        {
            if (_fileCount != value)
            {
                _fileCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FileCountDisplay));
                OnPropertyChanged(nameof(HasData));
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public bool IsScanned
    {
        get => _isScanned;
        set { if (_isScanned != value) { _isScanned = value; OnPropertyChanged(); } }
    }

    public bool HasData => TotalBytes > 0 || FileCount > 0 || IsCommandBased;

    public string GroupLabel => Group switch
    {
        CleanGroup.JunkFolder => "Thư mục rác",
        CleanGroup.TempFile => "Tệp tạm",
        CleanGroup.OldWindowsUpdate => "Cập nhật Windows cũ",
        _ => "Khác"
    };

    public string GroupBadgeColor => Group switch
    {
        CleanGroup.JunkFolder => "#F59E0B",
        CleanGroup.TempFile => "#38BDF8",
        CleanGroup.OldWindowsUpdate => "#A78BFA",
        _ => "#94A3B8"
    };

    public string PathsDisplay => TargetPaths.Count > 0 ? string.Join(" | ", TargetPaths) : "Hệ thống Windows";
    public string SizeDisplay => IsCommandBased && TotalBytes == 0 ? "Tự động tính" : FormatHelper.FormatBytes(TotalBytes);
    public string FileCountDisplay => IsCommandBased ? "Lệnh DISM chuẩn" : $"{FileCount:N0} tệp";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class UnusedItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _lastCleanStatus = string.Empty;
    private string _lastCleanStatusColor = "#94A3B8";

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public UnusedCategory Category { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;
    public long SizeBytes { get; init; }
    public int FileCount { get; init; } = 1;
    public DateTime LastActivityTime { get; init; }
    public int DaysUnused { get; init; }
    public bool RequiresAdmin { get; init; }

    /// <summary>Giải thích rõ file/thư mục này là gì và dùng để làm gì.</summary>
    public string PurposeExplanation { get; init; } = string.Empty;

    /// <summary>Giải thích rõ tác động nếu người dùng quyết định xóa.</summary>
    public string DeleteImpactExplanation { get; init; } = string.Empty;

    public List<FileEntryInfo> SampleFiles { get; init; } = new();

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public string LastCleanStatus
    {
        get => _lastCleanStatus;
        set
        {
            if (_lastCleanStatus != value)
            {
                _lastCleanStatus = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLastCleanStatus));
            }
        }
    }

    public string LastCleanStatusColor
    {
        get => _lastCleanStatusColor;
        set { if (_lastCleanStatusColor != value) { _lastCleanStatusColor = value; OnPropertyChanged(); } }
    }

    public bool HasLastCleanStatus => !string.IsNullOrEmpty(LastCleanStatus);

    public string SizeDisplay => FormatHelper.FormatBytes(SizeBytes);
    public string LastActivityDisplay => LastActivityTime == DateTime.MinValue
        ? "Không rõ"
        : $"{LastActivityTime:dd/MM/yyyy} ({DaysUnused} ngày)";

    public string CategoryLabel => Category switch
    {
        UnusedCategory.BrokenDownload => "Tải dở bị hỏng",
        UnusedCategory.OldInstaller => "Bộ cài cũ",
        UnusedCategory.OldArchiveOrIso => "File nén / ISO cũ",
        UnusedCategory.GpuShaderAndDriverCache => "Cache GPU / Driver",
        UnusedCategory.BrowserAndAppCache => "Cache trình duyệt / App",
        UnusedCategory.DeveloperPackageCache => "Cache lập trình",
        UnusedCategory.OldBackupOrFirmware => "Backup / Firmware cũ",
        UnusedCategory.LargeUnusedDownload => "File lớn lâu không mở",
        _ => "Khác"
    };

    public string CategoryBadgeColor => Category switch
    {
        UnusedCategory.BrokenDownload => "#EF4444",
        UnusedCategory.OldInstaller => "#F97316",
        UnusedCategory.OldArchiveOrIso => "#EAB308",
        UnusedCategory.GpuShaderAndDriverCache => "#22C55E",
        UnusedCategory.BrowserAndAppCache => "#38BDF8",
        UnusedCategory.DeveloperPackageCache => "#818CF8",
        UnusedCategory.OldBackupOrFirmware => "#EC4899",
        UnusedCategory.LargeUnusedDownload => "#14B8A6",
        _ => "#94A3B8"
    };

    public string RiskLabel => Risk == RiskLevel.Safe ? "An toàn khi xóa" : "Nên xem kỹ trước khi xóa";
    public string TypeLabel => IsDirectory ? $"Thư mục ({FileCount:N0} tệp)" : "Tệp tin";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CleanProgressReport
{
    public string CurrentTarget { get; init; } = string.Empty;
    public string CurrentFile { get; init; } = string.Empty;
    public double Percent { get; init; }
    public long BytesFreedSoFar { get; init; }
    public int FilesDeletedSoFar { get; init; }
}

public enum CleanItemOutcome
{
    FullyCleaned,
    PartiallyCleaned,
    NotCleaned
}

public sealed class CleanItemResult
{
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public CleanItemOutcome Outcome { get; init; }
    public long BytesFreed { get; init; }
    public int FilesDeleted { get; init; }
    public int FilesLocked { get; init; }
    public int FilesAccessDenied { get; init; }
    public int FilesGuardBlocked { get; init; }
    public string ReasonDetail { get; init; } = string.Empty;
    public string ActionHint { get; init; } = string.Empty;

    public int TotalSkipped => FilesLocked + FilesAccessDenied + FilesGuardBlocked;
    public string FreedDisplay => FormatHelper.FormatBytes(BytesFreed);
    public string StatusBadge => Outcome switch
    {
        CleanItemOutcome.FullyCleaned => "✓ Đã xóa sạch",
        CleanItemOutcome.PartiallyCleaned => "⚠ Xóa một phần",
        _ => "✕ Chưa xóa được"
    };
    public string StatusColor => Outcome switch
    {
        CleanItemOutcome.FullyCleaned => "#22C55E",
        CleanItemOutcome.PartiallyCleaned => "#F59E0B",
        _ => "#EF4444"
    };
    public string StatsDisplay => TotalSkipped > 0
        ? $"Đã xóa {FilesDeleted:N0} tệp ({FreedDisplay}) • Còn {TotalSkipped:N0} tệp chưa xóa"
        : $"Đã xóa {FilesDeleted:N0} tệp ({FreedDisplay})";
}

public sealed class CleanResultSummary
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string OperationName { get; init; } = string.Empty;
    public long BytesFreed { get; set; }
    public int FilesDeleted { get; set; }
    public int FilesSkipped { get; set; }
    public int TargetsProcessed { get; set; }
    public List<CleanItemResult> ItemResults { get; } = new();
    public List<string> LockedFilePaths { get; } = new();
    public List<string> Details { get; } = new();
    public List<string> Warnings { get; } = new();

    public string BytesFreedDisplay => FormatHelper.FormatBytes(BytesFreed);
}

public sealed class ActivityLogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string Level { get; init; } = "INFO";
    public string Action { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string TimeDisplay => Timestamp.ToString("HH:mm:ss dd/MM");
    public string LevelColor => Level switch
    {
        "OK" => "#22C55E",
        "WARN" => "#F59E0B",
        "ERR" => "#EF4444",
        _ => "#38BDF8"
    };
}

public sealed class DriveHealthInfo
{
    public string DriveName { get; init; } = "C:\\";
    public string Label { get; init; } = "OS";
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes * 100.0, 1) : 0;
    public string SummaryText => $"Đã dùng {FormatHelper.FormatBytes(UsedBytes)} / {FormatHelper.FormatBytes(TotalBytes)}  •  Còn trống {FormatHelper.FormatBytes(FreeBytes)}";
    public string PercentText => $"{UsedPercent:0.0}%";
    public string BarColor => UsedPercent >= 85 ? "#EF4444" : UsedPercent >= 70 ? "#F59E0B" : "#22C55E";
    public string HealthAdvice => UsedPercent >= 85
        ? "Ổ đĩa đang gần đầy (>85%) — SSD rất dễ nghẽn khi khởi động!"
        : UsedPercent >= 70
            ? "Mức dùng khá cao — nên giữ trống ít nhất 20% cho SSD."
            : "Dung lượng ổ đĩa ở trạng thái tốt.";
}

public static class FormatHelper
{
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int idx = 0;
        while (size >= 1024 && idx < units.Length - 1)
        {
            size /= 1024;
            idx++;
        }
        return idx == 0 ? $"{size:0} {units[idx]}" : $"{size:0.##} {units[idx]}";
    }
}
