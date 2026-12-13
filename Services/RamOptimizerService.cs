using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagerPC.Models;

namespace ManagerPC.Services;

/// <summary>
/// Dịch vụ theo dõi và giải phóng RAM an toàn sử dụng trực tiếp Win32 Native API:
/// - GlobalMemoryStatusEx &amp; GetPerformanceInfo: đọc chính xác dung lượng RAM thực, Available, Standby/Cache, Commit.
/// - SetProcessWorkingSetSizeEx / EmptyWorkingSet: thu gọn Working Set tiến trình người dùng mà KHÔNG đóng ứng dụng hay mất dữ liệu.
/// - NtSetSystemInformation &amp; SetSystemFileCacheSize (khi có Admin): dọn Standby List, Modified List, System File Cache và gộp trang RAM trùng lặp.
/// </summary>
public sealed class RamOptimizerService
{
    #region Win32 Native Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_COMBINE_INFORMATION_EX
    {
        public IntPtr Handle;
        public UIntPtr PagesCombined;
        public uint Flags;
    }

    private enum SYSTEM_MEMORY_LIST_COMMAND
    {
        MemoryEmptyWorkingSets = 2,
        MemoryFlushModifiedList = 3,
        MemoryPurgeStandbyList = 4,
        MemoryPurgeLowPriorityStandbyList = 5
    }

    private const int SystemMemoryListInformation = 80;
    private const int SystemCombinePhysicalMemoryInformation = 130;

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint Flags);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemFileCacheSize(
        IntPtr MinimumFileCacheSize,
        IntPtr MaximumFileCacheSize,
        uint Flags);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int SystemInformationClass,
        IntPtr SystemInformation,
        int SystemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        IntPtr PreviousState,
        IntPtr ReturnLength);

    #endregion

    // Danh sách tiến trình hệ thống nhạy cảm tuyệt đối bỏ qua khi thu gọn Working Set
    // (tránh nháy màn hình ở dwm, rè âm thanh ở audiodg, hoặc đụng vào kernel/bảo mật)
    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle",
        "System",
        "Registry",
        "Secure System",
        "Memory Compression",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "lsaiso",
        "winlogon",
        "fontdrvhost",
        "dwm",
        "audiodg",
        "MsMpEng",
        "NisSrv",
        "SecurityHealthService",
        "SgrmBroker",
        "vmmem",
        "vmmemWSL"
    };

    // Tên hiển thị thân thiện cho các ứng dụng phổ biến (tránh đọc disk I/O mỗi 2 giây)
    private static readonly Dictionary<string, string> FriendlyAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave Browser",
        ["opera"] = "Opera Browser",
        ["coccoc"] = "Cốc Cốc",
        ["Code"] = "Visual Studio Code",
        ["devenv"] = "Visual Studio",
        ["Discord"] = "Discord",
        ["Zalo"] = "Zalo",
        ["Telegram"] = "Telegram",
        ["Teams"] = "Microsoft Teams",
        ["ms-teams"] = "Microsoft Teams",
        ["slack"] = "Slack",
        ["Spotify"] = "Spotify",
        ["explorer"] = "Windows Explorer",
        ["SearchHost"] = "Windows Search",
        ["StartMenuExperienceHost"] = "Windows Start Menu",
        ["Steam"] = "Steam",
        ["steamwebhelper"] = "Steam WebHelper",
        ["Unity"] = "Unity Editor",
        ["UnrealEditor"] = "Unreal Editor",
        ["WINWORD"] = "Microsoft Word",
        ["EXCEL"] = "Microsoft Excel",
        ["POWERPNT"] = "Microsoft PowerPoint",
        ["OUTLOOK"] = "Microsoft Outlook",
        ["Photoshop"] = "Adobe Photoshop",
        ["obs64"] = "OBS Studio",
        ["node"] = "Node.js",
        ["dotnet"] = ".NET Runtime",
        ["java"] = "Java Runtime",
        ["python"] = "Python",
        ["svchost"] = "Windows Service Host",
        ["ManagerPC"] = "ManagerPC"
    };

    public static bool IsProtectedSystemProcess(string processName, int processId = -1)
    {
        if (processId == 0 || processId == 4) return true;
        if (string.IsNullOrWhiteSpace(processName)) return true;
        return ProtectedSystemProcesses.Contains(processName.Trim());
    }

    public RamSnapshot GetSnapshot()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        bool hasMem = GlobalMemoryStatusEx(ref mem);

        var perf = new PERFORMANCE_INFORMATION();
        uint perfSize = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>();
        bool hasPerf = GetPerformanceInfo(out perf, perfSize);

        long pageSize = hasPerf && perf.PageSize != UIntPtr.Zero
            ? (long)perf.PageSize.ToUInt64()
            : Environment.SystemPageSize;

        long totalPhys = hasMem
            ? (long)Math.Min(mem.ullTotalPhys, (ulong)long.MaxValue)
            : hasPerf ? SafeMultiply((long)perf.PhysicalTotal.ToUInt64(), pageSize) : 0;

        long availPhys = hasMem
            ? (long)Math.Min(mem.ullAvailPhys, (ulong)long.MaxValue)
            : hasPerf ? SafeMultiply((long)perf.PhysicalAvailable.ToUInt64(), pageSize) : 0;

        long commitTotal = hasPerf
            ? SafeMultiply((long)perf.CommitTotal.ToUInt64(), pageSize)
            : hasMem ? (long)Math.Min(mem.ullTotalPageFile - Math.Min(mem.ullTotalPageFile, mem.ullAvailPageFile), (ulong)long.MaxValue) : 0;

        long commitLimit = hasPerf
            ? SafeMultiply((long)perf.CommitLimit.ToUInt64(), pageSize)
            : hasMem ? (long)Math.Min(mem.ullTotalPageFile, (ulong)long.MaxValue) : 0;

        long systemCache = hasPerf ? SafeMultiply((long)perf.SystemCache.ToUInt64(), pageSize) : 0;
        long kernelPaged = hasPerf ? SafeMultiply((long)perf.KernelPaged.ToUInt64(), pageSize) : 0;
        long kernelNonPaged = hasPerf ? SafeMultiply((long)perf.KernelNonpaged.ToUInt64(), pageSize) : 0;

        return new RamSnapshot
        {
            CapturedAt = DateTime.Now,
            TotalBytes = Math.Max(0, totalPhys),
            AvailableBytes = Math.Clamp(availPhys, 0, Math.Max(0, totalPhys)),
            MemoryLoadPercent = hasMem ? (int)Math.Clamp(mem.dwMemoryLoad, 0u, 100u) : 0,
            CommitTotalBytes = Math.Max(0, commitTotal),
            CommitLimitBytes = Math.Max(0, commitLimit),
            SystemCacheBytes = Math.Max(0, systemCache),
            KernelPagedBytes = Math.Max(0, kernelPaged),
            KernelNonPagedBytes = Math.Max(0, kernelNonPaged),
            PageSizeBytes = pageSize > 0 ? pageSize : 4096,
            ProcessCount = hasPerf ? perf.ProcessCount : 0,
            ThreadCount = hasPerf ? perf.ThreadCount : 0,
            HandleCount = hasPerf ? perf.HandleCount : 0
        };
    }

    /// <summary>
    /// Gom nhóm các tiến trình đang chạy theo tên ứng dụng và sắp xếp theo lượng RAM đang chiếm giảm dần.
    /// </summary>
    public List<ProcessMemoryGroupItem> GetTopMemoryProcesses(long totalPhysicalBytes, int maxGroups = 80)
    {
        int currentPid = Environment.ProcessId;
        var grouped = new Dictionary<string, (List<int> Pids, long WorkingSet, long PrivateMem, bool IsProtected, bool IsCurrent)>(
            StringComparer.OrdinalIgnoreCase);

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return new List<ProcessMemoryGroupItem>();
        }

        foreach (var proc in processes)
        {
            try
            {
                int pid = proc.Id;
                string name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name)) continue;

                long ws = Math.Max(0, proc.WorkingSet64);
                long priv = Math.Max(0, proc.PrivateMemorySize64);
                bool isProtected = IsProtectedSystemProcess(name, pid);
                bool isCurrent = pid == currentPid;

                if (grouped.TryGetValue(name, out var agg))
                {
                    agg.Pids.Add(pid);
                    grouped[name] = (
                        agg.Pids,
                        agg.WorkingSet + ws,
                        agg.PrivateMem + priv,
                        agg.IsProtected || isProtected,
                        agg.IsCurrent || isCurrent);
                }
                else
                {
                    grouped[name] = (new List<int> { pid }, ws, priv, isProtected, isCurrent);
                }
            }
            catch
            {
                // Tiến trình có thể vừa thoát hoặc bị hệ thống bảo vệ
            }
            finally
            {
                proc.Dispose();
            }
        }

        var items = new List<ProcessMemoryGroupItem>(grouped.Count);
        foreach (var (name, agg) in grouped)
        {
            if (agg.WorkingSet <= 0) continue;

            string display = FriendlyAppNames.TryGetValue(name, out var friendly) &&
                             !string.Equals(friendly, name, StringComparison.OrdinalIgnoreCase)
                ? $"{friendly} ({name})"
                : name;

            double share = totalPhysicalBytes > 0
                ? Math.Round((double)agg.WorkingSet / totalPhysicalBytes * 100.0, 1)
                : 0;

            items.Add(new ProcessMemoryGroupItem
            {
                ProcessName = name,
                DisplayName = display,
                ProcessIds = agg.Pids,
                TotalWorkingSetBytes = agg.WorkingSet,
                TotalPrivateBytes = agg.PrivateMem,
                RamSharePercent = share,
                IsProtectedSystem = agg.IsProtected,
                IsCurrentApp = agg.IsCurrent
            });
        }

        return items
            .OrderByDescending(i => i.TotalWorkingSetBytes)
            .Take(maxGroups)
            .ToList();
    }

    /// <summary>
    /// Thực hiện giải phóng RAM an toàn theo các tùy chọn người dùng chọn.
    /// </summary>
    public Task<RamOptimizeResult> OptimizeAsync(
        RamOptimizeOptions options,
        bool isAutoTriggered = false,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var before = GetSnapshot();
            bool isAdmin = ShellHelper.IsRunningAsAdministrator();
            var steps = new List<RamOptimizeStepResult>();

            int trimmedCount = 0;
            int skippedCount = 0;
            long workingSetSavedBytes = 0;
            long combinedBytes = 0;
            bool anyNeededAdmin = false;

            if (isAdmin)
            {
                // Cấp quyền token cần thiết (không báo lỗi nếu bị policy giới hạn)
                TryEnablePrivilege("SeDebugPrivilege");
                TryEnablePrivilege("SeProfileSingleProcessPrivilege");
                TryEnablePrivilege("SeIncreaseQuotaPrivilege");
            }

            // 1. Thu gọn Working Set tiến trình người dùng
            if (options.TrimProcessWorkingSets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statusProgress?.Report("Đang thu gọn Working Set các tiến trình đang mở...");
                var (trimmed, skipped, saved) = TrimAllSafeProcesses(cancellationToken);
                trimmedCount += trimmed;
                skippedCount += skipped;
                workingSetSavedBytes += saved;

                // Thu gọn chính bộ nhớ quản lý .NET của ManagerPC
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);

                steps.Add(new RamOptimizeStepResult
                {
                    Name = "Thu gọn Working Set tiến trình",
                    Succeeded = trimmed > 0,
                    Detail = trimmed > 0
                        ? $"Đã thu gọn {trimmed:N0} tiến trình (giảm ~{FormatHelper.FormatBytes(saved)} Working Set, bỏ qua {skipped:N0} tiến trình hệ thống/hạn chế)."
                        : $"Không thu gọn được tiến trình nào (bỏ qua {skipped:N0} tiến trình hệ thống/hạn chế)."
                });
            }

            // 2. Gộp trang RAM trùng lặp (Memory Combining - Windows 10/11)
            if (options.CombineMemoryLists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statusProgress?.Report("Đang gộp các trang bộ nhớ trùng lặp (Memory Combining)...");
                if (!isAdmin)
                {
                    anyNeededAdmin = true;
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Gộp trang RAM trùng lặp (Memory Combining)",
                        Succeeded = false,
                        RequiresAdminAndMissing = true,
                        Detail = "Cần quyền Quản trị viên (Admin) để gọi API hợp nhất trang bộ nhớ Windows."
                    });
                }
                else
                {
                    var (ok, pagesCombined, statusHex) = TryCombineMemoryLists();
                    long bytes = SafeMultiply(pagesCombined, before.PageSizeBytes);
                    combinedBytes += bytes;
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Gộp trang RAM trùng lặp (Memory Combining)",
                        Succeeded = ok,
                        Detail = ok
                            ? (bytes > 0
                                ? $"Đã hợp nhất {pagesCombined:N0} trang trùng lặp (~{FormatHelper.FormatBytes(bytes)})."
                                : "Đã quét hợp nhất bộ nhớ (không có thêm trang trùng lặp cần gộp).")
                            : $"Windows không áp dụng bước này (mã trạng thái {statusHex})."
                    });
                }
            }

            // 3. Thu gọn System File Cache
            if (options.TrimSystemFileCache)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statusProgress?.Report("Đang thu gọn System File Cache...");
                if (!isAdmin)
                {
                    anyNeededAdmin = true;
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Thu gọn System File Cache",
                        Succeeded = false,
                        RequiresAdminAndMissing = true,
                        Detail = "Cần quyền Quản trị viên (Admin) để thu gọn bộ nhớ đệm tệp tin hệ thống."
                    });
                }
                else
                {
                    bool ok = TryTrimSystemFileCache(out int errCode);
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Thu gọn System File Cache",
                        Succeeded = ok,
                        Detail = ok
                            ? "Đã giải phóng phần bộ nhớ đệm tệp hệ thống dư thừa."
                            : $"Không thể điều chỉnh System File Cache (mã Win32: {errCode})."
                    });
                }
            }

            // 4. Dọn Standby List (ưu tiên thấp hoặc xả sâu toàn bộ + Modified List)
            if (options.PurgeAllStandbyAndModified)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statusProgress?.Report("Đang xả sâu Modified List & toàn bộ Standby List...");
                if (!isAdmin)
                {
                    anyNeededAdmin = true;
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Xả sâu Modified & Standby List",
                        Succeeded = false,
                        RequiresAdminAndMissing = true,
                        Detail = "Cần quyền Quản trị viên (Admin) để xả danh sách trang chờ hệ thống."
                    });
                }
                else
                {
                    bool flushOk = TryExecuteMemoryListCommand(SYSTEM_MEMORY_LIST_COMMAND.MemoryFlushModifiedList, out string flushStatus);
                    bool purgeOk = TryExecuteMemoryListCommand(SYSTEM_MEMORY_LIST_COMMAND.MemoryPurgeStandbyList, out string purgeStatus);

                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Xả sâu Modified & Standby List",
                        Succeeded = flushOk || purgeOk,
                        Detail = (flushOk && purgeOk)
                            ? "Đã ghi sạch Modified Page List và xả toàn bộ Standby List."
                            : $"FlushModified={flushStatus}, PurgeStandby={purgeStatus}."
                    });
                }
            }
            else if (options.PurgeLowPriorityStandbyList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statusProgress?.Report("Đang dọn Standby List ưu tiên thấp...");
                if (!isAdmin)
                {
                    anyNeededAdmin = true;
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Dọn Standby List ưu tiên thấp",
                        Succeeded = false,
                        RequiresAdminAndMissing = true,
                        Detail = "Cần quyền Quản trị viên (Admin) để dọn bộ đệm chờ ưu tiên thấp."
                    });
                }
                else
                {
                    bool ok = TryExecuteMemoryListCommand(SYSTEM_MEMORY_LIST_COMMAND.MemoryPurgeLowPriorityStandbyList, out string statusHex);
                    steps.Add(new RamOptimizeStepResult
                    {
                        Name = "Dọn Standby List ưu tiên thấp",
                        Succeeded = ok,
                        Detail = ok
                            ? "Đã dọn bộ nhớ đệm chờ ít dùng, vẫn giữ nguyên cache ứng dụng đang mở."
                            : $"Windows từ chối lệnh dọn Standby List (mã trạng thái {statusHex})."
                    });
                }
            }

            // Chờ ngắn để bộ đếm Windows Memory Manager ổn định trước khi đo lại
            if (!cancellationToken.IsCancellationRequested)
                Thread.Sleep(180);

            var after = GetSnapshot();
            long freedPhys = Math.Max(0, after.AvailableBytes - before.AvailableBytes);
            long cacheReduced = Math.Max(0, before.SystemCacheBytes - after.SystemCacheBytes);

            var result = new RamOptimizeResult
            {
                Timestamp = DateTime.Now,
                Before = before,
                After = after,
                FreedPhysicalBytes = freedPhys,
                ProcessWorkingSetSavedBytes = workingSetSavedBytes,
                CacheReducedBytes = cacheReduced,
                CombinedMemoryBytes = combinedBytes,
                ProcessesTrimmed = trimmedCount,
                ProcessesSkipped = skippedCount,
                IsAutoTriggered = isAutoTriggered,
                AnyStepNeededAdmin = anyNeededAdmin
            };
            result.Steps.AddRange(steps);
            return result;
        }, cancellationToken);
    }

    /// <summary>
    /// Thu gọn Working Set cho riêng một nhóm ứng dụng/tiến trình do người dùng bấm chọn (KHÔNG đóng ứng dụng).
    /// </summary>
    public Task<RamOptimizeResult> TrimProcessGroupAsync(
        string processName,
        IReadOnlyCollection<int>? knownPids = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var before = GetSnapshot();
            if (IsProtectedSystemProcess(processName))
            {
                var blocked = new RamOptimizeResult
                {
                    Before = before,
                    After = before,
                    TargetProcessName = processName
                };
                blocked.Steps.Add(new RamOptimizeStepResult
                {
                    Name = $"Bảo vệ tiến trình hệ thống ({processName})",
                    Succeeded = false,
                    Detail = "Tiến trình hệ thống lõi được bảo vệ, không thu gọn để đảm bảo ổn định Windows."
                });
                return blocked;
            }

            if (ShellHelper.IsRunningAsAdministrator())
                TryEnablePrivilege("SeDebugPrivilege");

            int trimmed = 0;
            int skipped = 0;
            long savedBytes = 0;

            Process[] targets;
            try
            {
                targets = Process.GetProcessesByName(processName);
            }
            catch
            {
                targets = Array.Empty<Process>();
            }

            foreach (var proc in targets)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsProtectedSystemProcess(proc.ProcessName, proc.Id))
                    {
                        skipped++;
                        continue;
                    }

                    long wsBefore = SafeGetWorkingSet(proc);
                    if (TryTrimSingleProcess(proc.Id))
                    {
                        trimmed++;
                        proc.Refresh();
                        long wsAfter = SafeGetWorkingSet(proc);
                        if (wsBefore > wsAfter)
                            savedBytes += (wsBefore - wsAfter);
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch
                {
                    skipped++;
                }
                finally
                {
                    proc.Dispose();
                }
            }

            if (!cancellationToken.IsCancellationRequested)
                Thread.Sleep(150);

            var after = GetSnapshot();
            var result = new RamOptimizeResult
            {
                Timestamp = DateTime.Now,
                Before = before,
                After = after,
                FreedPhysicalBytes = Math.Max(0, after.AvailableBytes - before.AvailableBytes),
                ProcessWorkingSetSavedBytes = savedBytes,
                ProcessesTrimmed = trimmed,
                ProcessesSkipped = skipped,
                TargetProcessName = processName,
                AnyStepNeededAdmin = trimmed == 0 && skipped > 0 && !ShellHelper.IsRunningAsAdministrator()
            };

            result.Steps.Add(new RamOptimizeStepResult
            {
                Name = $"Thu gọn Working Set: {processName}",
                Succeeded = trimmed > 0,
                RequiresAdminAndMissing = trimmed == 0 && skipped > 0 && !ShellHelper.IsRunningAsAdministrator(),
                Detail = trimmed > 0
                    ? $"Đã thu gọn {trimmed:N0} tiến trình của {processName} (giảm ~{FormatHelper.FormatBytes(savedBytes)} Working Set)."
                    : "Không đủ quyền truy cập tiến trình này (thử chạy với quyền Admin)."
            });

            return result;
        }, cancellationToken);
    }

    private (int Trimmed, int Skipped, long SavedWorkingSetBytes) TrimAllSafeProcesses(CancellationToken cancellationToken)
    {
        int trimmed = 0;
        int skipped = 0;
        long savedBytes = 0;
        int currentPid = Environment.ProcessId;

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return (0, 0, 0);
        }

        foreach (var proc in processes)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                int pid = proc.Id;
                string name = proc.ProcessName;

                if (pid == currentPid || IsProtectedSystemProcess(name, pid))
                {
                    skipped++;
                    continue;
                }

                long wsBefore = SafeGetWorkingSet(proc);
                if (TryTrimSingleProcess(pid))
                {
                    trimmed++;
                    try
                    {
                        proc.Refresh();
                        long wsAfter = SafeGetWorkingSet(proc);
                        if (wsBefore > wsAfter)
                            savedBytes += (wsBefore - wsAfter);
                    }
                    catch { }
                }
                else
                {
                    skipped++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                skipped++;
            }
            finally
            {
                proc.Dispose();
            }
        }

        // Cuối cùng thu gọn nhẹ chính tiến trình ManagerPC
        TryTrimSingleProcess(currentPid);
        return (trimmed, skipped, savedBytes);
    }

    private static bool TryTrimSingleProcess(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, pid);
        if (handle == IntPtr.Zero)
        {
            handle = OpenProcess(PROCESS_SET_QUOTA, false, pid);
        }
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            if (EmptyWorkingSet(handle))
                return true;

            return SetProcessWorkingSetSizeEx(handle, new IntPtr(-1), new IntPtr(-1), 0);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool TryTrimSystemFileCache(out int win32Error)
    {
        win32Error = 0;
        if (SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0))
            return true;

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static bool TryExecuteMemoryListCommand(SYSTEM_MEMORY_LIST_COMMAND command, out string statusHex)
    {
        int cmdValue = (int)command;
        IntPtr ptr = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(ptr, cmdValue);
            int status = NtSetSystemInformation(SystemMemoryListInformation, ptr, sizeof(int));
            statusHex = $"0x{status:X8}";
            return status == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static (bool Succeeded, long PagesCombined, string StatusHex) TryCombineMemoryLists()
    {
        int size = Marshal.SizeOf<MEMORY_COMBINE_INFORMATION_EX>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            var info = new MEMORY_COMBINE_INFORMATION_EX();
            Marshal.StructureToPtr(info, ptr, false);
            int status = NtSetSystemInformation(SystemCombinePhysicalMemoryInformation, ptr, size);
            string statusHex = $"0x{status:X8}";
            if (status == 0)
            {
                var updated = Marshal.PtrToStructure<MEMORY_COMBINE_INFORMATION_EX>(ptr);
                long pages = (long)Math.Min(updated.PagesCombined.ToUInt64(), (ulong)long.MaxValue);
                return (true, Math.Max(0, pages), statusHex);
            }
            return (false, 0, statusHex);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryEnablePrivilege(string privilegeName)
    {
        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            using var current = Process.GetCurrentProcess();
            if (!OpenProcessToken(current.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out tokenHandle))
                return false;

            if (!LookupPrivilegeValue(null, privilegeName, out var luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES
                {
                    Luid = luid,
                    Attributes = SE_PRIVILEGE_ENABLED
                }
            };

            bool ok = AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            return ok && Marshal.GetLastWin32Error() == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenHandle != IntPtr.Zero)
                CloseHandle(tokenHandle);
        }
    }

    private static long SafeGetWorkingSet(Process proc)
    {
        try { return Math.Max(0, proc.WorkingSet64); }
        catch { return 0; }
    }

    private static long SafeMultiply(long a, long b)
    {
        if (a <= 0 || b <= 0) return 0;
        try { return checked(a * b); }
        catch (OverflowException) { return long.MaxValue; }
    }
}
