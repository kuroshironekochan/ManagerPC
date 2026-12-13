using System.IO;
using ManagerPC.Models;

namespace ManagerPC.Services;

/// <summary>
/// Bộ đọc và phân tích các file lâu không dùng, file tải dở và cache ứng dụng nặng KHÔNG ảnh hưởng hệ thống.
/// MỌI mục ở đây chỉ được liệt kê kèm giải thích rõ mục đích & tác động — tuyệt đối KHÔNG tự động xóa bởi "Xóa tất cả".
/// Quyền quyết định xóa hoàn toàn thuộc về người dùng.
/// </summary>
public sealed class UnusedFilesAnalyzer
{
    private static readonly HashSet<string> BrokenDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".opdownload", ".download", ".partial"
    };

    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".cab"
    };

    private static readonly HashSet<string> ArchiveAndIsoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".iso", ".img", ".vhd"
    };

    public async Task<List<UnusedItem>> AnalyzeAsync(
        int unusedDaysThreshold,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            var items = new List<UnusedItem>();
            var now = DateTime.Now;

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string downloadsDir = Path.Combine(userProfile, "Downloads");

            // 1. Quét thư mục Downloads: file tải dở bị hỏng, bộ cài cũ, file nén/ISO cũ, file lớn lâu không dùng
            statusProgress?.Report("Đang phân tích thư mục Downloads...");
            ScanDownloads(downloadsDir, unusedDaysThreshold, now, items, ct);

            // 2. Cache GPU & bộ cài driver NVIDIA / AMD cũ
            statusProgress?.Report("Đang phân tích bộ đệm GPU & bộ cài Driver...");
            AddDirectoryCacheCandidate(
                items,
                name: "NVIDIA DirectX Shader Cache (DXCache)",
                path: Path.Combine(localAppData, "NVIDIA", "DXCache"),
                category: UnusedCategory.GpuShaderAndDriverCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 100L * 1024 * 1024,
                purpose: "Lưu các shader đồ họa đã biên dịch sẵn cho game/ứng dụng chạy card NVIDIA để tăng tốc mở game. Theo thời gian thư mục này thường phình to lên nhiều GB (thậm chí 10–20 GB), làm đầy ổ C và giảm tốc độ SSD.",
                impact: "Xóa KHÔNG làm hỏng game, KHÔNG mất save game hay thiết lập. Lần đầu mở lại mỗi game có thể chậm hơn vài giây để NVIDIA biên dịch lại cache gọn hơn.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "NVIDIA OpenGL Shader Cache (GLCache)",
                path: Path.Combine(localAppData, "NVIDIA", "GLCache"),
                category: UnusedCategory.GpuShaderAndDriverCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 50L * 1024 * 1024,
                purpose: "Bộ đệm shader đồ họa OpenGL của card NVIDIA.",
                impact: "Xóa an toàn hoàn toàn — driver tự tạo lại khi cần.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "Bộ cài Driver NVIDIA cũ đã tải (Downloader)",
                path: Path.Combine(programData, "NVIDIA Corporation", "Downloader"),
                category: UnusedCategory.GpuShaderAndDriverCache,
                risk: RiskLevel.Safe,
                requiresAdmin: true,
                minBytes: 50L * 1024 * 1024,
                purpose: "Chứa các gói cài đặt driver NVIDIA cũ đã tải về trước đây khi cập nhật qua GeForce Experience / NVIDIA App.",
                impact: "Xóa KHÔNG ảnh hưởng đến driver đang cài trên máy; chỉ giải phóng dung lượng ổ C (cần quyền Admin).",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "AMD DirectX Shader Cache (DxCache)",
                path: Path.Combine(localAppData, "AMD", "DxCache"),
                category: UnusedCategory.GpuShaderAndDriverCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 100L * 1024 * 1024,
                purpose: "Bộ đệm shader đồ họa của card AMD.",
                impact: "Xóa an toàn hoàn toàn — không ảnh hưởng game hay save game.",
                now: now,
                ct: ct);

            // 3. Cache trình duyệt & ứng dụng (CHỈ quét đúng thư mục Cache, tuyệt đối tránh Cookies/Login Data/Bookmarks)
            statusProgress?.Report("Đang phân tích cache trình duyệt và ứng dụng...");
            ScanChromiumBrowserCaches(
                items,
                browserLabel: "Google Chrome",
                userDataRoot: Path.Combine(localAppData, "Google", "Chrome", "User Data"),
                now: now,
                ct: ct);

            ScanChromiumBrowserCaches(
                items,
                browserLabel: "Microsoft Edge",
                userDataRoot: Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "Google Chrome — On-Device AI Model (OptGuideOnDeviceModel)",
                path: Path.Combine(localAppData, "Google", "Chrome", "User Data", "OptGuideOnDeviceModel"),
                category: UnusedCategory.BrowserAndAppCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 200L * 1024 * 1024,
                purpose: "Mô hình AI cục bộ (weights.bin, thường nặng ~3–4 GB) do Chrome tự động tải ngầm cho tính năng AI tích hợp trên trình duyệt.",
                impact: "Xóa KHÔNG mất mật khẩu, lịch sử, tab hay dấu trang Chrome. Nếu sau này bạn bật lại tính năng AI của Chrome, trình duyệt sẽ tự tải lại.",
                now: now,
                ct: ct);

            ScanDiscordCaches(items, Path.Combine(roamingAppData, "discord"), now, ct);

            // 4. Cache gói thư viện lập trình (CHỈ cache tải về, KHÔNG đụng mã nguồn dự án)
            statusProgress?.Report("Đang phân tích cache công cụ lập trình...");
            AddDirectoryCacheCandidate(
                items,
                name: "npm Cache (Node.js)",
                path: Path.Combine(localAppData, "npm-cache"),
                category: UnusedCategory.DeveloperPackageCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 50L * 1024 * 1024,
                purpose: "Kho lưu bản sao các gói npm đã tải về trước đây để tăng tốc khi chạy `npm install` offline.",
                impact: "Xóa KHÔNG ảnh hưởng các dự án hiện có (node_modules trong từng dự án vẫn giữ nguyên). Khi cài gói mới về sau npm chỉ cần tải lại từ mạng.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "NuGet Global Packages Cache (.NET)",
                path: Path.Combine(userProfile, ".nuget", "packages"),
                category: UnusedCategory.DeveloperPackageCache,
                risk: RiskLevel.ReviewRecommended,
                requiresAdmin: false,
                minBytes: 200L * 1024 * 1024,
                purpose: "Bộ nhớ đệm toàn cục chứa các thư viện NuGet đã tải cho dự án C# / .NET.",
                impact: "Xóa KHÔNG xóa code dự án; tuy nhiên lần tiếp theo mở/build dự án .NET bạn cần có mạng để `dotnet restore` tải lại các gói đang dùng.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "pip Cache (Python)",
                path: Path.Combine(localAppData, "pip", "cache"),
                category: UnusedCategory.DeveloperPackageCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 50L * 1024 * 1024,
                purpose: "Bộ đệm các gói wheel/tarball Python do `pip install` lưu lại.",
                impact: "Xóa KHÔNG ảnh hưởng môi trường Python/venv đã cài sẵn.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "Gradle Cache (Java / Android)",
                path: Path.Combine(userProfile, ".gradle", "caches"),
                category: UnusedCategory.DeveloperPackageCache,
                risk: RiskLevel.ReviewRecommended,
                requiresAdmin: false,
                minBytes: 200L * 1024 * 1024,
                purpose: "Kho cache thư viện và build artifacts của Gradle (thường chứa nhiều phiên bản cũ không còn build nữa).",
                impact: "Xóa KHÔNG đụng mã nguồn dự án; lần build Gradle tiếp theo sẽ tải lại thư viện cần thiết.",
                now: now,
                ct: ct);

            AddDirectoryCacheCandidate(
                items,
                name: "Unity Global Cache",
                path: Path.Combine(localAppData, "Unity", "cache"),
                category: UnusedCategory.DeveloperPackageCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 200L * 1024 * 1024,
                purpose: "Cache tài nguyên gói (UPM packages / GI cache) của Unity Editor.",
                impact: "Xóa KHÔNG ảnh hưởng project game hay scene đã lưu; Unity sẽ tự nạp lại gói khi mở dự án.",
                now: now,
                ct: ct);

            // 5. Firmware iPhone / iPad cũ trong iTunes (Store app)
            statusProgress?.Report("Đang kiểm tra firmware/backup ứng dụng cũ...");
            ScanItunesFirmware(items, localAppData, now, ct);

            return items
                .OrderByDescending(i => i.SizeBytes)
                .ToList();
        }, ct);
    }

    private static void ScanDownloads(
        string downloadsDir,
        int unusedDaysThreshold,
        DateTime now,
        List<UnusedItem> items,
        CancellationToken ct)
    {
        if (!Directory.Exists(downloadsDir)) return;

        try
        {
            var di = new DirectoryInfo(downloadsDir);
            foreach (var fi in di.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (SafetyGuard.IsProtectedFileOrBrowserSecret(fi.FullName)) continue;

                    long size = fi.Length;
                    // Dùng LastWriteTime cho các file tải về/bộ cài để tránh việc Antivirus/Explorer đọc qua làm mới LastAccessTime
                    DateTime lastModified = fi.LastWriteTime;
                    int daysOld = Math.Max(0, (int)(now - lastModified).TotalDays);
                    double hoursSinceWrite = Math.Max(0, (now - lastModified).TotalHours);
                    string ext = fi.Extension;

                    // A) File tải dở bị hỏng (.crdownload, .part...) không còn ghi trong >= 2 giờ
                    if (BrokenDownloadExtensions.Contains(ext) && hoursSinceWrite >= 2 && size >= 1024 * 1024)
                    {
                        items.Add(new UnusedItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            IsDirectory = false,
                            Category = UnusedCategory.BrokenDownload,
                            Risk = RiskLevel.Safe,
                            SizeBytes = size,
                            FileCount = 1,
                            LastActivityTime = lastModified,
                            DaysUnused = daysOld,
                            PurposeExplanation = "Đây là tệp tải xuống từ trình duyệt bị gián đoạn giữa chừng (chưa tải xong). File dạng này không thể mở hay cài đặt được và thường bị bỏ quên vĩnh viễn trong thư mục Downloads.",
                            DeleteImpactExplanation = "Xóa an toàn 100% — chỉ thu hồi ngay dung lượng đang bị lãng phí."
                        });
                        continue;
                    }

                    // B) Bộ cài phần mềm cũ (.exe, .msi...) lâu không dùng
                    if (InstallerExtensions.Contains(ext) && daysOld >= unusedDaysThreshold && size >= 10L * 1024 * 1024)
                    {
                        items.Add(new UnusedItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            IsDirectory = false,
                            Category = UnusedCategory.OldInstaller,
                            Risk = RiskLevel.Safe,
                            SizeBytes = size,
                            FileCount = 1,
                            LastActivityTime = lastModified,
                            DaysUnused = daysOld,
                            PurposeExplanation = $"Tệp cài đặt phần mềm ({ext}) nằm trong Downloads đã {daysOld} ngày không sử dụng. Nếu bạn đã cài xong phần mềm này thì tệp cài đặt không còn cần thiết.",
                            DeleteImpactExplanation = "Xóa KHÔNG gỡ cài đặt phần mềm đã cài trên máy; chỉ xóa file bộ cài lưu trữ (có thể tải lại từ trang chủ nếu cần)."
                        });
                        continue;
                    }

                    // C) File nén / ảnh đĩa lớn cũ (.zip, .rar, .7z, .iso...) > 50 MB lâu không dùng
                    if (ArchiveAndIsoExtensions.Contains(ext) && daysOld >= unusedDaysThreshold && size >= 50L * 1024 * 1024)
                    {
                        items.Add(new UnusedItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            IsDirectory = false,
                            Category = UnusedCategory.OldArchiveOrIso,
                            Risk = RiskLevel.ReviewRecommended,
                            SizeBytes = size,
                            FileCount = 1,
                            LastActivityTime = lastModified,
                            DaysUnused = daysOld,
                            PurposeExplanation = $"Tệp nén / ảnh đĩa ({ext}) dung lượng lớn trong thư mục Downloads đã {daysOld} ngày chưa mở lại.",
                            DeleteImpactExplanation = "Cần tự kiểm tra bạn đã giải nén/lưu dữ liệu bên trong ra nơi khác chưa trước khi quyết định xóa."
                        });
                        continue;
                    }

                    // D) File dung lượng lớn khác (> 150 MB) lâu không dùng trong Downloads
                    if (daysOld >= unusedDaysThreshold && size >= 150L * 1024 * 1024)
                    {
                        items.Add(new UnusedItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            IsDirectory = false,
                            Category = UnusedCategory.LargeUnusedDownload,
                            Risk = RiskLevel.ReviewRecommended,
                            SizeBytes = size,
                            FileCount = 1,
                            LastActivityTime = lastModified,
                            DaysUnused = daysOld,
                            PurposeExplanation = $"Tệp dung lượng lớn ({ext}) trong thư mục Downloads đã {daysOld} ngày không có hoạt động chỉnh sửa.",
                            DeleteImpactExplanation = "Hãy nhấn 'Mở thư mục' để kiểm tra nội dung trước khi xóa nếu đây có thể là video hoặc tài liệu bạn muốn giữ."
                        });
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ScanChromiumBrowserCaches(
        List<UnusedItem> items,
        string browserLabel,
        string userDataRoot,
        DateTime now,
        CancellationToken ct)
    {
        if (!Directory.Exists(userDataRoot)) return;

        string[] safeCacheSubdirs =
        {
            Path.Combine("Cache", "Cache_Data"),
            "Code Cache",
            "GPUCache",
            Path.Combine("Service Worker", "CacheStorage")
        };

        try
        {
            var profileDirs = Directory.EnumerateDirectories(userDataRoot)
                .Where(d =>
                {
                    var n = Path.GetFileName(d);
                    return n.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                           n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase);
                });

            foreach (var profileDir in profileDirs)
            {
                ct.ThrowIfCancellationRequested();
                string profileName = Path.GetFileName(profileDir);

                foreach (var rel in safeCacheSubdirs)
                {
                    string cachePath = Path.Combine(profileDir, rel);
                    AddDirectoryCacheCandidate(
                        items,
                        name: $"{browserLabel} ({profileName}) — {rel.Replace('\\', '/')}",
                        path: cachePath,
                        category: UnusedCategory.BrowserAndAppCache,
                        risk: RiskLevel.Safe,
                        requiresAdmin: false,
                        minBytes: 40L * 1024 * 1024,
                        purpose: $"Bộ nhớ đệm hình ảnh/mã script web của {browserLabel} (hồ sơ {profileName}). Cache phình to làm chậm khởi động trình duyệt và tăng ghi đĩa.",
                        impact: "Xóa an toàn — TUYỆT ĐỐI KHÔNG mất mật khẩu, tài khoản đăng nhập, cookies, lịch sử duyệt web hay bookmark. (Nên đóng trình duyệt trước khi xóa để dọn sạch nhất).",
                        now: now,
                        ct: ct);
                }
            }
        }
        catch { }
    }

    private static void ScanDiscordCaches(List<UnusedItem> items, string discordRoot, DateTime now, CancellationToken ct)
    {
        if (!Directory.Exists(discordRoot)) return;
        string[] subdirs = { Path.Combine("Cache", "Cache_Data"), "Code Cache", "GPUCache" };
        foreach (var rel in subdirs)
        {
            AddDirectoryCacheCandidate(
                items,
                name: $"Discord — {rel.Replace('\\', '/')}",
                path: Path.Combine(discordRoot, rel),
                category: UnusedCategory.BrowserAndAppCache,
                risk: RiskLevel.Safe,
                requiresAdmin: false,
                minBytes: 40L * 1024 * 1024,
                purpose: "Bộ đệm ảnh, sticker và video đã xem trong các kênh chat Discord.",
                impact: "Xóa KHÔNG đăng xuất tài khoản Discord, KHÔNG mất tin nhắn (tin nhắn lưu trên máy chủ Discord).",
                now: now,
                ct: ct);
        }
    }

    private static void ScanItunesFirmware(List<UnusedItem> items, string localAppData, DateTime now, CancellationToken ct)
    {
        string packagesDir = Path.Combine(localAppData, "Packages");
        if (!Directory.Exists(packagesDir)) return;

        try
        {
            foreach (var pkg in Directory.EnumerateDirectories(packagesDir, "AppleInc.iTunes_*"))
            {
                string fwDir = Path.Combine(pkg, "LocalCache", "Roaming", "Apple Computer", "iTunes", "iPhone Software Updates");
                if (!Directory.Exists(fwDir)) continue;

                foreach (var fi in new DirectoryInfo(fwDir).EnumerateFiles("*.ipsw", SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    DateTime lastActivity = fi.LastWriteTime > fi.LastAccessTime ? fi.LastWriteTime : fi.LastAccessTime;
                    int daysOld = Math.Max(0, (int)(now - lastActivity).TotalDays);

                    items.Add(new UnusedItem
                    {
                        Name = $"iOS Firmware cũ: {fi.Name}",
                        FullPath = fi.FullName,
                        IsDirectory = false,
                        Category = UnusedCategory.OldBackupOrFirmware,
                        Risk = RiskLevel.Safe,
                        SizeBytes = fi.Length,
                        FileCount = 1,
                        LastActivityTime = lastActivity,
                        DaysUnused = daysOld,
                        PurposeExplanation = "Gói cài đặt hệ điều hành iOS (.ipsw) mà iTunes tải về máy tính khi bạn cập nhật/khôi phục iPhone trước đây.",
                        DeleteImpactExplanation = "Xóa KHÔNG ảnh hưởng dữ liệu trên iPhone hay bản sao lưu ảnh/danh bạ (MobileSync Backup). Nếu cần cập nhật iPhone lại sau này, iTunes sẽ tự tải bản iOS mới nhất."
                    });
                }
            }
        }
        catch { }
    }

    private static void AddDirectoryCacheCandidate(
        List<UnusedItem> items,
        string name,
        string path,
        UnusedCategory category,
        RiskLevel risk,
        bool requiresAdmin,
        long minBytes,
        string purpose,
        string impact,
        DateTime now,
        CancellationToken ct)
    {
        if (!Directory.Exists(path) || SafetyGuard.IsReparsePoint(path))
            return;

        var (size, count, latestWrite, samples) = MeasureDirectoryFast(path, ct);
        if (size < minBytes || count == 0)
            return;

        int daysOld = latestWrite == DateTime.MinValue ? 0 : Math.Max(0, (int)(now - latestWrite).TotalDays);

        items.Add(new UnusedItem
        {
            Name = name,
            FullPath = path,
            IsDirectory = true,
            Category = category,
            Risk = risk,
            RequiresAdmin = requiresAdmin,
            SizeBytes = size,
            FileCount = count,
            LastActivityTime = latestWrite,
            DaysUnused = daysOld,
            PurposeExplanation = purpose,
            DeleteImpactExplanation = impact,
            SampleFiles = samples
        });
    }

    private static (long bytes, int count, DateTime latestWrite, List<FileEntryInfo> samples) MeasureDirectoryFast(
        string rootDir,
        CancellationToken ct)
    {
        long total = 0;
        int count = 0;
        DateTime latest = DateTime.MinValue;
        var samples = new List<FileEntryInfo>(40);
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string cur = stack.Pop();
            DirectoryInfo di;
            try { di = new DirectoryInfo(cur); } catch { continue; }

            try
            {
                foreach (var fi in di.EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        long len = fi.Length;
                        total += len;
                        count++;
                        var wt = fi.LastWriteTime;
                        if (wt > latest) latest = wt;

                        if (samples.Count < 40)
                        {
                            samples.Add(new FileEntryInfo
                            {
                                Name = fi.Name,
                                FullPath = fi.FullName,
                                SizeBytes = len,
                                LastModified = wt
                            });
                        }
                        else if (len > samples[^1].SizeBytes)
                        {
                            samples[^1] = new FileEntryInfo
                            {
                                Name = fi.Name,
                                FullPath = fi.FullName,
                                SizeBytes = len,
                                LastModified = wt
                            };
                            samples.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                        }
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                foreach (var sub in di.EnumerateDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    stack.Push(sub.FullName);
                }
            }
            catch { }
        }

        samples.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        return (total, count, latest, samples);
    }

    /// <summary>
    /// Xóa các mục người dùng đã TỰ TÍCH CHỌN và xác nhận ở Tab 2.
    /// Hỗ trợ đưa vào Thùng rác (an toàn hơn) hoặc xóa trực tiếp.
    /// </summary>
    public async Task<CleanResultSummary> DeleteSelectedUnusedAsync(
        IReadOnlyList<UnusedItem> selectedItems,
        bool sendToRecycleBin,
        IProgress<CleanProgressReport>? progress,
        CancellationToken ct)
    {
        var summary = new CleanResultSummary
        {
            OperationName = sendToRecycleBin
                ? "Chuyển file không dùng đã chọn vào Thùng rác"
                : "Xóa trực tiếp file không dùng đã chọn"
        };

        await Task.Run(() =>
        {
            int total = Math.Max(1, selectedItems.Count);
            int idx = 0;

            foreach (var item in selectedItems)
            {
                ct.ThrowIfCancellationRequested();
                idx++;
                double pct = (double)(idx - 1) / total * 100.0;

                progress?.Report(new CleanProgressReport
                {
                    CurrentTarget = item.Name,
                    CurrentFile = item.FullPath,
                    Percent = pct,
                    BytesFreedSoFar = summary.BytesFreed,
                    FilesDeletedSoFar = summary.FilesDeleted
                });

                if (!SafetyGuard.ValidateUserApprovedUnusedTarget(item.FullPath, item.IsDirectory, out var blockReason))
                {
                    summary.Warnings.Add($"🛡 Đã chặn xóa [{item.Name}]: {blockReason}");
                    summary.FilesSkipped++;
                    summary.ItemResults.Add(new CleanItemResult
                    {
                        Name = item.Name,
                        Path = item.FullPath,
                        Outcome = CleanItemOutcome.NotCleaned,
                        FilesGuardBlocked = Math.Max(1, item.FileCount),
                        ReasonDetail = $"SafetyGuard chặn xóa: {blockReason}",
                        ActionHint = "Mục này có thể chứa dữ liệu được bảo vệ; hãy kiểm tra trực tiếp trong Explorer."
                    });
                    continue;
                }

                if (item.RequiresAdmin && !ShellHelper.IsRunningAsAdministrator())
                {
                    summary.Warnings.Add($"⚠ Bỏ qua [{item.Name}]: Cần quyền Quản trị viên (Admin).");
                    summary.FilesSkipped++;
                    summary.ItemResults.Add(new CleanItemResult
                    {
                        Name = item.Name,
                        Path = item.FullPath,
                        Outcome = CleanItemOutcome.NotCleaned,
                        FilesAccessDenied = Math.Max(1, item.FileCount),
                        ReasonDetail = "Thư mục hệ thống yêu cầu quyền Quản trị viên (Admin) để xóa.",
                        ActionHint = "Bấm nút 'Chạy lại với quyền Admin' rồi xóa lại mục này."
                    });
                    continue;
                }

                if (!item.IsDirectory)
                {
                    if (!File.Exists(item.FullPath))
                    {
                        summary.ItemResults.Add(new CleanItemResult
                        {
                            Name = item.Name,
                            Path = item.FullPath,
                            Outcome = CleanItemOutcome.FullyCleaned,
                            ReasonDetail = "Tệp không còn tồn tại (đã được dọn trước đó)."
                        });
                        continue;
                    }

                    try
                    {
                        long len = new FileInfo(item.FullPath).Length;
                        if (sendToRecycleBin)
                        {
                            if (ShellHelper.MoveToRecycleBin(item.FullPath, out var err))
                            {
                                summary.BytesFreed += len;
                                summary.FilesDeleted++;
                                summary.TargetsProcessed++;
                                summary.Details.Add($"✓ Đã đưa vào Thùng rác: {item.Name} ({FormatHelper.FormatBytes(len)}).");
                                summary.ItemResults.Add(new CleanItemResult
                                {
                                    Name = item.Name,
                                    Path = item.FullPath,
                                    Outcome = CleanItemOutcome.FullyCleaned,
                                    BytesFreed = len,
                                    FilesDeleted = 1,
                                    ReasonDetail = "Đã chuyển an toàn vào Thùng rác Windows."
                                });
                            }
                            else
                            {
                                summary.Warnings.Add($"⚠ {item.Name}: {err}");
                                summary.FilesSkipped++;
                                summary.ItemResults.Add(new CleanItemResult
                                {
                                    Name = item.Name,
                                    Path = item.FullPath,
                                    Outcome = CleanItemOutcome.NotCleaned,
                                    FilesLocked = 1,
                                    ReasonDetail = err ?? "Không thể chuyển tệp vào Thùng rác.",
                                    ActionHint = "Thử đóng chương trình đang mở tệp này hoặc bỏ chọn 'Đưa vào Thùng rác' để xóa trực tiếp."
                                });
                            }
                        }
                        else
                        {
                            var fi = new FileInfo(item.FullPath);
                            if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                                fi.Attributes &= ~FileAttributes.ReadOnly;
                            fi.Delete();
                            summary.BytesFreed += len;
                            summary.FilesDeleted++;
                            summary.TargetsProcessed++;
                            summary.Details.Add($"✓ Đã xóa vĩnh viễn: {item.Name} ({FormatHelper.FormatBytes(len)}).");
                            summary.ItemResults.Add(new CleanItemResult
                            {
                                Name = item.Name,
                                Path = item.FullPath,
                                Outcome = CleanItemOutcome.FullyCleaned,
                                BytesFreed = len,
                                FilesDeleted = 1,
                                ReasonDetail = "Đã xóa vĩnh viễn khỏi ổ đĩa."
                            });
                        }
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        summary.Warnings.Add($"⚠ Không đủ quyền xóa [{item.Name}]: {ex.Message}");
                        summary.FilesSkipped++;
                        summary.ItemResults.Add(new CleanItemResult
                        {
                            Name = item.Name,
                            Path = item.FullPath,
                            Outcome = CleanItemOutcome.NotCleaned,
                            FilesAccessDenied = 1,
                            ReasonDetail = "Bị từ chối quyền truy cập hoặc tệp đang bị khóa.",
                            ActionHint = "Chạy lại ứng dụng bằng quyền Admin hoặc đóng phần mềm đang dùng tệp."
                        });
                    }
                    catch (Exception ex)
                    {
                        summary.Warnings.Add($"⚠ Không thể xóa [{item.Name}]: {ex.Message}");
                        summary.FilesSkipped++;
                        summary.ItemResults.Add(new CleanItemResult
                        {
                            Name = item.Name,
                            Path = item.FullPath,
                            Outcome = CleanItemOutcome.NotCleaned,
                            FilesLocked = 1,
                            ReasonDetail = $"Tệp đang được chương trình khác sử dụng ({ex.Message}).",
                            ActionHint = GetLockHintForPath(item.FullPath)
                        });
                    }
                }
                else
                {
                    if (!Directory.Exists(item.FullPath))
                    {
                        summary.ItemResults.Add(new CleanItemResult
                        {
                            Name = item.Name,
                            Path = item.FullPath,
                            Outcome = CleanItemOutcome.FullyCleaned,
                            ReasonDetail = "Thư mục đã trống hoặc không còn tồn tại."
                        });
                        continue;
                    }

                    long freed = 0;
                    int deleted = 0;
                    int locked = 0;
                    int accessDenied = 0;
                    int guardBlocked = 0;
                    var lockedPaths = new List<string>();

                    CleanApprovedCacheDirectory(
                        item.FullPath,
                        ref freed,
                        ref deleted,
                        ref locked,
                        ref accessDenied,
                        ref guardBlocked,
                        lockedPaths,
                        progress,
                        item.Name,
                        pct,
                        summary,
                        ct);

                    int totalSkipped = locked + accessDenied + guardBlocked;
                    summary.BytesFreed += freed;
                    summary.FilesDeleted += deleted;
                    summary.FilesSkipped += totalSkipped;
                    summary.TargetsProcessed++;

                    foreach (var lp in lockedPaths)
                    {
                        if (summary.LockedFilePaths.Count < 300)
                            summary.LockedFilePaths.Add(lp);
                    }

                    var outcome = totalSkipped == 0
                        ? CleanItemOutcome.FullyCleaned
                        : deleted > 0
                            ? CleanItemOutcome.PartiallyCleaned
                            : CleanItemOutcome.NotCleaned;

                    var reasons = new List<string>();
                    if (locked > 0)
                    {
                        var lockers = ShellHelper.GetLockingProcessNames(lockedPaths);
                        reasons.Add(lockers.Count > 0
                            ? $"{locked:N0} tệp đang bị khóa bởi: {string.Join(", ", lockers.Take(4))}"
                            : $"{locked:N0} tệp đang bị ứng dụng khóa");
                    }
                    if (accessDenied > 0) reasons.Add($"{accessDenied:N0} tệp bị từ chối quyền truy cập");
                    if (guardBlocked > 0) reasons.Add($"{guardBlocked:N0} tệp nằm trong danh sách bảo vệ an toàn");

                    string reasonDetail = outcome == CleanItemOutcome.FullyCleaned
                        ? "Đã xóa sạch toàn bộ tệp cache trong thư mục này."
                        : "Không xóa được toàn bộ vì: " + string.Join("; ", reasons) + ".";

                    string hint = string.Empty;
                    if (locked > 0)
                        hint = GetLockHintForPath(item.FullPath);
                    else if (accessDenied > 0 && !ShellHelper.IsRunningAsAdministrator())
                        hint = "Hãy chạy ứng dụng với quyền Quản trị viên (Admin) để xóa nốt các tệp bị từ chối quyền.";

                    summary.ItemResults.Add(new CleanItemResult
                    {
                        Name = item.Name,
                        Path = item.FullPath,
                        Outcome = outcome,
                        BytesFreed = freed,
                        FilesDeleted = deleted,
                        FilesLocked = locked,
                        FilesAccessDenied = accessDenied,
                        FilesGuardBlocked = guardBlocked,
                        ReasonDetail = reasonDetail,
                        ActionHint = hint
                    });

                    summary.Details.Add(outcome == CleanItemOutcome.FullyCleaned
                        ? $"✓ {item.Name}: Đã xóa sạch {deleted:N0} tệp ({FormatHelper.FormatBytes(freed)})."
                        : $"⚠ {item.Name}: Đã xóa {deleted:N0} tệp ({FormatHelper.FormatBytes(freed)}), còn {totalSkipped:N0} tệp chưa xóa ({string.Join(", ", reasons)}).");
                }
            }

            progress?.Report(new CleanProgressReport
            {
                CurrentTarget = "Hoàn tất",
                CurrentFile = $"Đã giải phóng {summary.BytesFreedDisplay}",
                Percent = 100,
                BytesFreedSoFar = summary.BytesFreed,
                FilesDeletedSoFar = summary.FilesDeleted
            });
        }, ct);

        return summary;
    }

    private static string GetLockHintForPath(string path)
    {
        if (path.Contains(@"\Google\Chrome\", StringComparison.OrdinalIgnoreCase))
            return "Mẹo: Đóng hoàn toàn Google Chrome (kể cả biểu tượng chạy ngầm dưới khay hệ thống) rồi xóa lại.";
        if (path.Contains(@"\Microsoft\Edge\", StringComparison.OrdinalIgnoreCase))
            return "Mẹo: Đóng hoàn toàn Microsoft Edge rồi thử xóa lại.";
        if (path.Contains(@"\discord\", StringComparison.OrdinalIgnoreCase))
            return "Mẹo: Chuột phải biểu tượng Discord ở góc phải thanh Taskbar → Quit Discord rồi xóa lại.";
        if (path.Contains(@"\NVIDIA\", StringComparison.OrdinalIgnoreCase))
            return "Mẹo: Driver/NVIDIA Overlay đang giữ khóa một số tệp shader đang dùng; các tệp cũ đã được dọn, phần còn lại sẽ xóa được nếu tắt NVIDIA Overlay hoặc khởi động lại máy.";
        if (path.Contains(@"\Unity\", StringComparison.OrdinalIgnoreCase))
            return "Mẹo: Đóng Unity Editor và Unity Hub trước khi dọn để xóa sạch 100% cache Unity.";
        return "Mẹo: Đóng ứng dụng liên quan đang mở tệp này rồi thử xóa lại.";
    }

    private static void CleanApprovedCacheDirectory(
        string rootDir,
        ref long freedBytes,
        ref int deletedCount,
        ref int lockedCount,
        ref int accessDeniedCount,
        ref int guardBlockedCount,
        List<string> lockedPaths,
        IProgress<CleanProgressReport>? progress,
        string itemName,
        double basePct,
        CleanResultSummary summary,
        CancellationToken ct)
    {
        var visit = new Stack<string>();
        var prune = new Stack<string>();
        visit.Push(rootDir);

        while (visit.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string cur = visit.Pop();

            if (!string.Equals(SafetyGuard.NormalizePath(cur), SafetyGuard.NormalizePath(rootDir), StringComparison.OrdinalIgnoreCase))
            {
                if (!SafetyGuard.ValidateUserApprovedUnusedTarget(cur, true, out _))
                {
                    guardBlockedCount++;
                    continue;
                }
                prune.Push(cur);
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(cur))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SafetyGuard.ValidateUserApprovedUnusedTarget(file, false, out _))
                    {
                        guardBlockedCount++;
                        continue;
                    }
                    try
                    {
                        var fi = new FileInfo(file);
                        long len = fi.Length;
                        if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                            fi.Attributes &= ~FileAttributes.ReadOnly;
                        fi.Delete();
                        freedBytes += len;
                        deletedCount++;

                        if (deletedCount % 40 == 0)
                        {
                            progress?.Report(new CleanProgressReport
                            {
                                CurrentTarget = itemName,
                                CurrentFile = fi.Name,
                                Percent = basePct,
                                BytesFreedSoFar = summary.BytesFreed + freedBytes,
                                FilesDeletedSoFar = summary.FilesDeleted + deletedCount
                            });
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        accessDeniedCount++;
                        if (lockedPaths.Count < 200) lockedPaths.Add(file);
                    }
                    catch (IOException)
                    {
                        lockedCount++;
                        if (lockedPaths.Count < 200) lockedPaths.Add(file);
                    }
                    catch
                    {
                        lockedCount++;
                        if (lockedPaths.Count < 200) lockedPaths.Add(file);
                    }
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedCount++; }
            catch { }

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(cur))
                {
                    if (SafetyGuard.IsReparsePoint(sub)) continue;
                    visit.Push(sub);
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedCount++; }
            catch { }
        }

        while (prune.Count > 0)
        {
            string sub = prune.Pop();
            try
            {
                if (Directory.Exists(sub) && !SafetyGuard.IsReparsePoint(sub) && !Directory.EnumerateFileSystemEntries(sub).Any())
                {
                    var di = new DirectoryInfo(sub);
                    if ((di.Attributes & FileAttributes.ReadOnly) != 0)
                        di.Attributes &= ~FileAttributes.ReadOnly;
                    di.Delete(false);
                }
            }
            catch { }
        }
    }
}
