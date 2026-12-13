using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using ManagerPC.Models;

namespace ManagerPC.Services;

public static class ShellHelper
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [Flags]
    private enum RecycleFlags : uint
    {
        SHERB_NOCONFIRMATION = 0x00000001,
        SHERB_NOPROGRESSUI = 0x00000002,
        SHERB_NOSOUND = 0x00000004
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;
    private const int ERROR_MORE_DATA = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, RecycleFlags dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string lpExistingFileName, string? lpNewFileName, uint dwFlags);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[] rgsFileNames,
        uint nApplications,
        [In] RM_UNIQUE_PROCESS[]? rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps,
        ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RelaunchAsAdministrator(out string? error)
    {
        error = null;
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                error = "Không xác định được đường dẫn ứng dụng để nâng quyền.";
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Bạn đã hủy hộp thoại cấp quyền Quản trị viên (UAC).";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static (long totalBytes, int itemCount) QueryRecycleBin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        int hr = SHQueryRecycleBin(null, ref info);
        if (hr == 0)
        {
            return (Math.Max(0, info.i64Size), (int)Math.Clamp(info.i64NumItems, 0, int.MaxValue));
        }
        return (0, 0);
    }

    /// <summary>
    /// Đọc các file metadata $I* trong Thùng rác của người dùng hiện tại để hiển thị tên file gốc trước khi dọn.
    /// </summary>
    public static List<FileEntryInfo> EnumerateRecycleBinPreview(int maxItems = 300)
    {
        var result = new List<FileEntryInfo>();
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(sid)) return result;

            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                string binPath = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (!Directory.Exists(binPath)) continue;

                foreach (var metaFile in Directory.EnumerateFiles(binPath, "$I*"))
                {
                    if (result.Count >= maxItems) break;
                    try
                    {
                        var entry = ParseRecycleMetadata(metaFile);
                        if (entry != null) result.Add(entry);
                    }
                    catch { }
                }
            }
        }
        catch { }
        return result.OrderByDescending(f => f.SizeBytes).ToList();
    }

    private static FileEntryInfo? ParseRecycleMetadata(string metaFilePath)
    {
        byte[] bytes = File.ReadAllBytes(metaFilePath);
        if (bytes.Length < 28) return null;

        long version = BitConverter.ToInt64(bytes, 0);
        long size = BitConverter.ToInt64(bytes, 8);
        long deletedFileTime = BitConverter.ToInt64(bytes, 16);
        DateTime deletedAt = DateTime.MinValue;
        try { deletedAt = DateTime.FromFileTime(deletedFileTime); } catch { }

        string originalPath;
        if (version == 2 && bytes.Length >= 28)
        {
            int charCount = BitConverter.ToInt32(bytes, 24);
            int byteLen = Math.Min(charCount * 2, bytes.Length - 28);
            originalPath = Encoding.Unicode.GetString(bytes, 28, Math.Max(0, byteLen)).TrimEnd('\0');
        }
        else
        {
            originalPath = Encoding.Unicode.GetString(bytes, 24, bytes.Length - 24).TrimEnd('\0');
        }

        if (string.IsNullOrWhiteSpace(originalPath))
            originalPath = metaFilePath;

        return new FileEntryInfo
        {
            Name = Path.GetFileName(originalPath),
            FullPath = originalPath,
            SizeBytes = Math.Max(0, size),
            LastModified = deletedAt,
            LastAccessed = deletedAt
        };
    }

    public static bool EmptyRecycleBin(out string? error)
    {
        error = null;
        int hr = SHEmptyRecycleBin(
            IntPtr.Zero,
            null,
            RecycleFlags.SHERB_NOCONFIRMATION | RecycleFlags.SHERB_NOPROGRESSUI | RecycleFlags.SHERB_NOSOUND);

        // 0 = thành công, -2147418113 (E_UNEXPECTED) đôi khi xảy ra khi thùng rác đã rỗng
        if (hr == 0 || unchecked((uint)hr) == 0x8000FFFF)
            return true;

        error = $"Mã lỗi Windows Shell: 0x{hr:X8}";
        return false;
    }

    /// <summary>
    /// Chuyển tệp hoặc thư mục vào Thùng rác Windows (có thể khôi phục nếu người dùng đổi ý).
    /// </summary>
    public static bool MoveToRecycleBin(string path, out string? error)
    {
        error = null;
        var op = new SHFILEOPSTRUCT
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            pTo = null,
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
        };
        int res = SHFileOperation(ref op);
        if (res == 0 && !op.fAnyOperationsAborted)
            return true;

        error = $"Không thể đưa vào Thùng rác (mã lỗi {res}).";
        return false;
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{parent}\"") { UseShellExecute = true });
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Dùng Windows Restart Manager API (rstrtmgr.dll) xác định đích danh ứng dụng/tiến trình nào đang giữ khóa tệp.
    /// </summary>
    public static List<string> GetLockingProcessNames(IEnumerable<string> filePaths, int maxFilesToInspect = 12)
    {
        var names = new List<string>();
        var files = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxFilesToInspect)
            .ToArray();

        if (files.Length == 0) return names;

        uint session = 0;
        bool sessionOpen = false;
        try
        {
            string key = Guid.NewGuid().ToString("N");
            if (RmStartSession(out session, 0, key) != 0)
                return names;
            sessionOpen = true;

            if (RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null) != 0)
                return names;

            uint pnProcInfoNeeded = 0;
            uint pnProcInfo = 0;
            uint rebootReasons = 0;
            int res = RmGetList(session, out pnProcInfoNeeded, ref pnProcInfo, null, ref rebootReasons);

            if (res == ERROR_MORE_DATA && pnProcInfoNeeded > 0)
            {
                pnProcInfo = pnProcInfoNeeded;
                var procInfos = new RM_PROCESS_INFO[pnProcInfo];
                res = RmGetList(session, out pnProcInfoNeeded, ref pnProcInfo, procInfos, ref rebootReasons);
                if (res == 0)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < pnProcInfo; i++)
                    {
                        string label = !string.IsNullOrWhiteSpace(procInfos[i].strAppName)
                            ? procInfos[i].strAppName.Trim()
                            : !string.IsNullOrWhiteSpace(procInfos[i].strServiceShortName)
                                ? procInfos[i].strServiceShortName.Trim()
                                : $"PID {procInfos[i].Process.dwProcessId}";

                        if (seen.Add(label))
                            names.Add(label);
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (sessionOpen)
                RmEndSession(session);
        }

        // Bổ sung nhận diện rõ file tải ngầm BITS (Windows BITS giữ khóa từ dịch vụ SYSTEM)
        if (files.Any(f => f.Contains("_BITS_", StringComparison.OrdinalIgnoreCase) ||
                           (Path.GetFileName(f).StartsWith("BIT", StringComparison.OrdinalIgnoreCase) &&
                            f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))))
        {
            if (!names.Any(n => n.Contains("BITS", StringComparison.OrdinalIgnoreCase)))
                names.Add("Windows BITS (tải ngầm Chrome/Edge/VS)");
        }

        return names;
    }

    /// <summary>
    /// Hẹn Windows tự động xóa các tệp rác đang bị khóa vào lần khởi động lại tiếp theo (MoveFileEx DELAY_UNTIL_REBOOT).
    /// Mọi đường dẫn đều được kiểm tra qua SafetyGuard trước khi đăng ký và yêu cầu quyền Admin.
    /// </summary>
    public static bool ScheduleFilesDeleteOnReboot(IEnumerable<string> paths, out int scheduledCount, out int skippedCount)
    {
        scheduledCount = 0;
        skippedCount = 0;

        if (!IsRunningAsAdministrator())
            return false;

        foreach (var rawPath in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string norm = SafetyGuard.NormalizePath(rawPath);
            if (string.IsNullOrEmpty(norm) ||
                !File.Exists(norm) ||
                SafetyGuard.IsReparsePoint(norm) ||
                SafetyGuard.IsProtectedSystemPath(norm) ||
                SafetyGuard.IsProtectedPersonalOrSavePath(norm) ||
                SafetyGuard.IsProtectedFileOrBrowserSecret(norm))
            {
                skippedCount++;
                continue;
            }

            if (MoveFileExW(norm, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                scheduledCount++;
            else
                skippedCount++;
        }

        return scheduledCount > 0;
    }

    public static DriveHealthInfo GetSystemDriveHealth()
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            var drive = new DriveInfo(sysRoot);
            if (drive.IsReady)
            {
                return new DriveHealthInfo
                {
                    DriveName = drive.Name,
                    Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Windows" : drive.VolumeLabel,
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace
                };
            }
        }
        catch { }

        return new DriveHealthInfo();
    }
}
