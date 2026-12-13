using System.Windows;
using System.Windows.Controls;
using ManagerPC.Models;
using ManagerPC.Services;

namespace ManagerPC.Views;

public partial class FilePreviewDialog : Window
{
    private readonly List<FileEntryInfo> _allFiles;

    public FilePreviewDialog(string title, string subtitle, List<FileEntryInfo> files, bool isTruncated, int totalRealCount)
    {
        InitializeComponent();
        _allFiles = files ?? new List<FileEntryInfo>();
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        TruncationNote.Text = isTruncated
            ? $"Đang hiển thị {_allFiles.Count:N0} tệp lớn nhất trong tổng số {totalRealCount:N0} tệp để giao diện mượt mà."
            : "Hiển thị đầy đủ toàn bộ tệp thuộc hạng mục này.";

        ApplyFilter(string.Empty);
    }

    private void ApplyFilter(string query)
    {
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _allFiles
            : _allFiles.Where(f =>
                f.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                f.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        FilesGrid.ItemsSource = filtered;
        CountBadge.Text = $"{filtered.Count:N0} tệp";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter(SearchBox.Text);
    }

    private void RevealSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is FileEntryInfo entry)
        {
            ShellHelper.RevealInExplorer(entry.FullPath);
        }
        else if (_allFiles.Count > 0)
        {
            ShellHelper.RevealInExplorer(_allFiles[0].FullPath);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
