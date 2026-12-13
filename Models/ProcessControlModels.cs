using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ManagerPC.Models;

public enum ControlItemKind
{
    ProcessGroup,
    WindowsService
}

public enum ControlCategory
{
    BackgroundUnused,
    AutoRestartService,
    ActiveWindowApp,
    ProtectedSystemCore
}

public enum ServiceStartModeKind
{
    Unknown,
    Automatic,
    Manual,
    Disabled
}

public sealed class ProcessControlItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Id { get; init; } = string.Empty;
    public ControlItemKind Kind { get; init; }
    public ControlCategory Category { get; init; }

    /// <summary>Tên ứng dụng thân thiện hiển thị cho người dùng (VD: Google Chrome, Windows Search).</summary>
    public string AppDisplayName { get; init; } = string.Empty;

    /// <summary>Tên tệp thực thi hoặc tên dịch vụ gốc (VD: chrome.exe hoặc SysMain).</summary>
    public string ExecutableOrServiceName { get; init; } = string.Empty;

    /// <summary>Tên tiến trình gốc không có .exe (dùng cho thao tác Process).</summary>
    public string ProcessName { get; init; } = string.Empty;

    /// <summary>Tên dịch vụ Windows (nếu là Service hoặc tiến trình thuộc Service).</summary>
    public string ServiceName { get; init; } = string.Empty;

    public List<string> BackingServiceNames { get; init; } = new();
    public List<int> ProcessIds { get; init; } = new();
    public int ProcessCount => Kind == ControlItemKind.WindowsService
        ? (IsServiceRunning ? Math.Max(1, ProcessIds.Count) : 0)
        : ProcessIds.Count;

    public string ExecutablePath { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string WindowTitleHint { get; init; } = string.Empty;

    public long WorkingSetBytes { get; init; }
    public long PrivateBytes { get; init; }

    public bool HasVisibleWindow { get; init; }
    public bool IsProtectedCore { get; init; }
    public bool IsCurrentApp { get; init; }
    public bool LikelyAutoRestarts { get; init; }
    public bool RequiresAdminToStopOrChange { get; init; }

    // Trạng thái hiện tại của Process / Service
    public bool IsSuspended { get; init; }
    public bool IsEcoMode { get; init; }
    public bool IsServiceRunning { get; init; }
    public ServiceStartModeKind ServiceStartMode { get; init; } = ServiceStartModeKind.Unknown;
    public bool WasConvertedToOnDemandBySession { get; init; }

    // Nội dung giải thích chi tiết tiếng Việt cho người dùng
    public string ShortSummary { get; init; } = string.Empty;
    public string PurposeExplanation { get; init; } = string.Empty;
    public string AutoRestartExplanation { get; init; } = string.Empty;
    public string ActionImpactExplanation { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsDuplicateGroup => Kind == ControlItemKind.ProcessGroup && ProcessIds.Count >= 2;
    public bool CanControl => !IsProtectedCore && !IsCurrentApp;
    public bool CanSuspendOrResume => CanControl && Kind == ControlItemKind.ProcessGroup;
    public bool CanConsolidateEco => CanControl && Kind == ControlItemKind.ProcessGroup;
    public bool CanStop => CanControl && (Kind == ControlItemKind.ProcessGroup || IsServiceRunning || ServiceStartMode == ServiceStartModeKind.Automatic);
    public bool CanStartOrRestoreService => CanControl && Kind == ControlItemKind.WindowsService && (!IsServiceRunning || WasConvertedToOnDemandBySession);

    public string SizeDisplay => WorkingSetBytes > 0
        ? FormatHelper.FormatBytes(WorkingSetBytes)
        : (Kind == ControlItemKind.WindowsService
            ? (IsServiceRunning ? "Đang chạy" : "Đang tắt")
            : (IsEcoMode || IsSuspended ? "0 B (đã gọn)" : "0 B"));

    public string CategoryLabel => Category switch
    {
        ControlCategory.BackgroundUnused => "Chạy ngầm / Không dùng",
        ControlCategory.AutoRestartService => "Dịch vụ / Hay tự bật lại",
        ControlCategory.ActiveWindowApp => "Đang mở cửa sổ",
        ControlCategory.ProtectedSystemCore => "Hệ thống lõi",
        _ => "Khác"
    };

    public string CategoryColor => Category switch
    {
        ControlCategory.BackgroundUnused => "#38BDF8",
        ControlCategory.AutoRestartService => "#F59E0B",
        ControlCategory.ActiveWindowApp => "#60A5FA",
        ControlCategory.ProtectedSystemCore => "#94A3B8",
        _ => "#94A3B8"
    };

    public string DuplicateBadgeText => IsDuplicateGroup ? $"🧩 {ProcessIds.Count} tiến trình trùng" : string.Empty;
    public bool HasDuplicateBadge => IsDuplicateGroup;

    public string StateBadgeText
    {
        get
        {
            if (IsProtectedCore) return "🔒 Bảo vệ hệ thống";
            if (IsCurrentApp) return "ManagerPC";
            if (IsSuspended) return "⏸ Đang tạm dừng";
            if (IsEcoMode) return "🌿 Đang ngủ chờ (Eco)";
            if (Kind == ControlItemKind.WindowsService)
            {
                if (!IsServiceRunning && ServiceStartMode == ServiceStartModeKind.Manual)
                    return "✓ Tắt • Theo nhu cầu";
                if (!IsServiceRunning && ServiceStartMode == ServiceStartModeKind.Disabled)
                    return "Đã vô hiệu hóa";
                if (IsServiceRunning && ServiceStartMode == ServiceStartModeKind.Automatic)
                    return "🔄 Chạy • Tự bật lại";
                if (IsServiceRunning)
                    return "Đang chạy • Theo nhu cầu";
                return "Đang tắt";
            }
            if (LikelyAutoRestarts) return "🔄 Hay tự bật lại";
            return string.Empty;
        }
    }

    public string StateBadgeColor
    {
        get
        {
            if (IsProtectedCore) return "#94A3B8";
            if (IsSuspended) return "#FBBF24";
            if (IsEcoMode) return "#4ADE80";
            if (Kind == ControlItemKind.WindowsService)
            {
                if (!IsServiceRunning) return "#4ADE80";
                if (ServiceStartMode == ServiceStartModeKind.Automatic) return "#FB923C";
                return "#38BDF8";
            }
            if (LikelyAutoRestarts) return "#FB923C";
            return "#38BDF8";
        }
    }

    public bool HasStateBadge => !string.IsNullOrEmpty(StateBadgeText);

    public string ServiceStartModeLabel => ServiceStartMode switch
    {
        ServiceStartModeKind.Automatic => "Tự động bật cùng Windows (Automatic)",
        ServiceStartModeKind.Manual => "Chỉ bật khi phần mềm/hệ thống cần (Manual)",
        ServiceStartModeKind.Disabled => "Đã vô hiệu hóa (Disabled)",
        _ => Kind == ControlItemKind.ProcessGroup
            ? (BackingServiceNames.Count > 0 ? $"Thuộc dịch vụ: {string.Join(", ", BackingServiceNames)}" : "Tiến trình ứng dụng")
            : "Không xác định"
    };

    public string QuickPauseButtonText => IsSuspended ? "▶" : "⏸";
    public string QuickPauseButtonTooltip => IsSuspended
        ? "Tiếp tục chạy lại ứng dụng này"
        : "Tạm dừng nhanh (0% CPU, giữ nguyên dữ liệu đang mở)";

    public string QuickStopButtonText => Kind == ControlItemKind.WindowsService ? "⏹" : "✕";
    public string QuickStopButtonTooltip => Kind == ControlItemKind.WindowsService
        ? "Tắt dịch vụ & chuyển sang chế độ Theo nhu cầu (tự bật khi cần)"
        : "Tắt ứng dụng / nhóm tiến trình này";

    public string MetadataLine
    {
        get
        {
            var parts = new List<string> { ExecutableOrServiceName };
            if (!string.IsNullOrWhiteSpace(ShortSummary))
                parts.Add(ShortSummary);
            return string.Join("  •  ", parts);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ProcessActionResult
{
    public bool Succeeded { get; init; }
    public bool RequiresAdmin { get; init; }
    public string ActionTitle { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public int AffectedCount { get; init; }
    public int SkippedCount { get; init; }
    public long EstimatedRamSavedBytes { get; init; }
}
