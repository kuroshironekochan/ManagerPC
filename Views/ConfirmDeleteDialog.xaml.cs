using System.Windows;
using ManagerPC.Models;

namespace ManagerPC.Views;

public sealed class ConfirmItemView
{
    public string Title { get; init; } = string.Empty;
    public string PathInfo { get; init; } = string.Empty;
    public string SampleInfo { get; init; } = string.Empty;
    public string SizeDisplay { get; init; } = string.Empty;
    public string CountDisplay { get; init; } = string.Empty;
}

public partial class ConfirmDeleteDialog : Window
{
    public bool RequestAdminElevation { get; private set; }
    public bool SendToRecycleBin => RecycleBinOptionCheck.IsChecked == true;

    public ConfirmDeleteDialog(
        string title,
        string summary,
        List<ConfirmItemView> items,
        bool showAdminWarning,
        bool showRecycleBinOption,
        string confirmButtonText = "Xác nhận xóa ngay")
    {
        InitializeComponent();
        HeaderTitle.Text = title;
        HeaderSummary.Text = summary;
        ItemsList.ItemsSource = items;
        AdminNoticeBanner.Visibility = showAdminWarning ? Visibility.Visible : Visibility.Collapsed;
        RecycleBinOptionCheck.Visibility = showRecycleBinOption ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = confirmButtonText;
    }

    private void ElevateAdmin_Click(object sender, RoutedEventArgs e)
    {
        RequestAdminElevation = true;
        DialogResult = false;
        Close();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
