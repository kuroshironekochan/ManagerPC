using System.Diagnostics;
using System.IO;
using ManagerPC.Models;
using ManagerPC.Services;

int passed = 0;
int failed = 0;

void Assert(bool condition, string name, string? detail = null)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}" + (detail != null ? $" -> {detail}" : ""));
    }
}

string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
string tempRoot = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

Console.WriteLine("=== 1. KIỂM THỬ SAFETYGUARD (CHẶN XÓA DỮ LIỆU QUAN TRỌNG) ===");

string[] quickAllowed = { tempRoot, Path.Combine(windowsDir, "Temp") };

// Chặn tuyệt đối tài liệu, save game, hệ thống, bí mật, path traversal
string[] mustBlockQuick =
{
    @"C:\",
    windowsDir,
    Path.Combine(windowsDir, "System32", "kernel32.dll"),
    Path.Combine(windowsDir, "SysWOW64", "ntdll.dll"),
    Path.Combine(windowsDir, "WinSxS", "somepkg"),
    Path.Combine(windowsDir, "Installer", "abc.msi"),
    @"C:\Program Files\Unity\Editor.exe",
    @"C:\Riot Games\VALORANT\live\game.pak",
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "report.docx"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "learn", "project.cs"),
    Path.Combine(userProfile, "Saved Games", "Cyberpunk", "save.dat"),
    Path.Combine(userProfile, "AppData", "LocalLow", "HollowKnight", "user1.dat"),
    Path.Combine(userProfile, ".ssh", "id_rsa"),
    Path.Combine(tempRoot, "..", "..", "Documents", "important.docx"),
    Path.Combine(windowsDir, "Temp2", "spoof.tmp"),
    Path.Combine(tempRoot, ".env"),
    Path.Combine(tempRoot, "secret.pem"),
    @"C:\pagefile.sys"
};

foreach (var p in mustBlockQuick)
{
    bool allowed = SafetyGuard.ValidateQuickCleanTarget(p, quickAllowed, out var reason);
    Assert(!allowed, $"QuickClean chặn: {p}", $"Không được phép cho qua (reason={reason})");
}

// Chặn xóa bí mật trình duyệt & thư mục gốc trình duyệt ở Tab 2
string chromeRoot = Path.Combine(localAppData, "Google", "Chrome", "User Data");
string[] mustBlockUnused =
{
    Path.Combine(userProfile, "Downloads"),
    chromeRoot,
    Path.Combine(chromeRoot, "Default", "Cookies"),
    Path.Combine(chromeRoot, "Default", "Login Data"),
    Path.Combine(chromeRoot, "Default", "Bookmarks"),
    Path.Combine(chromeRoot, "Default", "History"),
    Path.Combine(chromeRoot, "Default", "Extensions", "abc"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "file.zip"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "note.txt"),
    Path.Combine(userProfile, "Saved Games", "game.sav"),
    @"C:\Windows\System32\drivers\etc\hosts"
};

foreach (var p in mustBlockUnused)
{
    bool allowed = SafetyGuard.ValidateUserApprovedUnusedTarget(p, isDirectory: false, out _);
    Assert(!allowed, $"UnusedClean chặn: {p}");
}

// Chặn thư mục chứa dấu hiệu dự án (.git / .csproj) trong Downloads
string fakeProjectInDownloads = Path.Combine(userProfile, "Downloads", $"_ManagerPC_FakeProjectTest_{Guid.NewGuid():N}");
Directory.CreateDirectory(fakeProjectInDownloads);
try
{
    File.WriteAllText(Path.Combine(fakeProjectInDownloads, "package.json"), "{}");
    bool allowedProj = SafetyGuard.ValidateUserApprovedUnusedTarget(fakeProjectInDownloads, isDirectory: true, out var projReason);
    Assert(!allowedProj, "Chặn xóa thư mục dự án (package.json) ngay cả khi nằm trong Downloads", projReason);
}
finally
{
    Directory.Delete(fakeProjectInDownloads, true);
}

// Regression test: Cho phép xóa gói cache Unity/npm có chứa package.json hoặc thư mục con tên Extensions/Preferences
string fakeUnityCachePkg = Path.Combine(localAppData, "Unity", "cache", $"_ManagerPC_UnityTest_{Guid.NewGuid():N}");
string fakeUnityInnerPkg = Path.Combine(fakeUnityCachePkg, "package");
string fakeUnityExtensions = Path.Combine(fakeUnityInnerPkg, "Extensions");
Directory.CreateDirectory(fakeUnityExtensions);
try
{
    File.WriteAllText(Path.Combine(fakeUnityInnerPkg, "package.json"), "{\"name\":\"com.test\"}");
    File.WriteAllBytes(Path.Combine(fakeUnityExtensions, "cached.asset"), new byte[4096]);

    var testUnusedItem = new UnusedItem
    {
        Name = "Unity Cache Regression Sandbox",
        FullPath = fakeUnityCachePkg,
        IsDirectory = true,
        Category = UnusedCategory.DeveloperPackageCache,
        SizeBytes = 4096,
        FileCount = 2
    };

    var unusedSvc = new UnusedFilesAnalyzer();
    var unityRes = await unusedSvc.DeleteSelectedUnusedAsync(new[] { testUnusedItem }, sendToRecycleBin: false, null, CancellationToken.None);
    Assert(unityRes.FilesDeleted == 2 && unityRes.FilesSkipped == 0,
        $"Xóa sạch Unity cache có chứa package.json & Extensions (deleted={unityRes.FilesDeleted}, skipped={unityRes.FilesSkipped})");
    Assert(unityRes.ItemResults.Count == 1 && unityRes.ItemResults[0].Outcome == CleanItemOutcome.FullyCleaned,
        "Báo cáo CleanItemResult hiển thị rõ trạng thái FullyCleaned cho Unity cache");
}
finally
{
    try { if (Directory.Exists(fakeUnityCachePkg)) Directory.Delete(fakeUnityCachePkg, true); } catch { }
}

// Cho phép các mục hợp lệ
string sandboxDir = Path.Combine(tempRoot, $"ManagerPC_UnitTest_{Guid.NewGuid():N}");
Directory.CreateDirectory(sandboxDir);
try
{
    string validTempFile = Path.Combine(sandboxDir, "sample.tmp");
    File.WriteAllBytes(validTempFile, new byte[4096]);
    Assert(SafetyGuard.ValidateQuickCleanTarget(validTempFile, new[] { tempRoot }, out var r1),
        "QuickClean cho phép tệp tạm hợp lệ trong %TEMP%", r1);

    string lockedFile = Path.Combine(sandboxDir, "locked.tmp");
    File.WriteAllBytes(lockedFile, new byte[2048]);
    string nestedDir = Path.Combine(sandboxDir, "sub");
    Directory.CreateDirectory(nestedDir);
    File.WriteAllBytes(Path.Combine(nestedDir, "nested.tmp"), new byte[8192]);

    Console.WriteLine();
    Console.WriteLine("=== 2. KIỂM THỬ QUICKCLEANSERVICE TRÊN SANDBOX CÔ LẬP ===");

    var svc = new QuickCleanService();
    var sandboxTarget = new CleanTargetItem
    {
        Id = "sandbox-temp",
        Name = "Sandbox Temp Test",
        Group = CleanGroup.TempFile,
        ExecutionKind = CleanupExecutionKind.DirectoryContents,
        TargetPaths = new List<string> { sandboxDir }
    };

    await svc.ScanTargetsAsync(new[] { sandboxTarget }, null, CancellationToken.None);
    Assert(sandboxTarget.FileCount == 3 && sandboxTarget.TotalBytes == 4096 + 2048 + 8192,
        $"Quét sandbox chính xác (3 tệp, 14336 B)", $"Actual: {sandboxTarget.FileCount} files, {sandboxTarget.TotalBytes} B");

    // Khóa 1 tệp để kiểm chứng cơ chế bỏ qua an toàn không crash
    using (var fs = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var summary = await svc.ExecuteCleanAsync(new[] { sandboxTarget }, "Sandbox Test", null, CancellationToken.None);
        Assert(summary.FilesDeleted == 2, $"Xóa đúng 2 tệp không bị khóa (deleted={summary.FilesDeleted})");
        Assert(summary.FilesSkipped == 1, $"Bỏ qua an toàn 1 tệp đang bị khóa (skipped={summary.FilesSkipped})");
        Assert(summary.BytesFreed == 4096 + 8192, $"Tính đúng dung lượng giải phóng ({summary.BytesFreed} B)");
        Assert(!Directory.Exists(nestedDir), "Tự dọn sạch thư mục con rỗng sau khi xóa tệp");
        Assert(File.Exists(lockedFile), "Tệp đang khóa vẫn an toàn, không gây lỗi");
    }
}
finally
{
    try { Directory.Delete(sandboxDir, true); } catch { }
}

Console.WriteLine();
Console.WriteLine("=== 3. KIỂM THỬ QUÉT CHỈ-ĐỌC THỰC TẾ TRÊN MÁY HIỆN TẠI ===");
var sw = Stopwatch.StartNew();
var quickSvc = new QuickCleanService();
var targets = quickSvc.CreateDefaultTargets();
await quickSvc.ScanTargetsAsync(targets, null, CancellationToken.None);

var analyzer = new UnusedFilesAnalyzer();
var unused = await analyzer.AnalyzeAsync(30, null, CancellationToken.None);
sw.Stop();

Console.WriteLine($"Thời gian quét toàn hệ thống: {sw.ElapsedMilliseconds} ms");
Console.WriteLine($"Dọn nhanh tìm thấy: {FormatHelper.FormatBytes(targets.Sum(t => t.TotalBytes))} ({targets.Sum(t => t.FileCount):N0} tệp)");
foreach (var t in targets.Where(x => x.TotalBytes > 0 || x.IsCommandBased))
{
    Console.WriteLine($"  - [{t.GroupLabel}] {t.Name}: {t.SizeDisplay} ({t.FileCountDisplay}) | Preview={t.PreviewFiles.Count}");
}

Console.WriteLine($"File lâu không dùng / Cache tìm thấy: {unused.Count} mục ({FormatHelper.FormatBytes(unused.Sum(u => u.SizeBytes))})");
foreach (var u in unused.Take(10))
{
    Console.WriteLine($"  - [{u.CategoryLabel}] {u.Name}: {u.SizeDisplay} | Selected={u.IsSelected}");
}

Assert(sw.Elapsed.TotalSeconds < 15, $"Tốc độ quét nhanh (<15s, thực tế {sw.ElapsedMilliseconds} ms)");
Assert(unused.All(u => !u.IsSelected), "Mọi file lâu không dùng đều MẶC ĐỊNH BỎ CHỌN để người dùng tự quyết định");
Assert(unused.All(u => !string.IsNullOrWhiteSpace(u.PurposeExplanation) && !string.IsNullOrWhiteSpace(u.DeleteImpactExplanation)),
    "Mọi mục lâu không dùng đều có mô tả rõ công dụng & tác động khi xóa");
Assert(unused.All(u => !SafetyGuard.IsProtectedPersonalOrSavePath(u.FullPath)),
    "Không có mục nào trong danh sách Unused nằm trong Documents/Desktop/Save Game");

Console.WriteLine();
Console.WriteLine("=== 4. KIỂM THỬ RAMOPTIMIZERSERVICE (ĐỌC THÔNG SỐ & GIẢI PHÓNG RAM AN TOÀN) ===");
var ramSvc = new RamOptimizerService();
var ramSnap = ramSvc.GetSnapshot();
Console.WriteLine($"RAM hiện tại: {ramSnap.CompactSummaryText} ({ramSnap.PercentText}) | Cache={ramSnap.SystemCacheDisplay} | Processes={ramSnap.ProcessCount}");

Assert(ramSnap.TotalBytes > 0, $"Đọc được tổng dung lượng RAM vật lý ({ramSnap.TotalDisplay})");
Assert(ramSnap.AvailableBytes > 0 && ramSnap.AvailableBytes <= ramSnap.TotalBytes,
    $"Dung lượng RAM khả dụng hợp lệ ({ramSnap.AvailableDisplay})");
Assert(ramSnap.UsedPercent >= 0 && ramSnap.UsedPercent <= 100,
    $"Phần trăm RAM hợp lệ ({ramSnap.PercentText})");
Assert(ramSnap.ProcessCount > 0, $"Đọc được số lượng tiến trình hệ thống ({ramSnap.ProcessCount})");

Assert(RamOptimizerService.IsProtectedSystemProcess("System", 4), "Bảo vệ tiến trình System (PID 4)");
Assert(RamOptimizerService.IsProtectedSystemProcess("dwm"), "Bảo vệ Desktop Window Manager (dwm)");
Assert(RamOptimizerService.IsProtectedSystemProcess("audiodg"), "Bảo vệ Windows Audio (audiodg)");
Assert(RamOptimizerService.IsProtectedSystemProcess("lsass"), "Bảo vệ tiến trình bảo mật lsass");
Assert(!RamOptimizerService.IsProtectedSystemProcess("chrome", 12345), "Cho phép thu gọn RAM cho ứng dụng thường (chrome)");

var topProcs = ramSvc.GetTopMemoryProcesses(ramSnap.TotalBytes, maxGroups: 30);
Assert(topProcs.Count > 0, $"Đọc được danh sách nhóm ứng dụng dùng RAM ({topProcs.Count} nhóm)");
bool sortedDesc = true;
for (int i = 1; i < topProcs.Count; i++)
{
    if (topProcs[i].TotalWorkingSetBytes > topProcs[i - 1].TotalWorkingSetBytes)
    {
        sortedDesc = false;
        break;
    }
}
Assert(sortedDesc, "Danh sách ứng dụng tốn RAM được sắp xếp giảm dần chính xác");

// Kiểm thử chặn thu gọn tiến trình hệ thống nhạy cảm
var blockedSysTrim = await ramSvc.TrimProcessGroupAsync("dwm");
Assert(blockedSysTrim.ProcessesTrimmed == 0 && blockedSysTrim.Steps.Count == 1 && !blockedSysTrim.Steps[0].Succeeded,
    "Từ chối thu gọn tiến trình hệ thống nhạy cảm (dwm)");

// Kiểm thử giải phóng Working Set thực tế an toàn
var ramOptResult = await ramSvc.OptimizeAsync(new RamOptimizeOptions
{
    TrimProcessWorkingSets = true,
    PurgeLowPriorityStandbyList = true,
    CombineMemoryLists = true,
    TrimSystemFileCache = true,
    PurgeAllStandbyAndModified = false
});
Console.WriteLine($"Kết quả tối ưu RAM: {ramOptResult.SummaryHeadline}");
foreach (var step in ramOptResult.Steps)
{
    Console.WriteLine($"  {step.StatusIcon} {step.Name}: {step.Detail}");
}
Assert(ramOptResult.Before.TotalBytes > 0 && ramOptResult.After.TotalBytes == ramOptResult.Before.TotalBytes,
    "Báo cáo Before/After RAM hợp lệ và nhất quán");
Assert(ramOptResult.Steps.Count == 4, $"Thực thi đầy đủ 4 bước tối ưu RAM mặc định (actual={ramOptResult.Steps.Count})");
Assert(!string.IsNullOrWhiteSpace(ramOptResult.SummaryHeadline), "Tạo tiêu đề tóm tắt kết quả RAM hợp lệ");

Console.WriteLine();
Console.WriteLine("=== 5. KIỂM THỬ PROCESSCONTROLSERVICE (QUẢN LÝ TIẾN TRÌNH, TRÙNG LẶP & DỊCH VỤ TỰ BẬT LẠI) ===");
var procSvc = new ProcessControlService(ramSvc);

Assert(ProcessControlService.IsProtectedCoreProcess("System", 4), "Chặn can thiệp tiến trình lõi System");
Assert(ProcessControlService.IsProtectedCoreProcess("csrss"), "Chặn can thiệp csrss");
Assert(ProcessControlService.IsProtectedCoreProcess("lsass"), "Chặn can thiệp lsass");
Assert(ProcessControlService.IsProtectedCoreProcess("dwm"), "Chặn can thiệp dwm");
Assert(ProcessControlService.IsProtectedCoreProcess("svchost"), "Chặn tắt trực tiếp svchost (đã tách riêng dịch vụ)");
Assert(ProcessControlService.IsProtectedCoreProcess("ManagerPC"), "Chặn tự tắt chính ManagerPC");
Assert(!ProcessControlService.IsProtectedCoreProcess("Discord", 9999), "Cho phép quản lý ứng dụng thường (Discord)");

Assert(ProcessControlService.IsProtectedCoreService("RpcSs"), "Chặn tắt dịch vụ lõi RpcSs");
Assert(ProcessControlService.IsProtectedCoreService("WinDefend"), "Chặn tắt dịch vụ bảo mật WinDefend");
Assert(ProcessControlService.IsProtectedCoreService("Audiosrv"), "Chặn tắt dịch vụ âm thanh Audiosrv");
Assert(!ProcessControlService.IsProtectedCoreService("SysMain"), "Cho phép quản lý dịch vụ tùy chọn SysMain");
Assert(!ProcessControlService.IsProtectedCoreService("Spooler"), "Cho phép quản lý dịch vụ tùy chọn Spooler");

Assert(
    ProcessControlService.ExtractExecutablePathFromCommandLine("\"C:\\Program Files\\Test App\\app.exe\" --svc") == @"C:\Program Files\Test App\app.exe",
    "Tách chính xác đường dẫn .exe có dấu ngoặc kép từ cấu hình dịch vụ");
Assert(
    ProcessControlService.ExtractExecutablePathFromCommandLine(@"\SystemRoot\System32\spoolsv.exe").EndsWith(@"System32\spoolsv.exe", StringComparison.OrdinalIgnoreCase),
    "Mở rộng chính xác tiền tố \\SystemRoot\\ trong cấu hình dịch vụ");

var procSw = Stopwatch.StartNew();
var controlItems = await procSvc.ScanAllAsync();
procSw.Stop();

int procGroupCount = controlItems.Count(i => i.Kind == ControlItemKind.ProcessGroup);
int serviceCount = controlItems.Count(i => i.Kind == ControlItemKind.WindowsService);
int dupGroupCount = controlItems.Count(i => i.IsDuplicateGroup);
Console.WriteLine($"Quét Tiến trình & Dịch vụ trong {procSw.ElapsedMilliseconds} ms: {procGroupCount} nhóm tiến trình ({dupGroupCount} nhóm trùng lặp) + {serviceCount} dịch vụ nền.");

Assert(procSw.Elapsed.TotalSeconds < 10, $"Tốc độ quét tiến trình & dịch vụ nhanh (<10s, thực tế {procSw.ElapsedMilliseconds} ms)");
Assert(procGroupCount > 0, $"Liệt kê được nhóm tiến trình đang chạy ({procGroupCount})");
Assert(serviceCount > 0, $"Liệt kê được dịch vụ nền hay tự bật lại ({serviceCount})");
Assert(controlItems.All(i =>
        !string.IsNullOrWhiteSpace(i.AppDisplayName) &&
        !string.IsNullOrWhiteSpace(i.PurposeExplanation) &&
        !string.IsNullOrWhiteSpace(i.AutoRestartExplanation) &&
        !string.IsNullOrWhiteSpace(i.ActionImpactExplanation)),
    "Mọi tiến trình & dịch vụ đều có đầy đủ giải thích công dụng, lý do tự bật lại & tác động");
Assert(controlItems.Where(i => i.IsProtectedCore).All(i => !i.CanControl),
    "Mọi tiến trình hệ thống lõi đều bị khóa CanControl=false");

// Chặn thao tác trên tiến trình/dịch vụ hệ thống lõi
var coreDummyProc = new ProcessControlItem { Kind = ControlItemKind.ProcessGroup, AppDisplayName = "DWM", ProcessName = "dwm", IsProtectedCore = true };
var coreDummySvc = new ProcessControlItem { Kind = ControlItemKind.WindowsService, AppDisplayName = "WinDefend", ServiceName = "WinDefend", IsProtectedCore = true };
Assert(!(await procSvc.SuspendProcessGroupAsync(coreDummyProc)).Succeeded, "Từ chối Tạm dừng tiến trình lõi (dwm)");
Assert(!(await procSvc.StopProcessGroupAsync(coreDummyProc)).Succeeded, "Từ chối Tắt tiến trình lõi (dwm)");
Assert(!(await procSvc.StopAndSetServiceOnDemandAsync(coreDummySvc)).Succeeded, "Từ chối Tắt dịch vụ bảo mật lõi (WinDefend)");

// Kiểm thử vòng đời thật (Eco -> Suspend -> Resume -> Stop) trên tiến trình cô lập ẩn vô hại
if (Process.GetProcessesByName("ping").Length == 0)
{
    Process? testProc = null;
    try
    {
        testProc = Process.Start(new ProcessStartInfo
        {
            FileName = "ping.exe",
            Arguments = "127.0.0.1 -n 30",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        });

        Thread.Sleep(250);
        Assert(testProc != null && !testProc.HasExited, "Khởi tạo tiến trình thử nghiệm cô lập (ping.exe)");

        var testItem = new ProcessControlItem
        {
            Id = "proc:PING",
            Kind = ControlItemKind.ProcessGroup,
            AppDisplayName = "Ping Test Sandbox",
            ProcessName = testProc!.ProcessName,
            ProcessIds = new List<int> { testProc.Id }
        };

        var ecoRes = await procSvc.SetEcoSleepModeAsync(testItem, enableEco: true);
        Assert(ecoRes.Succeeded && ecoRes.AffectedCount == 1, $"Chuyển chế độ Ngủ chờ Eco thành công ({ecoRes.Message})");

        var suspendRes = await procSvc.SuspendProcessGroupAsync(testItem);
        Assert(suspendRes.Succeeded && procSvc.GetSuspendedGroupCount() == 1, $"Tạm dừng (Suspend) thành công và theo dõi trạng thái ({suspendRes.Message})");

        var resumeRes = await procSvc.ResumeProcessGroupAsync(testItem.ProcessName, testItem.AppDisplayName);
        Assert(resumeRes.Succeeded && procSvc.GetSuspendedGroupCount() == 0, $"Đánh thức (Resume) thành công ({resumeRes.Message})");

        var stopRes = await procSvc.StopProcessGroupAsync(testItem);
        Assert(stopRes.Succeeded && testProc.HasExited, $"Tắt tiến trình thử nghiệm thành công ({stopRes.Message})");
    }
    finally
    {
        try { if (testProc != null && !testProc.HasExited) testProc.Kill(); } catch { }
        testProc?.Dispose();
    }
}

Console.WriteLine();
Console.WriteLine("=== 6. KIỂM THỬ KHỞI TẠO GIAO DIỆN WPF & XAML RESOURCES ===");
Exception? uiError = null;
string? mainTitle = null;
var staThread = new Thread(() =>
{
    try
    {
        var app = new ManagerPC.App();
        app.InitializeComponent();
        var win = new ManagerPC.MainWindow();
        mainTitle = win.Title;

        var previewDlg = new ManagerPC.Views.FilePreviewDialog(
            "Test Preview", "Subtitle", new List<FileEntryInfo>(), false, 0);
        var confirmDlg = new ManagerPC.Views.ConfirmDeleteDialog(
            "Test Confirm", "Summary", new List<ManagerPC.Views.ConfirmItemView>(), true, true);
        var resultDlg = new ManagerPC.Views.CleanResultDialog(
            new CleanResultSummary { OperationName = "Test" }, true);

        previewDlg.Close();
        confirmDlg.Close();
        resultDlg.Close();
        win.Close();
    }
    catch (Exception ex)
    {
        uiError = ex;
    }
});
staThread.SetApartmentState(ApartmentState.STA);
staThread.Start();
staThread.Join();

Assert(uiError == null, "Khởi tạo App.xaml, MainWindow, FilePreviewDialog & ConfirmDeleteDialog không có lỗi XAML", uiError?.ToString());
Assert(!string.IsNullOrWhiteSpace(mainTitle) && mainTitle.Contains("ManagerPC"), $"Tiêu đề cửa sổ chính hợp lệ: {mainTitle}");

Console.WriteLine();
Console.WriteLine($"=== KẾT QUẢ: {passed} PASS / {failed} FAIL ===");
return failed == 0 ? 0 : 1;
