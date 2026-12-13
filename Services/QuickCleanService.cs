using System.Diagnostics;
using System.IO;
using ManagerPC.Models;

namespace ManagerPC.Services;

/// <summary>
/// Động cơ quét và dọn nhanh CHỈ xử lý đúng 3 nhóm an toàn:
/// 1) Thư mục rác (Recycle Bin, WER, Crash Dumps)
/// 2) Tệp tạm (%TEMP%, Windows\Temp, Thumbnails, DirectX Shader Cache, INetCache)
/// 3) Bản cập nhật Windows cũ (SoftwareDistribution\Download, Delivery Optimization, Windows.old, DISM WinSxS)
/// </summary>
public sealed class QuickCleanService
{
    private const int MaxPreviewFilesPerTarget = 400;

    public List<CleanTargetItem> CreateDefaultTargets()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string userTemp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        string systemDrive = Path.GetPathRoot(windowsDir) ?? @"C:\";

        var targets = new List<CleanTargetItem>
        {
            // === NHÓM 1: THƯ MỤC RÁC ===
            new()
            {
                Id = "recycle-bin",
                Name = "Thùng rác Windows (Recycle Bin)",
                Group = CleanGroup.JunkFolder,
                ExecutionKind = CleanupExecutionKind.RecycleBin,
                Description = "Các tệp bạn đã xóa trước đó nhưng vẫn còn nằm trong Thùng rác và chiếm dung lượng ổ đĩa.",
                SafetyNote = "An toàn nếu bạn chắc chắn không cần khôi phục tệp trong Thùng rác.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string> { @"$Recycle.Bin (Toàn bộ ổ đĩa)" }
            },
            new()
            {
                Id = "wer-reports",
                Name = "Báo cáo lỗi Windows (WER)",
                Group = CleanGroup.JunkFolder,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Các tệp nhật ký sự cố do Windows Error Reporting sinh ra khi ứng dụng bị treo hoặc đóng đột ngột.",
                SafetyNote = "An toàn tuyệt đối — chỉ là log gửi báo cáo lỗi cũ.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string>
                {
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue"),
                    Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue")
                }
            },
            new()
            {
                Id = "crash-dumps",
                Name = "Tệp Dump lỗi ứng dụng & Minidump",
                Group = CleanGroup.JunkFolder,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Ảnh chụp bộ nhớ (.dmp) được tạo khi phần mềm hoặc hệ thống gặp màn hình xanh / crash.",
                SafetyNote = "An toàn tuyệt đối — chỉ dùng cho kỹ sư gỡ lỗi, xóa không ảnh hưởng hệ thống.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string>
                {
                    Path.Combine(localAppData, "CrashDumps"),
                    Path.Combine(windowsDir, "Minidump")
                }
            },

            // === NHÓM 2: TỆP TẠM ===
            new()
            {
                Id = "user-temp",
                Name = "Tệp tạm người dùng (%TEMP%)",
                Group = CleanGroup.TempFile,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Tệp giải nén tạm và bộ đệm ngắn hạn của ứng dụng trong quá trình hoạt động.",
                SafetyNote = "An toàn tuyệt đối — các tệp đang được chương trình sử dụng sẽ tự động được bỏ qua.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string> { userTemp }
            },
            new()
            {
                Id = "windows-temp",
                Name = "Tệp tạm hệ thống (Windows\\Temp)",
                Group = CleanGroup.TempFile,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Tệp tạm do dịch vụ hệ thống và trình cài đặt Windows tạo ra.",
                SafetyNote = "An toàn tuyệt đối — yêu cầu quyền Admin để dọn đầy đủ.",
                RequiresAdmin = true,
                DefaultSelected = true,
                TargetPaths = new List<string> { Path.Combine(windowsDir, "Temp") }
            },
            new()
            {
                Id = "thumbnail-cache",
                Name = "Bộ đệm hình thu nhỏ (Thumbnails)",
                Group = CleanGroup.TempFile,
                ExecutionKind = CleanupExecutionKind.FilePatternInDirectory,
                FileSearchPattern = "thumbcache_*.db",
                Description = "Tệp cache ảnh xem trước của File Explorer (thumbcache_*.db).",
                SafetyNote = "An toàn tuyệt đối — Windows tự tạo lại nhẹ nhàng khi bạn mở thư mục ảnh.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string> { Path.Combine(localAppData, "Microsoft", "Windows", "Explorer") }
            },
            new()
            {
                Id = "d3d-shader-cache",
                Name = "Bộ đệm DirectX Shader tạm (Windows)",
                Group = CleanGroup.TempFile,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Cache biên dịch đồ họa tạm của DirectX do Windows quản lý.",
                SafetyNote = "An toàn tuyệt đối — không động tới game hay file save game.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string> { Path.Combine(localAppData, "D3DSCache") }
            },
            new()
            {
                Id = "inet-cache",
                Name = "Tệp tạm mạng Windows (INetCache)",
                Group = CleanGroup.TempFile,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Bộ nhớ đệm tải web tạm thời dùng chung bởi các thành phần hệ thống Windows.",
                SafetyNote = "An toàn — không ảnh hưởng mật khẩu hay dấu trang trình duyệt.",
                RequiresAdmin = false,
                DefaultSelected = true,
                TargetPaths = new List<string> { Path.Combine(localAppData, "Microsoft", "Windows", "INetCache") }
            },

            // === NHÓM 3: BẢN CẬP NHẬT WINDOWS CŨ ===
            new()
            {
                Id = "wu-download",
                Name = "Bộ nhớ đệm tải xuống Windows Update",
                Group = CleanGroup.OldWindowsUpdate,
                ExecutionKind = CleanupExecutionKind.WindowsUpdateDownload,
                Description = "Các gói cài đặt bản vá cũ đã tải về trong SoftwareDistribution\\Download.",
                SafetyNote = "An toàn — tự tạm dừng dịch vụ Windows Update khi dọn và bật lại ngay sau đó (cần Admin).",
                RequiresAdmin = true,
                DefaultSelected = true,
                TargetPaths = new List<string> { Path.Combine(windowsDir, "SoftwareDistribution", "Download") }
            },
            new()
            {
                Id = "delivery-optimization",
                Name = "Cache cập nhật P2P (Delivery Optimization)",
                Group = CleanGroup.OldWindowsUpdate,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Bản sao gói cập nhật Windows/Store lưu tạm để chia sẻ cập nhật giữa các máy.",
                SafetyNote = "An toàn tuyệt đối — yêu cầu quyền Admin.",
                RequiresAdmin = true,
                DefaultSelected = true,
                TargetPaths = new List<string>
                {
                    Path.Combine(windowsDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")
                }
            },
            new()
            {
                Id = "dism-winsxs",
                Name = "Dọn bản vá WinSxS cũ (DISM chính thức)",
                Group = CleanGroup.OldWindowsUpdate,
                ExecutionKind = CleanupExecutionKind.DismComponentCleanup,
                Description = "Sử dụng công cụ chuẩn Microsoft DISM (/StartComponentCleanup) để dọn bản cập nhật cũ đã bị thay thế trong kho hệ thống.",
                SafetyNote = "An toàn chuẩn Microsoft — KHÔNG xóa tay WinSxS; chỉ chạy khi có quyền Admin (mất ~1–3 phút).",
                RequiresAdmin = true,
                DefaultSelected = false, // Mặc định tắt trong tích chọn tùy chỉnh, nhưng người dùng có thể bật hoặc chạy qua "Xóa tất cả" nếu chọn
                TargetPaths = new List<string> { "DISM.exe /Online /Cleanup-Image /StartComponentCleanup" }
            }
        };

        // Chỉ thêm Windows.old nếu thực sự tồn tại trên máy
        string windowsOld = Path.Combine(systemDrive, "Windows.old");
        if (Directory.Exists(windowsOld))
        {
            targets.Add(new CleanTargetItem
            {
                Id = "windows-old",
                Name = "Bản cài Windows cũ (Windows.old)",
                Group = CleanGroup.OldWindowsUpdate,
                ExecutionKind = CleanupExecutionKind.DirectoryContents,
                Description = "Bản sao phiên bản Windows cũ lưu lại sau khi nâng cấp hệ điều hành.",
                SafetyNote = "Sau khi xóa sẽ không thể quay ngược về bản Windows trước đó (cần Admin).",
                RequiresAdmin = true,
                DefaultSelected = true,
                TargetPaths = new List<string> { windowsOld }
            });
        }

        foreach (var t in targets)
            t.IsSelected = t.DefaultSelected;

        return targets;
    }

    public async Task ScanTargetsAsync(
        IReadOnlyList<CleanTargetItem> targets,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            var opts = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(4, Math.Max(1, Environment.ProcessorCount)),
                CancellationToken = ct
            };

            Parallel.ForEach(targets, opts, target =>
            {
                ct.ThrowIfCancellationRequested();
                statusProgress?.Report($"Đang quét: {target.Name}...");
                ScanSingleTarget(target, ct);
            });
        }, ct);
    }

    private static void ScanSingleTarget(CleanTargetItem target, CancellationToken ct)
    {
        target.PreviewFiles = new List<FileEntryInfo>();
        target.PreviewTruncated = false;

        if (target.ExecutionKind == CleanupExecutionKind.RecycleBin)
        {
            var (bytes, count) = ShellHelper.QueryRecycleBin();
            var preview = ShellHelper.EnumerateRecycleBinPreview(MaxPreviewFilesPerTarget);
            target.TotalBytes = bytes;
            target.FileCount = count;
            target.PreviewFiles = preview;
            target.PreviewTruncated = count > preview.Count;
            target.IsScanned = true;
            target.StatusText = count == 0 ? "Đang trống" : "Sẵn sàng dọn";
            return;
        }

        if (target.ExecutionKind == CleanupExecutionKind.DismComponentCleanup)
        {
            target.TotalBytes = 0;
            target.FileCount = 0;
            target.IsScanned = true;
            target.StatusText = ShellHelper.IsRunningAsAdministrator()
                ? "Sẵn sàng (lệnh DISM chuẩn)"
                : "Cần quyền Admin";
            return;
        }

        long totalBytes = 0;
        int fileCount = 0;
        bool accessDeniedSome = false;
        var previewList = new List<FileEntryInfo>(Math.Min(MaxPreviewFilesPerTarget, 128));

        foreach (var root in target.TargetPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;

            if (target.ExecutionKind == CleanupExecutionKind.FilePatternInDirectory)
            {
                try
                {
                    var pattern = target.FileSearchPattern ?? "*";
                    foreach (var fi in new DirectoryInfo(root).EnumerateFiles(pattern, SearchOption.TopDirectoryOnly))
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        long len = SafeFileLength(fi);
                        totalBytes += len;
                        fileCount++;
                        AddPreview(previewList, fi, len, ref target);
                    }
                }
                catch (UnauthorizedAccessException) { accessDeniedSome = true; }
                catch { }
            }
            else
            {
                ScanDirectoryRecursive(root, ref totalBytes, ref fileCount, ref accessDeniedSome, previewList, target, ct);
            }
        }

        target.TotalBytes = totalBytes;
        target.FileCount = fileCount;
        target.PreviewFiles = previewList.OrderByDescending(x => x.SizeBytes).ToList();
        target.IsScanned = true;

        if (fileCount == 0 && accessDeniedSome && target.RequiresAdmin && !ShellHelper.IsRunningAsAdministrator())
            target.StatusText = "Cần quyền Admin để đọc";
        else if (fileCount == 0)
            target.StatusText = "Sạch sẽ";
        else if (target.RequiresAdmin && !ShellHelper.IsRunningAsAdministrator())
            target.StatusText = "Cần Admin để dọn đầy đủ";
        else
            target.StatusText = "Sẵn sàng dọn";
    }

    private static void ScanDirectoryRecursive(
        string rootDir,
        ref long totalBytes,
        ref int fileCount,
        ref bool accessDeniedSome,
        List<FileEntryInfo> previewList,
        CleanTargetItem target,
        CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = stack.Pop();
            DirectoryInfo di;
            try { di = new DirectoryInfo(current); } catch { continue; }

            try
            {
                foreach (var fi in di.EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        long len = fi.Length;
                        totalBytes += len;
                        fileCount++;
                        AddPreview(previewList, fi, len, ref target);
                    }
                    catch { }
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedSome = true; }
            catch { }

            try
            {
                foreach (var sub in di.EnumerateDirectories())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        stack.Push(sub.FullName);
                    }
                    catch { }
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedSome = true; }
            catch { }
        }
    }

    private static void AddPreview(List<FileEntryInfo> list, FileInfo fi, long len, ref CleanTargetItem target)
    {
        if (list.Count < MaxPreviewFilesPerTarget)
        {
            list.Add(new FileEntryInfo
            {
                Name = fi.Name,
                FullPath = fi.FullName,
                SizeBytes = len,
                LastModified = SafeDate(() => fi.LastWriteTime),
                LastAccessed = SafeDate(() => fi.LastAccessTime)
            });
        }
        else
        {
            target.PreviewTruncated = true;
            // Giữ lại các file lớn trong preview để người dùng luôn thấy rõ file nào nặng nhất
            int minIdx = -1;
            long minSize = len;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].SizeBytes < minSize)
                {
                    minSize = list[i].SizeBytes;
                    minIdx = i;
                }
            }
            if (minIdx >= 0)
            {
                list[minIdx] = new FileEntryInfo
                {
                    Name = fi.Name,
                    FullPath = fi.FullName,
                    SizeBytes = len,
                    LastModified = SafeDate(() => fi.LastWriteTime),
                    LastAccessed = SafeDate(() => fi.LastAccessTime)
                };
            }
        }
    }

    public async Task<CleanResultSummary> ExecuteCleanAsync(
        IReadOnlyList<CleanTargetItem> targetsToClean,
        string operationName,
        IProgress<CleanProgressReport>? progress,
        CancellationToken ct)
    {
        var summary = new CleanResultSummary { OperationName = operationName };
        bool isAdmin = ShellHelper.IsRunningAsAdministrator();

        await Task.Run(() =>
        {
            int totalTargets = Math.Max(1, targetsToClean.Count);
            int processed = 0;

            foreach (var target in targetsToClean)
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                double basePct = (double)(processed - 1) / totalTargets * 100.0;

                progress?.Report(new CleanProgressReport
                {
                    CurrentTarget = target.Name,
                    CurrentFile = "Đang chuẩn bị...",
                    Percent = basePct,
                    BytesFreedSoFar = summary.BytesFreed,
                    FilesDeletedSoFar = summary.FilesDeleted
                });

                if (target.RequiresAdmin && !isAdmin &&
                    (target.ExecutionKind == CleanupExecutionKind.WindowsUpdateDownload ||
                     target.ExecutionKind == CleanupExecutionKind.DismComponentCleanup))
                {
                    summary.Warnings.Add($"Bỏ qua [{target.Name}] vì cần quyền Quản trị viên (Admin).");
                    target.StatusText = "Cần quyền Admin";
                    summary.ItemResults.Add(new CleanItemResult
                    {
                        Name = target.Name,
                        Path = target.PathsDisplay,
                        Outcome = CleanItemOutcome.NotCleaned,
                        FilesAccessDenied = Math.Max(1, target.FileCount),
                        ReasonDetail = "Hạng mục hệ thống yêu cầu quyền Quản trị viên (Admin).",
                        ActionHint = "Bấm nút 'Chạy lại với quyền Admin' để xóa triệt để."
                    });
                    continue;
                }

                long targetFreed = 0;
                int targetDeleted = 0;
                int targetLocked = 0;
                int targetAccessDenied = 0;
                int targetGuardBlocked = 0;
                var targetLockedPaths = new List<string>();
                string itemReason = string.Empty;
                string itemHint = string.Empty;

                switch (target.ExecutionKind)
                {
                    case CleanupExecutionKind.RecycleBin:
                    {
                        var (beforeBytes, beforeCount) = ShellHelper.QueryRecycleBin();
                        if (beforeCount > 0 || beforeBytes > 0)
                        {
                            if (ShellHelper.EmptyRecycleBin(out var err))
                            {
                                targetFreed = beforeBytes;
                                targetDeleted = beforeCount;
                                itemReason = "Đã làm trống Thùng rác Windows.";
                                summary.Details.Add($"✓ {target.Name}: Đã dọn {beforeCount:N0} mục ({FormatHelper.FormatBytes(beforeBytes)}).");
                            }
                            else
                            {
                                targetLocked = Math.Max(1, beforeCount);
                                itemReason = err ?? "Không thể làm trống Thùng rác.";
                                summary.Warnings.Add($"⚠ {target.Name}: {err}");
                            }
                        }
                        break;
                    }

                    case CleanupExecutionKind.FilePatternInDirectory:
                    {
                        var pattern = target.FileSearchPattern ?? "*";
                        foreach (var root in target.TargetPaths)
                        {
                            if (!Directory.Exists(root)) continue;
                            IEnumerable<string> files;
                            try { files = Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly).ToList(); }
                            catch (UnauthorizedAccessException) { targetAccessDenied++; continue; }
                            catch { continue; }

                            foreach (var file in files)
                            {
                                ct.ThrowIfCancellationRequested();
                                DeleteFileSafely(file, target.TargetPaths, ref targetFreed, ref targetDeleted,
                                    ref targetLocked, ref targetAccessDenied, ref targetGuardBlocked, targetLockedPaths,
                                    progress, target.Name, basePct, summary);
                            }
                        }
                        BuildTargetOutcomeMessages(target, isAdmin, targetLocked, targetAccessDenied, targetGuardBlocked,
                            targetLockedPaths, out itemReason, out itemHint,
                            defaultCleanMessage: "Đã xóa sạch toàn bộ bộ đệm hình thu nhỏ.");
                        summary.Details.Add($"✓ {target.Name}: Đã xóa {targetDeleted:N0} tệp ({FormatHelper.FormatBytes(targetFreed)}), bỏ qua {targetLocked + targetAccessDenied + targetGuardBlocked:N0} tệp.");
                        break;
                    }

                    case CleanupExecutionKind.DirectoryContents:
                    {
                        foreach (var root in target.TargetPaths)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!Directory.Exists(root)) continue;
                            CleanDirectoryContentsSafely(root, target.TargetPaths, ref targetFreed, ref targetDeleted,
                                ref targetLocked, ref targetAccessDenied, ref targetGuardBlocked, targetLockedPaths,
                                progress, target.Name, basePct, summary, ct);
                        }
                        BuildTargetOutcomeMessages(target, isAdmin, targetLocked, targetAccessDenied, targetGuardBlocked,
                            targetLockedPaths, out itemReason, out itemHint,
                            defaultCleanMessage: "Đã xóa sạch toàn bộ tệp trong hạng mục này.");
                        summary.Details.Add($"✓ {target.Name}: Đã xóa {targetDeleted:N0} tệp ({FormatHelper.FormatBytes(targetFreed)}), bỏ qua {targetLocked + targetAccessDenied + targetGuardBlocked:N0} tệp.");
                        break;
                    }

                    case CleanupExecutionKind.WindowsUpdateDownload:
                    {
                        bool wuWasRunning = IsServiceRunning("wuauserv");
                        bool bitsWasRunning = IsServiceRunning("bits");
                        try
                        {
                            if (wuWasRunning) RunCommandQuiet("net", "stop wuauserv", 15000);
                            if (bitsWasRunning) RunCommandQuiet("net", "stop bits", 15000);

                            foreach (var root in target.TargetPaths)
                            {
                                if (!Directory.Exists(root)) continue;
                                CleanDirectoryContentsSafely(root, target.TargetPaths, ref targetFreed, ref targetDeleted,
                                    ref targetLocked, ref targetAccessDenied, ref targetGuardBlocked, targetLockedPaths,
                                    progress, target.Name, basePct, summary, ct);
                            }
                            BuildTargetOutcomeMessages(target, isAdmin, targetLocked, targetAccessDenied, targetGuardBlocked,
                                targetLockedPaths, out itemReason, out itemHint,
                                defaultCleanMessage: "Đã tạm dừng dịch vụ Windows Update, dọn sạch cache bản vá cũ và khôi phục dịch vụ an toàn.");
                            summary.Details.Add($"✓ {target.Name}: Đã xóa {targetDeleted:N0} tệp ({FormatHelper.FormatBytes(targetFreed)}).");
                        }
                        finally
                        {
                            if (bitsWasRunning) RunCommandQuiet("net", "start bits", 15000);
                            if (wuWasRunning) RunCommandQuiet("net", "start wuauserv", 15000);
                        }
                        break;
                    }

                    case CleanupExecutionKind.DismComponentCleanup:
                    {
                        long freeBefore = ShellHelper.GetSystemDriveHealth().FreeBytes;
                        progress?.Report(new CleanProgressReport
                        {
                            CurrentTarget = target.Name,
                            CurrentFile = "Đang chạy DISM /Online /Cleanup-Image /StartComponentCleanup (có thể mất 1–3 phút)...",
                            Percent = basePct,
                            BytesFreedSoFar = summary.BytesFreed,
                            FilesDeletedSoFar = summary.FilesDeleted
                        });

                        var (exitCode, dismOut) = RunCommandQuiet("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", 300000);
                        long freeAfter = ShellHelper.GetSystemDriveHealth().FreeBytes;
                        long gained = Math.Max(0, freeAfter - freeBefore);
                        targetFreed = gained;

                        if (exitCode == 0)
                        {
                            itemReason = "DISM đã hoàn tất dọn dẹp kho thành phần WinSxS chuẩn Microsoft.";
                            summary.Details.Add($"✓ {target.Name}: Hoàn tất chuẩn Microsoft DISM (giải phóng khoảng {FormatHelper.FormatBytes(gained)}).");
                        }
                        else
                        {
                            targetAccessDenied = 1;
                            itemReason = $"DISM trả về mã lỗi {exitCode}.";
                            summary.Warnings.Add($"⚠ {target.Name}: DISM trả về mã {exitCode}. {dismOut.Trim()}");
                        }
                        break;
                    }
                }

                int targetSkipped = targetLocked + targetAccessDenied + targetGuardBlocked;
                summary.BytesFreed += targetFreed;
                summary.FilesDeleted += targetDeleted;
                summary.FilesSkipped += targetSkipped;
                summary.TargetsProcessed++;

                foreach (var lp in targetLockedPaths)
                {
                    if (summary.LockedFilePaths.Count < 300)
                        summary.LockedFilePaths.Add(lp);
                }

                summary.ItemResults.Add(new CleanItemResult
                {
                    Name = target.Name,
                    Path = target.PathsDisplay,
                    Outcome = targetSkipped == 0
                        ? CleanItemOutcome.FullyCleaned
                        : (targetDeleted > 0 || targetFreed > 0)
                            ? CleanItemOutcome.PartiallyCleaned
                            : CleanItemOutcome.NotCleaned,
                    BytesFreed = targetFreed,
                    FilesDeleted = targetDeleted,
                    FilesLocked = targetLocked,
                    FilesAccessDenied = targetAccessDenied,
                    FilesGuardBlocked = targetGuardBlocked,
                    ReasonDetail = itemReason,
                    ActionHint = itemHint
                });
                target.StatusText = targetSkipped > 0
                    ? (targetAccessDenied > 0 && !isAdmin ? $"Cần Admin ({targetSkipped} tệp)" : $"Đã dọn ({targetSkipped} tệp đang khóa)")
                    : "Đã dọn sạch";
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

    private static void BuildTargetOutcomeMessages(
        CleanTargetItem target,
        bool isAdmin,
        int lockedCount,
        int accessDeniedCount,
        int guardBlockedCount,
        List<string> lockedPaths,
        out string reasonDetail,
        out string actionHint,
        string defaultCleanMessage)
    {
        if (lockedCount == 0 && accessDeniedCount == 0 && guardBlockedCount == 0)
        {
            reasonDetail = defaultCleanMessage;
            actionHint = string.Empty;
            return;
        }

        var parts = new List<string>();
        if (lockedCount > 0)
        {
            var lockers = ShellHelper.GetLockingProcessNames(lockedPaths);
            parts.Add(lockers.Count > 0
                ? $"{lockedCount:N0} tệp đang bị khóa bởi: {string.Join(", ", lockers.Take(4))}"
                : $"{lockedCount:N0} tệp đang được Windows/ứng dụng giữ khóa mở");
        }
        if (accessDeniedCount > 0)
            parts.Add($"{accessDeniedCount:N0} tệp bị từ chối quyền truy cập");
        if (guardBlockedCount > 0)
            parts.Add($"{guardBlockedCount:N0} tệp được SafetyGuard giữ lại an toàn");

        reasonDetail = "Chưa xóa hết vì: " + string.Join("; ", parts) + ".";

        if (accessDeniedCount > 0 && !isAdmin)
            actionHint = "Bấm 'Chạy lại với quyền Admin' để dọn triệt để các tệp hệ thống bị từ chối quyền.";
        else if (lockedCount > 0)
            actionHint = "Bạn có thể tắt app đang khóa ở tab 'Tiến trình & Dịch vụ' hoặc bấm 'Hẹn xóa khi khởi động lại' bên dưới.";
        else
            actionHint = string.Empty;
    }

    private static void CleanDirectoryContentsSafely(
        string rootDir,
        IReadOnlyList<string> allowedRoots,
        ref long freedBytes,
        ref int deletedCount,
        ref int lockedCount,
        ref int accessDeniedCount,
        ref int guardBlockedCount,
        List<string> lockedPaths,
        IProgress<CleanProgressReport>? progress,
        string targetName,
        double basePct,
        CleanResultSummary summary,
        CancellationToken ct)
    {
        var dirsToVisit = new Stack<string>();
        var dirsToPrune = new Stack<string>();
        dirsToVisit.Push(rootDir);

        while (dirsToVisit.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string cur = dirsToVisit.Pop();

            if (!string.Equals(SafetyGuard.NormalizePath(cur), SafetyGuard.NormalizePath(rootDir), StringComparison.OrdinalIgnoreCase))
            {
                if (!SafetyGuard.ValidateQuickCleanTarget(cur, allowedRoots, out _))
                {
                    guardBlockedCount++;
                    continue;
                }
                dirsToPrune.Push(cur);
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(cur))
                {
                    ct.ThrowIfCancellationRequested();
                    DeleteFileSafely(file, allowedRoots, ref freedBytes, ref deletedCount,
                        ref lockedCount, ref accessDeniedCount, ref guardBlockedCount, lockedPaths,
                        progress, targetName, basePct, summary);
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedCount++; }
            catch { }

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(cur))
                {
                    ct.ThrowIfCancellationRequested();
                    if (SafetyGuard.IsReparsePoint(sub)) continue;
                    dirsToVisit.Push(sub);
                }
            }
            catch (UnauthorizedAccessException) { accessDeniedCount++; }
            catch { }
        }

        // Xóa các thư mục con đã rỗng (không xóa thư mục gốc như %TEMP%)
        while (dirsToPrune.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string sub = dirsToPrune.Pop();
            try
            {
                if (Directory.Exists(sub) &&
                    !SafetyGuard.IsReparsePoint(sub) &&
                    !Directory.EnumerateFileSystemEntries(sub).Any())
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

    private static void DeleteFileSafely(
        string filePath,
        IReadOnlyList<string> allowedRoots,
        ref long freedBytes,
        ref int deletedCount,
        ref int lockedCount,
        ref int accessDeniedCount,
        ref int guardBlockedCount,
        List<string> lockedPaths,
        IProgress<CleanProgressReport>? progress,
        string targetName,
        double basePct,
        CleanResultSummary summary)
    {
        if (!SafetyGuard.ValidateQuickCleanTarget(filePath, allowedRoots, out _))
        {
            guardBlockedCount++;
            return;
        }

        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return;

            long len = fi.Length;
            if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                fi.Attributes &= ~FileAttributes.ReadOnly;

            fi.Delete();
            freedBytes += len;
            deletedCount++;

            if (deletedCount % 30 == 0)
            {
                progress?.Report(new CleanProgressReport
                {
                    CurrentTarget = targetName,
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
            if (lockedPaths.Count < 200) lockedPaths.Add(filePath);
        }
        catch (IOException)
        {
            lockedCount++;
            if (lockedPaths.Count < 200) lockedPaths.Add(filePath);
        }
        catch
        {
            lockedCount++;
            if (lockedPaths.Count < 200) lockedPaths.Add(filePath);
        }
    }

    private static bool IsServiceRunning(string serviceName)
    {
        var (_, output) = RunCommandQuiet("sc.exe", $"query {serviceName}", 5000);
        return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static (int exitCode, string output) RunCommandQuiet(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (-1, "Quá thời gian chờ.");
            }
            return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static long SafeFileLength(FileInfo fi)
    {
        try { return fi.Length; } catch { return 0; }
    }

    private static DateTime SafeDate(Func<DateTime> getter)
    {
        try { return getter(); } catch { return DateTime.MinValue; }
    }
}
