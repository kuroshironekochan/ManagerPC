using System.Windows;
using ManagerPC.Models;
using ManagerPC.Services;

namespace ManagerPC.Views;

public partial class CleanResultDialog : Window
{
    private readonly List<string> _lockedFilePaths;

    public bool RequestAdminElevation { get; private set; }

    public CleanResultDialog(CleanResultSummary summary, bool showElevateButton)
    {
        InitializeComponent();
        _lockedFilePaths = summary.LockedFilePaths.ToList();

        TitleText.Text = $"Hoàn tất: {summary.OperationName}";
        SubtitleText.Text = $"Thời điểm: {summary.Timestamp:HH:mm:ss dd/MM/yyyy}  •  Đã xử lý {summary.ItemResults.Count} hạng mục";
        FreedBytesText.Text = summary.BytesFreedDisplay;
        DeletedFilesText.Text = summary.FilesDeleted.ToString("N0");
        SkippedFilesText.Text = summary.FilesSkipped.ToString("N0");
        ResultItemsList.ItemsSource = summary.ItemResults;
        ElevateFromResultBtn.Visibility = showElevateButton ? Visibility.Visible : Visibility.Collapsed;

        if (_lockedFilePaths.Count > 0)
        {
            ScheduleRebootDeleteBtn.Content = $"🕒 Hẹn xóa khi khởi động lại ({_lockedFilePaths.Count} tệp)";
            ScheduleRebootDeleteBtn.Visibility = Visibility.Visible;
        }
    }

    private void ScheduleRebootDelete_Click(object sender, RoutedEventArgs e)
    {
        if (!ShellHelper.IsRunningAsAdministrator())
        {
            var ask = MessageBox.Show(
                this,
                "Tính năng hẹn Windows tự xóa tệp đang khóa khi khởi động lại (MoveFileEx) yêu cầu quyền Quản trị viên (Admin).\n\nBạn có muốn khởi động lại ManagerPC dưới quyền Admin không?",
                "Cần quyền Quản trị viên (Admin)",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (ask == MessageBoxResult.Yes)
            {
                RequestAdminElevation = true;
                Close();
            }
            return;
        }

        if (ShellHelper.ScheduleFilesDeleteOnReboot(_lockedFilePaths, out int scheduled, out int skipped))
        {
            ScheduleRebootDeleteBtn.IsEnabled = false;
            ScheduleRebootDeleteBtn.Content = $"✓ Đã hẹn xóa {scheduled} tệp";
            MessageBox.Show(
                this,
                $"Đã đăng ký thành công {scheduled:N0} tệp rác đang bị khóa để Windows tự động xóa sạch vào lần khởi động lại tiếp theo" +
                (skipped > 0 ? $" (bỏ qua an toàn {skipped:N0} tệp)." : "."),
                "Đã đặt lịch xóa an toàn",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(
                this,
                "Không có tệp hợp lệ nào cần đặt lịch xóa (có thể tệp đã tự biến mất hoặc nằm trong vùng bảo vệ).",
                "Thông báo",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        RequestAdminElevation = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
