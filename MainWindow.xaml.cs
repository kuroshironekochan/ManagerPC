using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ManagerPC.Models;
using ManagerPC.Services;
using ManagerPC.Views;

namespace ManagerPC;

public partial class MainWindow : Window
{
    private const int MaxLogEntries = 500;

    // Brush tĩnh đã Freeze() để không cấp phát lại SolidColorBrush trên mỗi nhịp timer (0 GC allocation)
    private static readonly SolidColorBrush BrushGreen = FreezeBrush(34, 197, 94);
    private static readonly SolidColorBrush BrushGreenText = FreezeBrush(74, 222, 128);
    private static readonly SolidColorBrush BrushGreenBorder = FreezeBrush(21, 128, 61);
    private static readonly SolidColorBrush BrushGreenBg = FreezeBrush(14, 36, 28);
    private static readonly SolidColorBrush BrushGreenBadgeBg = FreezeBrush(18, 43, 32);

    private static readonly SolidColorBrush BrushAmber = FreezeBrush(245, 158, 11);
    private static readonly SolidColorBrush BrushAmberText = FreezeBrush(251, 191, 36);
    private static readonly SolidColorBrush BrushAmberBorder = FreezeBrush(217, 119, 6);
    private static readonly SolidColorBrush BrushAmberBg = FreezeBrush(38, 26, 12);
    private static readonly SolidColorBrush BrushAmberBadgeBg = FreezeBrush(43, 33, 18);

    private static readonly SolidColorBrush BrushRed = FreezeBrush(239, 68, 68);
    private static readonly SolidColorBrush BrushRedText = FreezeBrush(248, 113, 113);
    private static readonly SolidColorBrush BrushRedBorder = FreezeBrush(220, 38, 38);
    private static readonly SolidColorBrush BrushRedBadgeBg = FreezeBrush(54, 18, 22);

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush GetHealthBarBrush(double usedPercent) =>
        usedPercent >= 85 ? BrushRed : usedPercent >= 70 ? BrushAmber : BrushGreen;

    private readonly QuickCleanService _quickCleanService = new();
    private readonly UnusedFilesAnalyzer _unusedAnalyzer = new();
    private readonly RamOptimizerService _ramService = new();
    private readonly ProcessControlService _processControlService;
    private readonly DispatcherTimer _ramTimer = new();

    private readonly List<CleanTargetItem> _allQuickTargets;
    private List<UnusedItem> _allUnusedItems = new();
    private List<ProcessMemoryGroupItem> _allRamProcesses = new();
    private List<ProcessControlItem> _allProcessControlItems = new();
    private RamSnapshot _latestRamSnapshot = new();
    private readonly ObservableCollection<ActivityLogEntry> _logs = new();

    private CancellationTokenSource? _activeCts;
    private bool _isBusy;
    private bool _isRamOptimizing;
    private bool _isRamProcessRefreshing;
    private bool _isProcManagerBusy;
    private bool _autoOptimizeRamEnabled;
    private int _autoOptimizeRamThreshold = 80;
    private DateTime _lastAutoOptimizeUtc = DateTime.MinValue;
    private int _ramTickCounter;
    private long _sessionFreedBytes;
    private long _sessionRamFreedBytes;
    private int _unusedDaysThreshold = 30;

    public MainWindow()
    {
        InitializeComponent();
        _processControlService = new ProcessControlService(_ramService);

        _allQuickTargets = _quickCleanService.CreateDefaultTargets();
        QuickCleanList.ItemsSource = _allQuickTargets;
        ActivityLogList.ItemsSource = _logs;
        ProtectedZonesList.ItemsSource = SafetyGuard.GetProtectedZonesSummary();

        UpdateAdminStatusUI();
        RefreshDriveCard();
        RefreshRamSnapshotUI(forceAll: true);

        _ramTimer.Interval = TimeSpan.FromSeconds(2);
        _ramTimer.Tick += RamTimer_Tick;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AddLog("INFO", "Khởi động ứng dụng",
            ShellHelper.IsRunningAsAdministrator()
                ? "Đang chạy với quyền Quản trị viên (Admin)."
                : "Đang chạy với quyền người dùng thường (có thể bấm 'Chạy quyền Admin' bất cứ lúc nào).");

        _ramTimer.Start();
        _ = RefreshRamProcessesAsync();
        _ = RefreshProcessManagerAsync();

        await RunFullScanAsync();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        int suspendedCount = _processControlService.GetSuspendedGroupCount();
        if (suspendedCount <= 0) return;

        var choice = MessageBox.Show(
            this,
            $"Hiện có {suspendedCount} ứng dụng đang ở trạng thái Tạm dừng (đóng băng) bởi ManagerPC.\n\n" +
            "• Chọn 'Yes': Tự động bật lại (Tiếp tục chạy) tất cả ứng dụng đang tạm dừng rồi thoát.\n" +
            "• Chọn 'No': Giữ nguyên trạng thái tạm dừng và thoát ManagerPC.\n" +
            "• Chọn 'Cancel': Ở lại ManagerPC.",
            "Khôi phục ứng dụng đang tạm dừng?",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (choice == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (choice == MessageBoxResult.Yes)
        {
            _processControlService.ResumeAllSuspendedAsync().GetAwaiter().GetResult();
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _ramTimer.Stop();
        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _activeCts = null;
    }

    // ===================== QUYỀN ADMIN & Ổ ĐĨA =====================

    private void UpdateAdminStatusUI()
    {
        bool isAdmin = ShellHelper.IsRunningAsAdministrator();
        if (isAdmin)
        {
            AdminStatusCard.Background = BrushGreenBg;
            AdminStatusCard.BorderBrush = BrushGreenBorder;
            AdminStatusTitle.Text = "🛡 Quyền Quản trị viên (Admin)";
            AdminStatusTitle.Foreground = BrushGreenText;
            AdminStatusDesc.Text = "Đầy đủ quyền xóa Windows Temp, Windows Update cũ, chạy DISM, chuyển dịch vụ Theo nhu cầu và dọn Standby RAM.";
            ElevateAdminBtn.Visibility = Visibility.Collapsed;
            if (RamAdminNoticeBox != null) RamAdminNoticeBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            AdminStatusCard.Background = BrushAmberBg;
            AdminStatusCard.BorderBrush = BrushAmberBorder;
            AdminStatusTitle.Text = "⚠ Quyền người dùng thường";
            AdminStatusTitle.Foreground = BrushAmberText;
            AdminStatusDesc.Text = "Nâng lên quyền Admin để xóa Windows Temp, Windows Update cũ, đổi dịch vụ nền và dọn Standby List RAM.";
            ElevateAdminBtn.Visibility = Visibility.Visible;
            if (RamAdminNoticeBox != null) RamAdminNoticeBox.Visibility = Visibility.Visible;
        }
    }

    private void ElevateAdminBtn_Click(object sender, RoutedEventArgs e) => TryElevateToAdmin();

    private void TryElevateToAdmin()
    {
        if (ShellHelper.RelaunchAsAdministrator(out var error))
        {
            Application.Current.Shutdown();
        }
        else if (!string.IsNullOrEmpty(error))
        {
            AddLog("WARN", "Nâng quyền Admin", error);
            MessageBox.Show(this, error, "Nâng quyền Quản trị viên", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RefreshDriveCard()
    {
        var info = ShellHelper.GetSystemDriveHealth();
        DriveTitleText.Text = $"Ổ hệ thống ({info.DriveName.TrimEnd('\\')} — {info.Label})";
        DrivePercentText.Text = info.PercentText;
        DriveUsageBar.Value = info.UsedPercent;
        var brush = GetHealthBarBrush(info.UsedPercent);
        DrivePercentText.Foreground = brush;
        DriveUsageBar.Foreground = brush;
        DriveDetailText.Text = info.SummaryText;
        DriveAdviceText.Text = info.HealthAdvice;
    }

    // ===================== QUÉT HỆ THỐNG =====================

    private async Task RunFullScanAsync()
    {
        if (_isBusy) return;
        SetBusy(true, "Đang quét rác, tệp tạm và phân tích file lâu không dùng...");
        FooterProgressBar.IsIndeterminate = true;
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        try
        {
            var statusReporter = new Progress<string>(msg => FooterStatusText.Text = msg);

            await _quickCleanService.ScanTargetsAsync(_allQuickTargets, statusReporter, _activeCts.Token);
            ApplyQuickFilter();
            UpdateQuickSummaries();

            _allUnusedItems = await _unusedAnalyzer.AnalyzeAsync(_unusedDaysThreshold, statusReporter, _activeCts.Token);
            ApplyUnusedFilter();
            UpdateUnusedSummaries();
            RefreshDriveCard();

            long quickBytes = _allQuickTargets.Sum(t => t.TotalBytes);
            long unusedBytes = _allUnusedItems.Sum(i => i.SizeBytes);

            FooterStatusText.Text = $"Quét hoàn tất • Dọn nhanh: {FormatHelper.FormatBytes(quickBytes)} • File lâu không dùng/Cache: {FormatHelper.FormatBytes(unusedBytes)}";
            AddLog("OK", "Quét hệ thống", $"Phát hiện {FormatHelper.FormatBytes(quickBytes)} rác/tạm và {_allUnusedItems.Count} mục lâu không dùng ({FormatHelper.FormatBytes(unusedBytes)}).");
        }
        catch (OperationCanceledException)
        {
            FooterStatusText.Text = "Đã dừng quét theo yêu cầu.";
            AddLog("WARN", "Quét hệ thống", "Người dùng đã hủy quá trình quét.");
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Lỗi khi quét: {ex.Message}";
            AddLog("ERR", "Quét hệ thống", ex.Message);
        }
        finally
        {
            FooterProgressBar.IsIndeterminate = false;
            FooterProgressBar.Value = 0;
            SetBusy(false);
        }
    }

    private async Task RescanUnusedOnlyAsync()
    {
        if (_isBusy) return;
        SetBusy(true, $"Đang lọc lại file lâu không dùng (> {_unusedDaysThreshold} ngày)...");
        FooterProgressBar.IsIndeterminate = true;
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        try
        {
            var statusReporter = new Progress<string>(msg => FooterStatusText.Text = msg);
            _allUnusedItems = await _unusedAnalyzer.AnalyzeAsync(_unusedDaysThreshold, statusReporter, _activeCts.Token);
            ApplyUnusedFilter();
            UpdateUnusedSummaries();
            FooterStatusText.Text = $"Đã cập nhật danh sách file lâu không dùng (> {_unusedDaysThreshold} ngày): {_allUnusedItems.Count} mục.";
        }
        catch (OperationCanceledException)
        {
            FooterStatusText.Text = "Đã dừng quét.";
        }
        finally
        {
            FooterProgressBar.IsIndeterminate = false;
            FooterProgressBar.Value = 0;
            SetBusy(false);
        }
    }

    // ===================== TAB 1: DỌN NHANH & NÚT XÓA TẤT CẢ =====================

    private void ApplyQuickFilter()
    {
        if (QuickCleanList == null || QuickGroupFilter == null) return;
        int idx = QuickGroupFilter.SelectedIndex;
        IEnumerable<CleanTargetItem> view = idx switch
        {
            1 => _allQuickTargets.Where(t => t.Group == CleanGroup.JunkFolder),
            2 => _allQuickTargets.Where(t => t.Group == CleanGroup.TempFile),
            3 => _allQuickTargets.Where(t => t.Group == CleanGroup.OldWindowsUpdate),
            _ => _allQuickTargets
        };
        QuickCleanList.ItemsSource = view.ToList();
    }

    private void UpdateQuickSummaries()
    {
        long totalBytes = _allQuickTargets.Sum(t => t.TotalBytes);
        int totalFiles = _allQuickTargets.Sum(t => t.FileCount);
        QuickTotalSizeText.Text = FormatHelper.FormatBytes(totalBytes);
        QuickTotalFilesText.Text = $"{totalFiles:N0} tệp thuộc 3 nhóm an toàn";
        NavQuickBadge.Text = FormatHelper.FormatBytes(totalBytes);

        var selected = _allQuickTargets.Where(t => t.IsSelected && t.HasData).ToList();
        CleanSelectedQuickBtn.Content = selected.Count > 0
            ? $"Xóa mục đã chọn ({selected.Count})"
            : "Xóa mục đã chọn";
    }

    private void QuickGroupFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyQuickFilter();

    private void QuickItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateQuickSummaries();

    private void PreviewQuickItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not CleanTargetItem item) return;

        if (item.IsCommandBased)
        {
            MessageBox.Show(this,
                "Hạng mục này chạy trực tiếp công cụ chính thức của Microsoft:\nDISM.exe /Online /Cleanup-Image /StartComponentCleanup\n\nWindows sẽ tự rà soát và dọn các gói bản vá cũ đã bị thay thế trong WinSxS một cách an toàn tuyệt đối (không xóa tay tệp hệ thống).",
                item.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new FilePreviewDialog(
            title: item.Name,
            subtitle: $"{item.Description}  •  Tổng: {item.SizeDisplay} ({item.FileCount:N0} tệp)",
            files: item.PreviewFiles,
            isTruncated: item.PreviewTruncated,
            totalRealCount: item.FileCount)
        {
            Owner = this
        };
        dlg.ShowDialog();
    }

    private async void CleanAllQuickBtn_Click(object sender, RoutedEventArgs e)
    {
        // "Xóa tất cả" chỉ xử lý 3 nhóm an toàn (Thư mục rác + Tệp tạm + Bản cập nhật Windows cũ)
        // DISM WinSxS chỉ chạy kèm khi người dùng đã tích chọn vì DISM mất 1-3 phút
        var targets = _allQuickTargets
            .Where(t => t.IsCommandBased ? t.IsSelected : (t.TotalBytes > 0 || t.FileCount > 0))
            .ToList();

        if (targets.Count == 0)
        {
            MessageBox.Show(this, "Máy tính hiện không có file rác, tệp tạm hay bộ đệm cập nhật cũ nào cần dọn!", "Đã sạch sẽ", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ConfirmAndExecuteQuickCleanAsync(
            targets,
            dialogTitle: "Xác nhận Xóa tất cả (Thư mục rác, Tệp tạm & Bản cập nhật cũ)",
            operationName: "Dọn nhanh — Xóa tất cả",
            confirmButtonText: "⚡ Xác nhận Xóa tất cả");
    }

    private async void CleanSelectedQuickBtn_Click(object sender, RoutedEventArgs e)
    {
        var targets = _allQuickTargets.Where(t => t.IsSelected && t.HasData).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "Vui lòng tích chọn ít nhất 1 hạng mục đang có dữ liệu để xóa.", "Chưa chọn mục", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ConfirmAndExecuteQuickCleanAsync(
            targets,
            dialogTitle: "Xác nhận xóa các mục Dọn nhanh đã chọn",
            operationName: "Dọn nhanh — Mục đã chọn",
            confirmButtonText: "Xác nhận xóa ngay");
    }

    private async Task ConfirmAndExecuteQuickCleanAsync(
        List<CleanTargetItem> targets,
        string dialogTitle,
        string operationName,
        string confirmButtonText)
    {
        if (_isBusy) return;

        long estBytes = targets.Sum(t => t.TotalBytes);
        int estFiles = targets.Sum(t => t.FileCount);
        bool needsAdminBanner = !ShellHelper.IsRunningAsAdministrator() && targets.Any(t => t.RequiresAdmin);

        var confirmItems = targets.Select(t =>
        {
            string sample = t.IsCommandBased
                ? "Chạy lệnh chuẩn DISM /StartComponentCleanup"
                : t.PreviewFiles.Count > 0
                    ? "Ví dụ: " + string.Join(", ", t.PreviewFiles.Take(3).Select(f => $"{f.Name} ({f.SizeDisplay})"))
                    : t.SafetyNote;

            return new ConfirmItemView
            {
                Title = $"{t.Name}  [{t.GroupLabel}]" + (t.RequiresAdmin ? "  (Cần Admin)" : string.Empty),
                PathInfo = t.PathsDisplay,
                SampleInfo = sample,
                SizeDisplay = t.SizeDisplay,
                CountDisplay = t.FileCountDisplay
            };
        }).ToList();

        var confirmDlg = new ConfirmDeleteDialog(
            title: dialogTitle,
            summary: $"Sẽ xử lý {targets.Count} hạng mục • {estFiles:N0} tệp • Ước tính giải phóng {FormatHelper.FormatBytes(estBytes)}",
            items: confirmItems,
            showAdminWarning: needsAdminBanner,
            showRecycleBinOption: false,
            confirmButtonText: confirmButtonText)
        {
            Owner = this
        };

        bool? result = confirmDlg.ShowDialog();
        if (confirmDlg.RequestAdminElevation)
        {
            TryElevateToAdmin();
            return;
        }
        if (result != true) return;

        SetBusy(true, $"Đang thực hiện {operationName}...");
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<CleanProgressReport>(r =>
            {
                FooterProgressBar.Value = r.Percent;
                FooterStatusText.Text = $"[{r.CurrentTarget}] Đang xử lý: {r.CurrentFile}  •  Đã giải phóng: {FormatHelper.FormatBytes(r.BytesFreedSoFar)}";
            });

            var summary = await _quickCleanService.ExecuteCleanAsync(targets, operationName, progress, _activeCts.Token);
            _sessionFreedBytes += summary.BytesFreed;
            UpdateSessionFreedText();

            foreach (var d in summary.Details) AddLog("OK", operationName, d);
            foreach (var w in summary.Warnings) AddLog("WARN", operationName, w);

            // Quét lại nhanh QuickClean targets & dung lượng ổ C
            var scanProg = new Progress<string>(m => FooterStatusText.Text = m);
            await _quickCleanService.ScanTargetsAsync(_allQuickTargets, scanProg, _activeCts.Token);
            ApplyQuickFilter();
            UpdateQuickSummaries();
            RefreshDriveCard();

            FooterStatusText.Text = $"Hoàn tất {operationName}: giải phóng {summary.BytesFreedDisplay} ({summary.FilesDeleted:N0} tệp đã xóa, {summary.FilesSkipped:N0} tệp đang dùng được bỏ qua).";

            bool canElevate = !ShellHelper.IsRunningAsAdministrator() &&
                              summary.ItemResults.Any(r => r.FilesAccessDenied > 0 || r.ActionHint.Contains("Admin", StringComparison.OrdinalIgnoreCase));
            var resultDlg = new CleanResultDialog(summary, canElevate) { Owner = this };
            resultDlg.ShowDialog();
            if (resultDlg.RequestAdminElevation)
            {
                TryElevateToAdmin();
            }
        }
        catch (OperationCanceledException)
        {
            FooterStatusText.Text = "Đã dừng quá trình dọn dẹp.";
            AddLog("WARN", operationName, "Người dùng đã hủy giữa chừng.");
        }
        catch (Exception ex)
        {
            AddLog("ERR", operationName, ex.Message);
            MessageBox.Show(this, ex.Message, "Lỗi dọn dẹp", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            FooterProgressBar.Value = 0;
            SetBusy(false);
        }
    }

    // ===================== TAB 2: FILE LÂU KHÔNG DÙNG & CACHE =====================

    private void ApplyUnusedFilter()
    {
        if (UnusedFilesList == null || UnusedCategoryFilter == null) return;

        string query = UnusedSearchBox?.Text?.Trim() ?? string.Empty;
        int catIdx = UnusedCategoryFilter.SelectedIndex;

        IEnumerable<UnusedItem> filtered = _allUnusedItems;
        if (catIdx > 0)
        {
            UnusedCategory targetCat = (UnusedCategory)(catIdx - 1);
            filtered = filtered.Where(i => i.Category == targetCat);
        }

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.PurposeExplanation.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        UnusedFilesList.ItemsSource = filtered.ToList();
        UpdateUnusedSelectedBar();
    }

    private void UpdateUnusedSummaries()
    {
        long totalBytes = _allUnusedItems.Sum(i => i.SizeBytes);
        UnusedTotalSizeText.Text = FormatHelper.FormatBytes(totalBytes);
        UnusedTotalItemsText.Text = $"{_allUnusedItems.Count} mục cần bạn tự xem xét";
        NavUnusedBadge.Text = _allUnusedItems.Count.ToString();
        UpdateUnusedSelectedBar();
    }

    private void UpdateUnusedSelectedBar()
    {
        var selected = _allUnusedItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            UnusedSelectedSummary.Text = "Chưa chọn mục nào — bạn hoàn toàn chủ động quyết định xóa hay giữ.";
            DeleteUnusedSelectedBtn.IsEnabled = false;
        }
        else
        {
            long bytes = selected.Sum(i => i.SizeBytes);
            UnusedSelectedSummary.Text = $"Bạn đã tự chọn {selected.Count} mục • Ước tính giải phóng {FormatHelper.FormatBytes(bytes)}";
            DeleteUnusedSelectedBtn.IsEnabled = !_isBusy;
        }
    }

    private void UnusedFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyUnusedFilter();

    private void UnusedSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UnusedSearchPlaceholder.Visibility = string.IsNullOrEmpty(UnusedSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyUnusedFilter();
    }

    private async void UnusedDaysCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (UnusedDaysCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int days))
        {
            if (days != _unusedDaysThreshold)
            {
                _unusedDaysThreshold = days;
                await RescanUnusedOnlyAsync();
            }
        }
    }

    private void UnusedFilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UnusedFilesList.SelectedItem is UnusedItem item)
        {
            DetailEmptyText.Visibility = Visibility.Collapsed;
            DetailContentPanel.Visibility = Visibility.Visible;

            DetailNameText.Text = item.Name;
            DetailCategoryText.Text = item.CategoryLabel;
            DetailSizeText.Text = item.SizeDisplay;
            DetailAgeText.Text = item.LastActivityDisplay;
            DetailPathBox.Text = item.FullPath;
            DetailPurposeText.Text = item.PurposeExplanation;
            DetailImpactText.Text = item.DeleteImpactExplanation;
            PreviewUnusedDirBtn.Visibility = item.IsDirectory && item.SampleFiles.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else
        {
            DetailEmptyText.Visibility = Visibility.Visible;
            DetailContentPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void UnusedItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateUnusedSelectedBar();

    private void ClearUnusedSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allUnusedItems) item.IsSelected = false;
        UpdateUnusedSelectedBar();
    }

    private void RevealUnusedItem_Click(object sender, RoutedEventArgs e)
    {
        if (UnusedFilesList.SelectedItem is UnusedItem item)
            ShellHelper.RevealInExplorer(item.FullPath);
    }

    private void PreviewUnusedDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UnusedFilesList.SelectedItem is not UnusedItem item || !item.IsDirectory) return;
        var dlg = new FilePreviewDialog(
            title: item.Name,
            subtitle: $"{item.FullPath}  •  Tổng: {item.SizeDisplay} ({item.FileCount:N0} tệp)",
            files: item.SampleFiles,
            isTruncated: item.FileCount > item.SampleFiles.Count,
            totalRealCount: item.FileCount)
        {
            Owner = this
        };
        dlg.ShowDialog();
    }

    private async void DeleteUnusedSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _allUnusedItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;

        long totalBytes = selected.Sum(i => i.SizeBytes);
        bool needsAdmin = !ShellHelper.IsRunningAsAdministrator() && selected.Any(i => i.RequiresAdmin);
        bool hasSingleFiles = selected.Any(i => !i.IsDirectory);

        var confirmItems = selected.Select(i => new ConfirmItemView
        {
            Title = $"{i.Name}  [{i.CategoryLabel}]" + (i.RequiresAdmin ? "  (Cần Admin)" : string.Empty),
            PathInfo = i.FullPath,
            SampleInfo = i.DeleteImpactExplanation,
            SizeDisplay = i.SizeDisplay,
            CountDisplay = i.TypeLabel
        }).ToList();

        var confirmDlg = new ConfirmDeleteDialog(
            title: "Xác nhận xóa các file không dùng / cache bạn đã chọn",
            summary: $"Bạn đã chọn {selected.Count} mục • Ước tính giải phóng {FormatHelper.FormatBytes(totalBytes)}",
            items: confirmItems,
            showAdminWarning: needsAdmin,
            showRecycleBinOption: hasSingleFiles,
            confirmButtonText: "🗑 Xác nhận xóa mục đã chọn")
        {
            Owner = this
        };

        bool? result = confirmDlg.ShowDialog();
        if (confirmDlg.RequestAdminElevation)
        {
            TryElevateToAdmin();
            return;
        }
        if (result != true) return;

        SetBusy(true, "Đang xóa các mục không dùng bạn đã chọn...");
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<CleanProgressReport>(r =>
            {
                FooterProgressBar.Value = r.Percent;
                FooterStatusText.Text = $"Đang xử lý: {r.CurrentTarget} • Đã giải phóng {FormatHelper.FormatBytes(r.BytesFreedSoFar)}";
            });

            var summary = await _unusedAnalyzer.DeleteSelectedUnusedAsync(
                selected,
                sendToRecycleBin: hasSingleFiles && confirmDlg.SendToRecycleBin,
                progress,
                _activeCts.Token);

            _sessionFreedBytes += summary.BytesFreed;
            UpdateSessionFreedText();

            foreach (var d in summary.Details) AddLog("OK", summary.OperationName, d);
            foreach (var w in summary.Warnings) AddLog("WARN", summary.OperationName, w);

            // Quét lại danh sách Unused và gắn trạng thái kết quả vừa xóa lên các mục còn tồn tại (nếu có tệp đang bị khóa)
            var statusProg = new Progress<string>(m => FooterStatusText.Text = m);
            _allUnusedItems = await _unusedAnalyzer.AnalyzeAsync(_unusedDaysThreshold, statusProg, _activeCts.Token);

            var resultByPath = summary.ItemResults
                .GroupBy(r => SafetyGuard.NormalizePath(r.Path), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var item in _allUnusedItems)
            {
                var normPath = SafetyGuard.NormalizePath(item.FullPath);
                if (resultByPath.TryGetValue(normPath, out var res))
                {
                    if (res.Outcome == CleanItemOutcome.PartiallyCleaned)
                    {
                        item.LastCleanStatus = $"⚠ Vừa xóa {res.FilesDeleted:N0} tệp ({res.FreedDisplay}) — còn lại đang bị khóa/hạn chế. {res.ActionHint}";
                        item.LastCleanStatusColor = "#FBBF24";
                    }
                    else if (res.Outcome == CleanItemOutcome.NotCleaned)
                    {
                        item.LastCleanStatus = $"✕ Chưa xóa được: {res.ReasonDetail} {res.ActionHint}";
                        item.LastCleanStatusColor = "#F87171";
                    }
                }
            }

            ApplyUnusedFilter();
            UpdateUnusedSummaries();
            await _quickCleanService.ScanTargetsAsync(
                _allQuickTargets.Where(t => t.ExecutionKind == CleanupExecutionKind.RecycleBin).ToList(),
                statusProg,
                _activeCts.Token);
            UpdateQuickSummaries();
            RefreshDriveCard();

            FooterStatusText.Text = $"Hoàn tất: đã giải phóng {summary.BytesFreedDisplay} ({summary.FilesDeleted:N0} tệp).";

            bool canElevate = !ShellHelper.IsRunningAsAdministrator() &&
                              summary.ItemResults.Any(r => r.FilesAccessDenied > 0 || r.ActionHint.Contains("Admin", StringComparison.OrdinalIgnoreCase));
            var resultDlg = new CleanResultDialog(summary, canElevate) { Owner = this };
            resultDlg.ShowDialog();
            if (resultDlg.RequestAdminElevation)
            {
                TryElevateToAdmin();
            }
        }
        catch (OperationCanceledException)
        {
            FooterStatusText.Text = "Đã dừng theo yêu cầu.";
        }
        finally
        {
            FooterProgressBar.Value = 0;
            SetBusy(false);
        }
    }

    // ===================== TAB 2: GIẢI PHÓNG RAM =====================

    private void RefreshRamSnapshotUI(bool forceAll = false)
    {
        var snap = _ramService.GetSnapshot();
        _latestRamSnapshot = snap;

        var barBrush = GetHealthBarBrush(snap.UsedPercent);

        // Top Dashboard RAM Card (luôn hiển thị ở mọi tab)
        RamDashPercentText.Text = snap.PercentText;
        RamDashPercentText.Foreground = barBrush;
        RamDashUsageBar.Value = snap.UsedPercent;
        RamDashUsageBar.Foreground = barBrush;
        RamDashDetailText.Text = snap.DashboardDetailText;
        RamDashAdviceText.Text = snap.UsedPercent >= 85
            ? "RAM gần đầy!"
            : snap.UsedPercent >= 70
                ? "Mức dùng khá cao"
                : "Trạng thái tốt";
        RamDashAdviceText.Foreground = barBrush;

        // Sidebar RAM Badge
        NavRamBadge.Text = $"{Math.Round(snap.UsedPercent):0}%";
        NavRamBadge.Foreground = barBrush;
        NavRamBadgeBorder.Background = snap.UsedPercent >= 85
            ? BrushRedBadgeBg
            : snap.UsedPercent >= 70
                ? BrushAmberBadgeBg
                : BrushGreenBadgeBg;

        // Chỉ cập nhật UI chi tiết của Tab RAM khi tab đang mở (hoặc lúc khởi tạo) để tránh vẽ thừa
        if (!forceAll && RamOptimizerPanel.Visibility != Visibility.Visible)
            return;

        RamMainPercentText.Text = snap.PercentText;
        RamMainPercentText.Foreground = barBrush;
        RamMainUsageBar.Value = snap.UsedPercent;
        RamMainUsageBar.Foreground = barBrush;

        RamUsedStatText.Text = $"{snap.UsedDisplay} / {snap.TotalDisplay}";
        RamAvailableStatText.Text = snap.AvailableDisplay;
        RamCacheStatText.Text = snap.SystemCacheDisplay;
        RamCommitStatText.Text = snap.CommitDisplay;

        if (snap.UsedPercent >= 85)
        {
            RamHealthBadgeText.Text = "Cần giải phóng";
            RamHealthBadgeText.Foreground = BrushRedText;
            RamHealthBadgeBorder.Background = BrushRedBadgeBg;
            RamHealthBadgeBorder.BorderBrush = BrushRedBorder;
        }
        else if (snap.UsedPercent >= 70)
        {
            RamHealthBadgeText.Text = "Dùng khá cao";
            RamHealthBadgeText.Foreground = BrushAmberText;
            RamHealthBadgeBorder.Background = BrushAmberBadgeBg;
            RamHealthBadgeBorder.BorderBrush = BrushAmberBorder;
        }
        else
        {
            RamHealthBadgeText.Text = "Ổn định";
            RamHealthBadgeText.Foreground = BrushGreenText;
            RamHealthBadgeBorder.Background = BrushGreenBg;
            RamHealthBadgeBorder.BorderBrush = BrushGreenBorder;
        }
    }

    private async Task RefreshRamProcessesAsync()
    {
        if (_isRamProcessRefreshing) return;
        _isRamProcessRefreshing = true;

        try
        {
            long totalPhys = _latestRamSnapshot.TotalBytes;
            uint procCount = _latestRamSnapshot.ProcessCount;
            var groups = await Task.Run(() => _ramService.GetTopMemoryProcesses(totalPhys, maxGroups: 80));

            _allRamProcesses = groups;
            ApplyRamProcessFilter();
            RamProcessCountText.Text = procCount > 0
                ? $"Top {groups.Count} nhóm ứng dụng • Tổng {procCount:N0} tiến trình đang chạy"
                : $"Top {groups.Count} nhóm ứng dụng đang chiếm RAM";
        }
        catch
        {
            // Bỏ qua lỗi thoáng qua khi tiến trình thay đổi nhanh
        }
        finally
        {
            _isRamProcessRefreshing = false;
        }
    }

    private void ApplyRamProcessFilter()
    {
        if (RamProcessList == null) return;
        var scrollViewer = FindVisualChild<ScrollViewer>(RamProcessList);
        double previousOffset = scrollViewer?.VerticalOffset ?? 0;

        string query = RamProcessSearchBox?.Text?.Trim() ?? string.Empty;
        IEnumerable<ProcessMemoryGroupItem> view = _allRamProcesses;
        if (!string.IsNullOrEmpty(query))
        {
            view = view.Where(p =>
                p.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        RamProcessList.ItemsSource = view.ToList();

        if (scrollViewer != null && previousOffset > 0)
        {
            scrollViewer.ScrollToVerticalOffset(previousOffset);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private async void RamTimer_Tick(object? sender, EventArgs e)
    {
        RefreshRamSnapshotUI();
        _ramTickCounter++;

        // Làm mới danh sách tiến trình mỗi 4 giây khi đang mở tab Giải phóng RAM
        if (RamOptimizerPanel.Visibility == Visibility.Visible && _ramTickCounter % 2 == 0)
        {
            await RefreshRamProcessesAsync();
        }

        // Kiểm tra Tự động giải phóng RAM khi vượt ngưỡng (giãn cách tối thiểu 60 giây để tránh lặp liên tục)
        if (_autoOptimizeRamEnabled &&
            !_isRamOptimizing &&
            !_isBusy &&
            _latestRamSnapshot.UsedPercent >= _autoOptimizeRamThreshold &&
            (DateTime.UtcNow - _lastAutoOptimizeUtc).TotalSeconds >= 60)
        {
            _lastAutoOptimizeUtc = DateTime.UtcNow;
            await ExecuteRamOptimizationAsync(isAutoTriggered: true);
        }
    }

    private RamOptimizeOptions ReadRamOptionsFromUI() => new()
    {
        TrimProcessWorkingSets = OptTrimWorkingSetsCheck.IsChecked == true,
        PurgeLowPriorityStandbyList = OptLowPriorityStandbyCheck.IsChecked == true,
        CombineMemoryLists = OptCombineMemoryCheck.IsChecked == true,
        TrimSystemFileCache = OptSystemCacheCheck.IsChecked == true,
        PurgeAllStandbyAndModified = OptDeepPurgeStandbyCheck.IsChecked == true
    };

    private async void OptimizeRamBtn_Click(object sender, RoutedEventArgs e)
    {
        var opts = ReadRamOptionsFromUI();
        if (!opts.HasAnyEnabled)
        {
            MessageBox.Show(this, "Vui lòng chọn ít nhất 1 phương thức giải phóng RAM ở khung bên phải.", "Chưa chọn phương thức", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await ExecuteRamOptimizationAsync(isAutoTriggered: false);
    }

    private async void QuickFreeRamDashBtn_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteRamOptimizationAsync(isAutoTriggered: false);
    }

    private async Task ExecuteRamOptimizationAsync(bool isAutoTriggered)
    {
        if (_isRamOptimizing) return;

        var options = ReadRamOptionsFromUI();
        if (!options.HasAnyEnabled)
            options.TrimProcessWorkingSets = true;

        SetRamOptimizingState(true, isAutoTriggered
            ? $"RAM đạt {_latestRamSnapshot.PercentText} (≥ {_autoOptimizeRamThreshold}%) — đang tự động giải phóng..."
            : "Đang giải phóng bộ nhớ RAM an toàn...");

        try
        {
            var statusReporter = new Progress<string>(msg =>
            {
                if (!_isBusy) FooterStatusText.Text = msg;
            });

            var result = await _ramService.OptimizeAsync(options, isAutoTriggered, statusReporter);
            ApplyRamOptimizeResult(result);
        }
        catch (Exception ex)
        {
            AddLog("ERR", "Giải phóng RAM", ex.Message);
            if (!_isBusy) FooterStatusText.Text = $"Lỗi giải phóng RAM: {ex.Message}";
        }
        finally
        {
            SetRamOptimizingState(false);
        }
    }

    private async void TrimSingleProcessBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isRamOptimizing) return;
        if (sender is not Button btn || btn.Tag is not ProcessMemoryGroupItem item) return;

        SetRamOptimizingState(true, $"Đang thu gọn RAM cho {item.DisplayName}...");
        try
        {
            var result = await _ramService.TrimProcessGroupAsync(item.ProcessName, item.ProcessIds);
            ApplyRamOptimizeResult(result);
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"Thu gọn RAM ({item.ProcessName})", ex.Message);
        }
        finally
        {
            SetRamOptimizingState(false);
        }
    }

    private void ApplyRamOptimizeResult(RamOptimizeResult result)
    {
        _sessionRamFreedBytes += result.FreedPhysicalBytes;
        UpdateSessionFreedText();
        RefreshRamSnapshotUI();
        _ = RefreshRamProcessesAsync();

        RamResultHeadlineText.Text = $"✓ {result.SummaryHeadline}  ({result.Timestamp:HH:mm:ss})";
        RamResultStepsList.ItemsSource = result.Steps;
        RamResultElevateBtn.Visibility = result.AnyStepNeededAdmin && !ShellHelper.IsRunningAsAdministrator()
            ? Visibility.Visible
            : Visibility.Collapsed;
        RamResultBanner.Visibility = Visibility.Visible;

        if (!_isBusy)
            FooterStatusText.Text = result.SummaryHeadline;

        string actionLabel = result.IsAutoTriggered
            ? "Tự động giải phóng RAM"
            : !string.IsNullOrWhiteSpace(result.TargetProcessName)
                ? $"Thu gọn RAM ({result.TargetProcessName})"
                : "Giải phóng RAM";

        string detail = $"Trước: {result.Before.UsedDisplay} ({result.Before.PercentText}) → Sau: {result.After.UsedDisplay} ({result.After.PercentText}) • Giải phóng thực: {result.FreedDisplay} • Thu gọn {result.ProcessesTrimmed} tiến trình.";
        AddLog("OK", actionLabel, detail);
    }

    private void SetRamOptimizingState(bool optimizing, string? status = null)
    {
        _isRamOptimizing = optimizing;
        OptimizeRamBtn.IsEnabled = !optimizing;
        QuickFreeRamDashBtn.IsEnabled = !optimizing;
        OptimizeRamBtn.Content = optimizing ? "⏳ Đang giải phóng RAM..." : "⚡ Giải phóng RAM ngay";
        QuickFreeRamDashBtn.Content = optimizing ? "⏳..." : "⚡ Tối ưu";

        if (!_isBusy)
        {
            FooterProgressBar.IsIndeterminate = optimizing;
            if (!optimizing) FooterProgressBar.Value = 0;
            if (!string.IsNullOrEmpty(status)) FooterStatusText.Text = status;
        }
    }

    private void DismissRamResult_Click(object sender, RoutedEventArgs e) =>
        RamResultBanner.Visibility = Visibility.Collapsed;

    private async void RefreshRamNowBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshRamSnapshotUI();
        await RefreshRamProcessesAsync();
    }

    private void RamProcessSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RamProcessSearchPlaceholder.Visibility = string.IsNullOrEmpty(RamProcessSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyRamProcessFilter();
    }

    private void AutoOptimizeRamCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _autoOptimizeRamEnabled = AutoOptimizeRamCheck.IsChecked == true;
        AddLog("INFO", "Tự động giải phóng RAM",
            _autoOptimizeRamEnabled
                ? $"Đã bật tự động giải phóng RAM khi mức sử dụng đạt từ {_autoOptimizeRamThreshold}% trở lên."
                : "Đã tắt chế độ tự động giải phóng RAM.");
    }

    private void AutoOptimizeThresholdCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AutoOptimizeThresholdCombo?.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int pct))
        {
            _autoOptimizeRamThreshold = pct;
        }
    }

    private void UpdateSessionFreedText()
    {
        if (_sessionFreedBytes > 0 && _sessionRamFreedBytes > 0)
        {
            SessionFreedText.Text = $"Đĩa: {FormatHelper.FormatBytes(_sessionFreedBytes)} • RAM: {FormatHelper.FormatBytes(_sessionRamFreedBytes)}";
        }
        else if (_sessionRamFreedBytes > 0)
        {
            SessionFreedText.Text = $"RAM đã giải phóng: {FormatHelper.FormatBytes(_sessionRamFreedBytes)}";
        }
        else
        {
            SessionFreedText.Text = $"Đã giải phóng: {FormatHelper.FormatBytes(_sessionFreedBytes)}";
        }
    }

    // ===================== TAB 3: QUẢN LÝ TIẾN TRÌNH & DỊCH VỤ NỀN =====================

    private void OpenProcessManagerFromRamBtn_Click(object sender, RoutedEventArgs e)
    {
        NavProcessManager.IsChecked = true;
    }

    private async Task RefreshProcessManagerAsync(string? keepSelectedId = null)
    {
        if (_isProcManagerBusy) return;
        _isProcManagerBusy = true;

        try
        {
            var items = await _processControlService.ScanAllAsync();
            _allProcessControlItems = items;

            // Đếm các mục chạy ngầm + dịch vụ đang chạy tự bật lại để hiển thị badge
            int actionableCount = items.Count(i =>
                (i.Kind == ControlItemKind.ProcessGroup && i.CanControl && (!i.HasVisibleWindow || i.IsDuplicateGroup)) ||
                (i.Kind == ControlItemKind.WindowsService && i.CanControl && i.IsServiceRunning));
            NavProcBadge.Text = actionableCount.ToString();

            UpdateSuspendedBannerButton();
            ApplyProcessManagerFilter(keepSelectedId);
        }
        catch (Exception ex)
        {
            AddLog("ERR", "Quét tiến trình & dịch vụ", ex.Message);
        }
        finally
        {
            _isProcManagerBusy = false;
        }
    }

    private void ApplyProcessManagerFilter(string? keepSelectedId = null)
    {
        if (ProcessControlList == null || ProcFilterCombo == null) return;

        string? selectedId = keepSelectedId ?? (ProcessControlList.SelectedItem as ProcessControlItem)?.Id;
        var scrollViewer = FindVisualChild<ScrollViewer>(ProcessControlList);
        double previousOffset = scrollViewer?.VerticalOffset ?? 0;

        int filterIdx = ProcFilterCombo.SelectedIndex;
        string query = ProcSearchBox?.Text?.Trim() ?? string.Empty;

        IEnumerable<ProcessControlItem> filtered = _allProcessControlItems;
        filtered = filterIdx switch
        {
            1 => filtered.Where(i => i.Kind == ControlItemKind.ProcessGroup && i.Category == ControlCategory.BackgroundUnused && i.CanControl),
            2 => filtered.Where(i => i.IsDuplicateGroup && i.CanControl),
            3 => filtered.Where(i => i.Kind == ControlItemKind.WindowsService || i.LikelyAutoRestarts),
            4 => filtered.Where(i => i.Kind == ControlItemKind.ProcessGroup && i.HasVisibleWindow),
            5 => filtered.Where(i => i.IsSuspended || i.IsEcoMode || i.WasConvertedToOnDemandBySession),
            _ => filtered
        };

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered
                .Where(i =>
                    i.AppDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ExecutableOrServiceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ServiceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ShortSummary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.PurposeExplanation.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i =>
                    string.Equals(i.ProcessName, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.ExecutableOrServiceName, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.ServiceName, query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(i =>
                    i.AppDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ExecutableOrServiceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var list = filtered.ToList();
        ProcessControlList.ItemsSource = list;

        if (!string.IsNullOrEmpty(selectedId))
        {
            var match = list.FirstOrDefault(x => string.Equals(x.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                ProcessControlList.SelectedItem = match;
                UpdateProcessDetailPanel(match);
            }
            else
            {
                UpdateProcessDetailPanel(null);
            }
        }

        if (scrollViewer != null && previousOffset > 0)
            scrollViewer.ScrollToVerticalOffset(previousOffset);

        UpdateProcSelectedBar();
    }

    private void UpdateSuspendedBannerButton()
    {
        int suspended = _processControlService.GetSuspendedGroupCount();
        if (suspended > 0)
        {
            ResumeAllSuspendedBtn.Content = $"▶ Khôi phục đang tạm dừng ({suspended})";
            ResumeAllSuspendedBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ResumeAllSuspendedBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateProcSelectedBar()
    {
        if (ProcSelectedSummaryText == null) return;
        var selected = _allProcessControlItems.Where(i => i.IsSelected && i.CanControl).ToList();
        if (selected.Count == 0)
        {
            ProcSelectedSummaryText.Text = "Chưa chọn mục nào — tích chọn nhiều mục hoặc dùng nút nhanh trên từng dòng để Tạm dừng / Gộp ngủ chờ / Tắt.";
            BatchEcoProcBtn.IsEnabled = false;
            BatchSuspendProcBtn.IsEnabled = false;
            BatchStopProcBtn.IsEnabled = false;
        }
        else
        {
            long estRam = selected.Sum(i => i.WorkingSetBytes);
            int procGroups = selected.Count(i => i.Kind == ControlItemKind.ProcessGroup);
            int services = selected.Count(i => i.Kind == ControlItemKind.WindowsService);
            ProcSelectedSummaryText.Text = $"Đã chọn {selected.Count} mục ({procGroups} nhóm tiến trình, {services} dịch vụ) • Đang dùng ~{FormatHelper.FormatBytes(estRam)} RAM";
            BatchEcoProcBtn.IsEnabled = procGroups > 0 && !_isProcManagerBusy;
            BatchSuspendProcBtn.IsEnabled = procGroups > 0 && !_isProcManagerBusy;
            BatchStopProcBtn.IsEnabled = !_isProcManagerBusy;
        }
    }

    private void UpdateProcessDetailPanel(ProcessControlItem? item)
    {
        if (item == null)
        {
            ProcDetailEmptyText.Visibility = Visibility.Visible;
            ProcDetailContentPanel.Visibility = Visibility.Collapsed;
            return;
        }

        ProcDetailEmptyText.Visibility = Visibility.Collapsed;
        ProcDetailContentPanel.Visibility = Visibility.Visible;

        ProcDetailAppNameText.Text = item.AppDisplayName;
        ProcDetailCategoryText.Text = item.CategoryLabel;
        ProcDetailRamText.Text = item.SizeDisplay;
        ProcDetailCountText.Text = item.Kind == ControlItemKind.WindowsService
            ? (item.IsServiceRunning ? "Đang chạy" : "Đang tắt")
            : (item.ProcessCount > 1 ? $"{item.ProcessCount} tiến trình trùng lặp" : $"1 tiến trình (PID {item.ProcessIds.FirstOrDefault()})");

        ProcDetailFileNameText.Text = item.Kind == ControlItemKind.WindowsService
            ? $"Dịch vụ Windows: {item.ServiceName}"
            : $"Tệp thực thi: {item.ExecutableOrServiceName}" + (string.IsNullOrEmpty(item.WindowTitleHint) ? "" : $"  •  Cửa sổ: {item.WindowTitleHint}");
        ProcDetailPublisherText.Text = $"Nhà phát hành: {item.Publisher}";
        ProcDetailStartModeText.Text = $"Cơ chế hoạt động: {item.ServiceStartModeLabel}";
        ProcDetailPathBox.Text = string.IsNullOrWhiteSpace(item.ExecutablePath) ? "Hệ thống quản lý (không truy xuất được đường dẫn trực tiếp)" : item.ExecutablePath;
        ProcDetailRevealBtn.IsEnabled = !string.IsNullOrWhiteSpace(item.ExecutablePath);

        ProcDetailPurposeText.Text = item.PurposeExplanation;
        ProcDetailAutoRestartText.Text = item.AutoRestartExplanation;
        ProcDetailImpactText.Text = item.ActionImpactExplanation;

        // Cập nhật hiển thị & nhãn các nút điều khiển tùy theo loại mục
        ProcDetailProtectedBanner.Visibility = item.IsProtectedCore ? Visibility.Visible : Visibility.Collapsed;

        if (!item.CanControl)
        {
            ProcDetailEcoBtn.Visibility = Visibility.Collapsed;
            ProcDetailSuspendBtn.Visibility = Visibility.Collapsed;
            ProcDetailStopBtn.Visibility = Visibility.Collapsed;
            ProcDetailRestoreServiceBtn.Visibility = Visibility.Collapsed;
            return;
        }

        if (item.Kind == ControlItemKind.ProcessGroup)
        {
            ProcDetailEcoBtn.Visibility = Visibility.Visible;
            ProcDetailEcoBtn.Content = item.IsEcoMode
                ? "▶ Khôi phục hiệu năng bình thường"
                : item.IsDuplicateGroup
                    ? $"🧩 Gộp {item.ProcessCount} tiến trình & Ngủ chờ (Tự bật khi cần)"
                    : "🌿 Chuyển chế độ Ngủ chờ Eco (Tự bật khi cần)";

            ProcDetailSuspendBtn.Visibility = Visibility.Visible;
            ProcDetailSuspendBtn.Content = item.IsSuspended
                ? "▶ Tiếp tục chạy (Đánh thức ngay)"
                : "⏸ Tạm dừng nhanh (0% CPU, giữ dữ liệu)";

            ProcDetailStopBtn.Visibility = Visibility.Visible;
            ProcDetailStopBtn.Content = item.BackingServiceNames.Count > 0
                ? "⏹ Tắt & Chuyển dịch vụ sang Theo nhu cầu"
                : item.IsDuplicateGroup
                    ? $"⏹ Tắt toàn bộ {item.ProcessCount} tiến trình"
                    : "⏹ Tắt ứng dụng ngay";

            ProcDetailRestoreServiceBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            // Dịch vụ Windows
            ProcDetailEcoBtn.Visibility = Visibility.Collapsed;
            ProcDetailSuspendBtn.Visibility = Visibility.Collapsed;

            ProcDetailStopBtn.Visibility = item.CanStop ? Visibility.Visible : Visibility.Collapsed;
            ProcDetailStopBtn.Content = "⏹ Tắt & Chuyển Theo nhu cầu (Manual)";

            ProcDetailRestoreServiceBtn.Visibility = item.CanStartOrRestoreService ? Visibility.Visible : Visibility.Collapsed;
            ProcDetailRestoreServiceBtn.Content = item.WasConvertedToOnDemandBySession
                ? "↺ Bật lại & Khôi phục Tự động (Auto)"
                : "▶ Bật lại dịch vụ ngay";
        }
    }

    private void ProcFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyProcessManagerFilter();

    private void ProcSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ProcSearchPlaceholder.Visibility = string.IsNullOrEmpty(ProcSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyProcessManagerFilter();
    }

    private async void RefreshProcManagerBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshRamSnapshotUI();
        await RefreshProcessManagerAsync();
    }

    private void ProcessControlList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateProcessDetailPanel(ProcessControlList.SelectedItem as ProcessControlItem);
    }

    private void ProcItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateProcSelectedBar();

    private void ClearProcSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allProcessControlItems) item.IsSelected = false;
        UpdateProcSelectedBar();
    }

    private void ProcDetailRevealBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessControlList.SelectedItem is ProcessControlItem item && !string.IsNullOrWhiteSpace(item.ExecutablePath))
            ShellHelper.RevealInExplorer(item.ExecutablePath);
    }

    private async void QuickPauseProcRowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ProcessControlItem item) return;
        await ToggleSuspendProcessItemAsync(item);
    }

    private async void QuickStopProcRowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ProcessControlItem item) return;
        await ExecuteStopControlItemAsync(item);
    }

    private async void ProcDetailEcoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessControlList.SelectedItem is not ProcessControlItem item) return;
        await RunProcessActionAsync(
            () => _processControlService.SetEcoSleepModeAsync(item, enableEco: !item.IsEcoMode),
            keepSelectedId: item.Id);
    }

    private async void ProcDetailSuspendBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessControlList.SelectedItem is not ProcessControlItem item) return;
        await ToggleSuspendProcessItemAsync(item);
    }

    private async void ProcDetailStopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessControlList.SelectedItem is not ProcessControlItem item) return;
        await ExecuteStopControlItemAsync(item);
    }

    private async void ProcDetailRestoreServiceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessControlList.SelectedItem is not ProcessControlItem item) return;
        await RunProcessActionAsync(
            () => _processControlService.StartOrRestoreServiceAsync(item, restoreOriginalAutoMode: item.WasConvertedToOnDemandBySession),
            keepSelectedId: item.Id);
    }

    private async Task ToggleSuspendProcessItemAsync(ProcessControlItem item)
    {
        if (item.IsSuspended)
        {
            await RunProcessActionAsync(
                () => _processControlService.ResumeProcessGroupAsync(item.ProcessName, item.AppDisplayName),
                keepSelectedId: item.Id);
        }
        else
        {
            await RunProcessActionAsync(
                () => _processControlService.SuspendProcessGroupAsync(item),
                keepSelectedId: item.Id);
        }
    }

    private async Task ExecuteStopControlItemAsync(ProcessControlItem item)
    {
        if (item.Kind == ControlItemKind.WindowsService)
        {
            await RunProcessActionAsync(
                () => _processControlService.StopAndSetServiceOnDemandAsync(item),
                keepSelectedId: item.Id);
            return;
        }

        // Hỏi xác nhận khi ứng dụng đang mở cửa sổ hiển thị để tránh mất dữ liệu chưa lưu
        if (item.HasVisibleWindow)
        {
            var confirm = MessageBox.Show(
                this,
                $"Ứng dụng '{item.AppDisplayName}' ({item.ExecutableOrServiceName}) hiện đang mở cửa sổ trên màn hình.\n\n" +
                "Hãy chắc chắn bạn đã lưu dữ liệu đang làm dở (hoặc dùng 'Gộp RAM & Ngủ chờ' / 'Tạm dừng' để giữ nguyên trạng thái).\n\n" +
                $"Bạn có chắc chắn muốn tắt '{item.AppDisplayName}' không?",
                "Xác nhận tắt ứng dụng đang mở",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
        }

        await RunProcessActionAsync(
            () => _processControlService.StopProcessGroupAsync(item),
            keepSelectedId: item.Id);
    }

    private async void ConsolidateAllDuplicatesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isProcManagerBusy) return;
        var dupCount = _allProcessControlItems.Count(i => i.Kind == ControlItemKind.ProcessGroup && i.IsDuplicateGroup && i.CanConsolidateEco);
        if (dupCount == 0)
        {
            MessageBox.Show(this, "Hiện không có nhóm tiến trình trùng lặp nào cần gộp.", "Đã gọn nhẹ", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RunProcessActionAsync(
            () => _processControlService.ConsolidateDuplicateProcessesAsync(_allProcessControlItems));
    }

    private async void ResumeAllSuspendedBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunProcessActionAsync(() => _processControlService.ResumeAllSuspendedAsync());
    }

    private async void BatchEcoProcBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allProcessControlItems.Where(i => i.IsSelected && i.Kind == ControlItemKind.ProcessGroup && i.CanConsolidateEco).ToList();
        if (selected.Count == 0) return;

        await RunProcessActionAsync(async () =>
        {
            int affected = 0;
            long saved = 0;
            foreach (var item in selected)
            {
                var r = await _processControlService.SetEcoSleepModeAsync(item, enableEco: true);
                if (r.Succeeded)
                {
                    affected += r.AffectedCount;
                    saved += r.EstimatedRamSavedBytes;
                }
            }
            return new ProcessActionResult
            {
                Succeeded = affected > 0,
                ActionTitle = $"Gộp ngủ chờ {selected.Count} ứng dụng đã chọn",
                AffectedCount = affected,
                EstimatedRamSavedBytes = saved,
                Message = $"Đã chuyển {selected.Count} nhóm ({affected} tiến trình) sang chế độ Ngủ chờ Eco • Thu gọn ~{FormatHelper.FormatBytes(saved)} RAM."
            };
        });
    }

    private async void BatchSuspendProcBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allProcessControlItems.Where(i => i.IsSelected && i.Kind == ControlItemKind.ProcessGroup && i.CanSuspendOrResume).ToList();
        if (selected.Count == 0) return;

        await RunProcessActionAsync(async () =>
        {
            int affected = 0;
            long saved = 0;
            bool needAdmin = false;
            foreach (var item in selected)
            {
                var r = await _processControlService.SuspendProcessGroupAsync(item);
                if (r.Succeeded)
                {
                    affected += r.AffectedCount;
                    saved += r.EstimatedRamSavedBytes;
                }
                else if (r.RequiresAdmin)
                {
                    needAdmin = true;
                }
            }
            return new ProcessActionResult
            {
                Succeeded = affected > 0,
                RequiresAdmin = affected == 0 && needAdmin,
                ActionTitle = $"Tạm dừng {selected.Count} ứng dụng đã chọn",
                AffectedCount = affected,
                EstimatedRamSavedBytes = saved,
                Message = affected > 0
                    ? $"Đã tạm dừng {affected} tiến trình thuộc {selected.Count} ứng dụng (0% CPU, thu gọn ~{FormatHelper.FormatBytes(saved)} RAM)."
                    : "Không đủ quyền tạm dừng các mục đã chọn — thử nâng lên quyền Admin."
            };
        });
    }

    private async void BatchStopProcBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allProcessControlItems.Where(i => i.IsSelected && i.CanControl).ToList();
        if (selected.Count == 0) return;

        string preview = string.Join("\n", selected.Take(8).Select(i => $"• {i.AppDisplayName} ({i.ExecutableOrServiceName})"));
        if (selected.Count > 8) preview += $"\n... và {selected.Count - 8} mục khác.";

        var confirm = MessageBox.Show(
            this,
            $"Bạn chuẩn bị Tắt / Chuyển sang Theo nhu cầu cho {selected.Count} mục:\n\n{preview}\n\n" +
            "• Ứng dụng chạy ngầm/cửa sổ sẽ được đóng.\n" +
            "• Dịch vụ Windows sẽ được tắt và chuyển sang 'Theo nhu cầu (Manual)' để không tự bật lại cho tới khi có phần mềm cần.\n\nTiếp tục?",
            "Xác nhận tắt các mục đã chọn",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await RunProcessActionAsync(async () =>
        {
            int okCount = 0;
            long saved = 0;
            bool needAdmin = false;
            foreach (var item in selected)
            {
                var r = item.Kind == ControlItemKind.WindowsService
                    ? await _processControlService.StopAndSetServiceOnDemandAsync(item)
                    : await _processControlService.StopProcessGroupAsync(item);
                if (r.Succeeded)
                {
                    okCount++;
                    saved += r.EstimatedRamSavedBytes;
                }
                else if (r.RequiresAdmin)
                {
                    needAdmin = true;
                }
            }
            return new ProcessActionResult
            {
                Succeeded = okCount > 0,
                RequiresAdmin = needAdmin && !ShellHelper.IsRunningAsAdministrator(),
                ActionTitle = $"Tắt / Theo nhu cầu ({selected.Count} mục)",
                AffectedCount = okCount,
                EstimatedRamSavedBytes = saved,
                Message = okCount > 0
                    ? $"Đã xử lý thành công {okCount}/{selected.Count} mục (giải phóng ~{FormatHelper.FormatBytes(saved)} RAM)." +
                      (needAdmin ? " Một số dịch vụ/tiến trình cần quyền Admin để tắt." : "")
                    : "Các mục đã chọn yêu cầu quyền Quản trị viên (Admin) để dừng và chuyển sang Theo nhu cầu."
            };
        });
    }

    private async Task RunProcessActionAsync(Func<Task<ProcessActionResult>> action, string? keepSelectedId = null)
    {
        if (_isProcManagerBusy) return;
        _isProcManagerBusy = true;
        if (!_isBusy && !_isRamOptimizing)
        {
            FooterProgressBar.IsIndeterminate = true;
            FooterStatusText.Text = "Đang áp dụng thao tác trên tiến trình / dịch vụ...";
        }

        ProcessActionResult? result = null;
        try
        {
            result = await action();
            if (result.EstimatedRamSavedBytes > 0)
            {
                _sessionRamFreedBytes += result.EstimatedRamSavedBytes;
                UpdateSessionFreedText();
            }

            AddLog(result.Succeeded ? "OK" : "WARN", result.ActionTitle, result.Message);
            if (!_isBusy) FooterStatusText.Text = result.Message;
        }
        catch (Exception ex)
        {
            AddLog("ERR", "Quản lý tiến trình", ex.Message);
            if (!_isBusy) FooterStatusText.Text = $"Lỗi thao tác: {ex.Message}";
        }
        finally
        {
            _isProcManagerBusy = false;
            if (!_isBusy && !_isRamOptimizing)
            {
                FooterProgressBar.IsIndeterminate = false;
                FooterProgressBar.Value = 0;
            }
        }

        RefreshRamSnapshotUI();
        await RefreshProcessManagerAsync(keepSelectedId);

        if (result != null && result.RequiresAdmin && !ShellHelper.IsRunningAsAdministrator())
        {
            var elevate = MessageBox.Show(
                this,
                $"{result.Message}\n\nBạn có muốn khởi động lại ManagerPC với quyền Quản trị viên (Admin) ngay bây giờ không?",
                "Cần quyền Quản trị viên (Admin)",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (elevate == MessageBoxResult.Yes)
                TryElevateToAdmin();
        }
    }

    // ===================== ĐIỀU HƯỚNG, NHẬT KÝ & TIỆN ÍCH =====================

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (QuickCleanPanel == null || RamOptimizerPanel == null || ProcessManagerPanel == null || UnusedFilesPanel == null || LogSafetyPanel == null) return;
        QuickCleanPanel.Visibility = NavQuickClean.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RamOptimizerPanel.Visibility = NavRamOptimizer.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ProcessManagerPanel.Visibility = NavProcessManager.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UnusedFilesPanel.Visibility = NavUnusedFiles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LogSafetyPanel.Visibility = NavLogSafety.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavRamOptimizer.IsChecked == true)
        {
            RefreshRamSnapshotUI(forceAll: true);
            _ = RefreshRamProcessesAsync();
        }
        else if (NavProcessManager.IsChecked == true)
        {
            _ = RefreshProcessManagerAsync();
        }
    }

    private async void RescanAllBtn_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshProcessManagerAsync();
        await RunFullScanAsync();
    }

    private void CancelOpBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        FooterStatusText.Text = "Đang dừng tác vụ...";
    }

    private void ExportLogBtn_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new SaveFileDialog
        {
            Title = "Xuất nhật ký ManagerPC",
            Filter = "Text file (*.txt)|*.txt",
            FileName = $"ManagerPC_Log_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };
        if (sfd.ShowDialog(this) != true) return;

        var sb = new StringBuilder();
        sb.AppendLine("=== NHẬT KÝ HOẠT ĐỘNG MANAGERPC ===");
        sb.AppendLine($"Xuất lúc: {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
        sb.AppendLine($"Tổng dung lượng ổ đĩa giải phóng trong phiên: {FormatHelper.FormatBytes(_sessionFreedBytes)}");
        if (_sessionRamFreedBytes > 0)
            sb.AppendLine($"Tổng dung lượng RAM giải phóng trong phiên: {FormatHelper.FormatBytes(_sessionRamFreedBytes)}");
        sb.AppendLine();
        foreach (var entry in _logs.Reverse())
        {
            sb.AppendLine($"[{entry.TimeDisplay}] [{entry.Level}] {entry.Action} - {entry.Detail}");
        }
        File.WriteAllText(sfd.FileName, sb.ToString(), Encoding.UTF8);
        MessageBox.Show(this, $"Đã xuất nhật ký tới:\n{sfd.FileName}", "Xuất thành công", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void AddLog(string level, string action, string detail)
    {
        Dispatcher.Invoke(() =>
        {
            _logs.Insert(0, new ActivityLogEntry
            {
                Level = level,
                Action = action,
                Detail = detail
            });
            while (_logs.Count > MaxLogEntries)
                _logs.RemoveAt(_logs.Count - 1);
            NavLogBadge.Text = _logs.Count.ToString();
        });
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        RescanAllBtn.IsEnabled = !busy;
        CleanAllQuickBtn.IsEnabled = !busy;
        CleanSelectedQuickBtn.IsEnabled = !busy;
        UnusedDaysCombo.IsEnabled = !busy;
        CancelOpBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateUnusedSelectedBar();

        if (!string.IsNullOrEmpty(status))
            FooterStatusText.Text = status;
    }
}
