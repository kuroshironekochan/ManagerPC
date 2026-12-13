using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ManagerPC.Models;

namespace ManagerPC.Services;

/// <summary>
/// Dịch vụ quản lý, giải thích, tạm dừng (Suspend), gộp ngủ chờ (Eco Mode + Memory Combining),
/// và tắt các tiến trình chạy ngầm / dịch vụ Windows hay tự bật lại (chuyển sang chế độ Theo nhu cầu - Manual).
/// </summary>
public sealed class ProcessControlService
{
    #region Win32 Native Interop

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ENUM_SERVICE_STATUS_PROCESS
    {
        public IntPtr lpServiceName;
        public IntPtr lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QUERY_SERVICE_CONFIG
    {
        public uint dwServiceType;
        public uint dwStartType;
        public uint dwErrorControl;
        public IntPtr lpBinaryPathName;
        public IntPtr lpLoadOrderGroup;
        public uint dwTagId;
        public IntPtr lpDependencies;
        public IntPtr lpServiceStartName;
        public IntPtr lpDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DESCRIPTION
    {
        public IntPtr lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    private const uint SERVICE_QUERY_CONFIG = 0x0001;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;

    private const uint SERVICE_WIN32 = 0x00000030;
    private const uint SERVICE_STATE_ALL = 0x00000003;
    private const uint SC_ENUM_PROCESS_INFO = 0;
    private const uint SERVICE_CONFIG_DESCRIPTION = 1;

    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_RUNNING = 4;
    private const uint SERVICE_AUTO_START = 2;
    private const uint SERVICE_DEMAND_START = 3;
    private const uint SERVICE_DISABLED = 4;
    private const uint SERVICE_NO_CHANGE = 0xFFFFFFFF;
    private const uint SERVICE_CONTROL_STOP = 1;

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;
    private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        IntPtr hSCManager,
        uint InfoLevel,
        uint dwServiceType,
        uint dwServiceState,
        IntPtr lpServices,
        uint cbBufSize,
        out uint pcbBytesNeeded,
        out uint lpServicesReturned,
        ref uint lpResumeHandle,
        string? pszGroupName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfigW(
        IntPtr hService,
        IntPtr lpServiceConfig,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig2W(
        IntPtr hService,
        uint dwInfoLevel,
        IntPtr lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfigW(
        IntPtr hService,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string? lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword,
        string? lpDisplayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int ProcessInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
        uint ProcessInformationSize);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr ProcessHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr ProcessHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    #endregion

    private sealed record KnownProcessInfo(
        string AppName,
        string ShortSummary,
        string Purpose,
        string AutoRestartNote,
        string Impact,
        bool LikelyAutoRestarts = false,
        bool IsProtectedCore = false);

    private sealed record KnownServiceInfo(
        string FriendlyName,
        string ShortSummary,
        string Purpose,
        string AutoRestartNote,
        string Impact);

    private sealed record CachedExeMeta(string FullPath, string FileDescription, string CompanyName);

    private sealed record ScmServiceSnapshot(
        string ServiceName,
        string DisplayName,
        uint CurrentState,
        int ProcessId,
        ServiceStartModeKind StartMode,
        string BinaryPath,
        string WindowsDescription);

    // Chặn tuyệt đối các tiến trình hệ thống lõi để bảo vệ Windows khỏi treo máy / màn hình xanh (BSOD)
    private static readonly HashSet<string> HardProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Secure System", "Memory Compression",
        "smss", "csrss", "wininit", "services", "lsass", "lsaiso", "winlogon",
        "fontdrvhost", "dwm", "sihost", "ctfmon", "svchost", "audiodg",
        "explorer", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "SgrmBroker", "vgtray", "vgc", "EasyAntiCheat", "BEService",
        "WmiPrvSE", "dllhost", "taskhostw", "ManagerPC"
    };

    // Các dịch vụ hệ thống lõi KHÔNG BAO GIỜ được phép tắt
    private static readonly HashSet<string> HardProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "Power", "PlugPlay",
        "BrokerInfrastructure", "SystemEventsBroker", "CoreMessagingRegistrar",
        "ProfSvc", "SamSs", "LanmanWorkstation", "LanmanServer", "Dhcp", "Dnscache",
        "NlaSvc", "Netman", "nsi", "BFE", "mpssvc", "WinDefend", "WdNisSvc",
        "SecurityHealthService", "EventLog", "Schedule", "CryptSvc", "TrustedInstaller",
        "Audiosrv", "AudioEndpointBuilder", "Themes", "UserManager", "StateRepository",
        "Appinfo", "Winmgmt", "SENS", "TimeBrokerSvc", "VaultSvc", "KeyIso",
        "wuauserv", "DoSvc", "BITS", "vgc", "EasyAntiCheat", "BEService",
        "NVDisplay.ContainerLocalSystem"
    };

    // Cơ sở dữ liệu tiếng Việt giải thích công dụng + lý do tự bật lại cho các tiến trình phổ biến
    private static readonly Dictionary<string, KnownProcessInfo> KnownProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new("Google Chrome", "Trình duyệt web (đa tiến trình theo từng tab & tiện ích)",
            "Chạy trình duyệt Google Chrome. Mỗi tab, tiện ích mở rộng (Extension) và nhân GPU đều tạo ra một tiến trình chrome.exe riêng biệt để tăng bảo mật.",
            "Nếu bật tùy chọn 'Tiếp tục chạy ứng dụng nền khi đóng Chrome', nhiều tiến trình chrome.exe sẽ vẫn chạy ngầm dù bạn đã đóng cửa sổ.",
            "Dùng 'Gộp RAM & Ngủ chờ' hoặc 'Tạm dừng' để giảm mạnh RAM/CPU mà giữ nguyên tab đang mở. Nếu chọn 'Tắt', toàn bộ cửa sổ Chrome sẽ đóng lại.",
            LikelyAutoRestarts: false),

        ["msedge"] = new("Microsoft Edge", "Trình duyệt Edge (thường chạy ngầm Startup Boost)",
            "Trình duyệt web mặc định của Windows. Edge sử dụng kiến trúc đa tiến trình giống Chrome và thường bật sẵn tính năng Startup Boost.",
            "Rất hay tự chạy lại ở chế độ nền ngay cả khi không mở trình duyệt do tính năng Startup Boost và Background Extensions của Edge.",
            "An toàn để tắt khi không duyệt web hoặc dùng 'Gộp RAM & Ngủ chờ' để ép RAM xuống mức tối thiểu mà không làm mất tab.",
            LikelyAutoRestarts: true),

        ["msedgewebview2"] = new("Microsoft Edge WebView2", "Trình hiển thị web nhúng cho ứng dụng Windows",
            "Thành phần hiển thị giao diện web dùng chung cho nhiều ứng dụng Windows (Widgets, Teams, Office, Xbox, Outlook mới...). Thường sinh ra rất nhiều tiến trình con trùng lặp.",
            "Sẽ tự động khởi chạy lại mỗi khi Windows Widgets, Office hoặc ứng dụng dùng WebView2 cần vẽ giao diện.",
            "Rất thích hợp dùng 'Gộp RAM & Ngủ chờ (Eco)' để thu gọn tất cả tiến trình trùng lặp mà không gây lỗi giao diện cho app khác; tắt nóng có thể khiến app đang dùng nó phải tải lại giao diện.",
            LikelyAutoRestarts: true),

        ["firefox"] = new("Mozilla Firefox", "Trình duyệt web Firefox (đa tiến trình)",
            "Trình duyệt Mozilla Firefox, tách các tab và bộ giải mã media thành nhiều tiến trình con.",
            "Không tự bật lại sau khi đóng hẳn.",
            "Dùng 'Gộp RAM & Ngủ chờ' hoặc 'Tạm dừng' để giữ nguyên tab đang mở; 'Tắt' sẽ đóng toàn bộ cửa sổ Firefox."),

        ["brave"] = new("Brave Browser", "Trình duyệt Brave (nhân Chromium)",
            "Trình duyệt web Brave với kiến trúc đa tiến trình theo từng tab và tiện ích.",
            "Có thể chạy ngầm nếu bật tính năng Background Apps trong cài đặt Brave.",
            "An toàn tạm dừng, gộp ngủ chờ hoặc tắt khi không dùng đến."),

        ["opera"] = new("Opera Browser", "Trình duyệt Opera (nhân Chromium)",
            "Trình duyệt web Opera và các tiến trình con xử lý tab/sidebar.",
            "Có thể để lại trình cập nhật nền opera_autoupdate.",
            "An toàn tạm dừng, gộp ngủ chờ hoặc tắt khi không sử dụng."),

        ["Discord"] = new("Discord", "Ứng dụng chat giọng nói & cộng đồng (Electron)",
            "Ứng dụng nhắn tin/voice chat Discord xây dựng trên Electron, thường chạy từ 4–7 tiến trình trùng lặp và chiếm 300–700 MB RAM ngay cả khi thu xuống khay hệ thống.",
            "Khi bấm dấu X đóng cửa sổ, Discord mặc định chỉ thu nhỏ xuống khay hệ thống chứ không tắt thật.",
            "An toàn tắt hẳn hoặc 'Gộp RAM & Ngủ chờ' khi không trò chuyện; bật lại nhanh bất cứ lúc nào."),

        ["Zalo"] = new("Zalo PC", "Ứng dụng nhắn tin Zalo máy tính",
            "Phần mềm nhắn tin và gọi điện Zalo trên Windows, thường chạy nền dưới khay hệ thống.",
            "Tự khởi động cùng Windows và ẩn xuống khay hệ thống khi bấm đóng cửa sổ.",
            "Nếu tắt, bạn sẽ tạm ngừng nhận thông báo tin nhắn mới trên máy tính cho tới khi mở lại Zalo. Dùng 'Gộp RAM & Ngủ chờ' nếu vẫn muốn nhận tin nhắn mà tốn ít RAM."),

        ["Telegram"] = new("Telegram Desktop", "Ứng dụng nhắn tin Telegram",
            "Ứng dụng nhắn tin Telegram trên Windows.",
            "Thường ẩn xuống khay hệ thống khi đóng cửa sổ.",
            "Tắt sẽ ngừng nhận thông báo cho đến khi mở lại; rất nhẹ khi dùng chế độ ngủ chờ."),

        ["Spotify"] = new("Spotify", "Ứng dụng nghe nhạc trực tuyến",
            "Trình phát nhạc Spotify (nhân Chromium CEF), thường tạo 4–6 tiến trình con chiếm hàng trăm MB RAM kể cả khi không phát nhạc.",
            "Thường tự khởi động cùng Windows và chạy nền khi đóng cửa sổ.",
            "An toàn tuyệt đối để tắt hoặc tạm dừng khi bạn không nghe nhạc."),

        ["Steam"] = new("Steam Client", "Nền tảng phân phối & khởi chạy game Steam",
            "Ứng dụng quản lý thư viện game Steam cùng các tiến trình phụ steamwebhelper hiển thị cửa hàng/giao diện.",
            "Thường tự bật cùng Windows và tiếp tục chạy ngầm sau khi thoát game.",
            "An toàn tắt khi không chơi game (không ảnh hưởng file save game đã đồng bộ)."),

        ["steamwebhelper"] = new("Steam WebHelper", "Trình duyệt nhúng giao diện của Steam",
            "Các tiến trình trình duyệt Chromium con do Steam sinh ra để hiển thị cửa hàng, chat và overlay — thường lặp lại 5–10 tiến trình và tốn khá nhiều RAM.",
            "Steam sẽ tự bật lại steamwebhelper ngay nếu Steam chính vẫn đang chạy.",
            "Nên dùng 'Gộp RAM & Ngủ chờ' khi Steam đang chạy nền, hoặc tắt hẳn Steam nếu không chơi game.",
            LikelyAutoRestarts: true),

        ["EpicGamesLauncher"] = new("Epic Games Launcher", "Trình khởi chạy game Epic Games",
            "Ứng dụng quản lý và tải game của Epic Games (dùng Unreal Engine nên khá tốn RAM & GPU khi chạy ngầm).",
            "Thường ẩn xuống khay hệ thống khi bấm đóng.",
            "An toàn tắt hoàn toàn khi không tải hay chơi game trên Epic."),

        ["RiotClientServices"] = new("Riot Client", "Trình quản lý game Riot (LMHT, Valorant)",
            "Tiến trình nền quản lý đăng nhập và cập nhật cho các game của Riot Games.",
            "Rất hay tự chạy ngầm sau khi thoát game hoặc khởi động máy (lưu ý: không liên quan đến driver chống gian lận Vanguard vgc).",
            "An toàn tắt khi bạn đã chơi xong game Riot; lần sau mở game sẽ tự bật lại bình thường.",
            LikelyAutoRestarts: true),

        ["Code"] = new("Visual Studio Code", "Trình soạn thảo lập trình VS Code (Electron)",
            "Môi trường lập trình VS Code kèm các tiến trình Extension Host, TypeScript/C# Language Server và Renderer.",
            "Không tự bật lại sau khi đóng.",
            "Đang lập trình thì KHÔNG nên tắt nóng (tránh mất file chưa lưu) — hãy dùng 'Gộp RAM & Ngủ chờ' hoặc 'Tạm dừng' khi tạm nghỉ."),

        ["OneDrive"] = new("Microsoft OneDrive", "Đồng bộ lưu trữ đám mây OneDrive",
            "Tự động đồng bộ tệp trong thư mục OneDrive với tài khoản Microsoft.",
            "Tự khởi động cùng Windows và có thể được Task Scheduler bật lại khi đăng nhập.",
            "Tắt sẽ tạm ngừng đồng bộ file lên mây cho tới khi bạn mở lại OneDrive (không làm mất file trên máy).",
            LikelyAutoRestarts: true),

        ["Teams"] = new("Microsoft Teams", "Ứng dụng họp trực tuyến & làm việc nhóm",
            "Phần mềm họp/chat Microsoft Teams (thường tạo nhiều tiến trình nền tiêu tốn nhiều RAM).",
            "Mặc định tự bật cùng Windows và chạy ẩn dưới khay hệ thống.",
            "An toàn tắt khi hết giờ họp/làm việc; chỉ cần mở lại khi có cuộc họp."),

        ["ms-teams"] = new("Microsoft Teams (Mới)", "Ứng dụng Microsoft Teams thế hệ mới",
            "Phiên bản Microsoft Teams mới dựa trên WebView2.",
            "Tự khởi động cùng Windows và ẩn xuống khay hệ thống.",
            "An toàn tắt hoặc tạm dừng khi không cần nhận thông báo cuộc họp."),

        ["PhoneExperienceHost"] = new("Phone Link (Liên kết điện thoại)", "Kết nối điện thoại Android/iOS với Windows",
            "Ứng dụng Windows Phone Link giúp xem thông báo, tin nhắn và ảnh từ điện thoại trên PC.",
            "Windows thường tự kích hoạt lại chạy ngầm khi đăng nhập hoặc có thông báo hệ thống.",
            "An toàn tắt nếu bạn không kết nối điện thoại với máy tính.",
            LikelyAutoRestarts: true),

        ["Widgets"] = new("Windows Widgets", "Bảng tin thời tiết, tin tức & tiện ích thanh Taskbar",
            "Hiển thị bảng tin MSN, thời tiết và widget góc dưới thanh Taskbar (kéo theo nhiều tiến trình Edge WebView2).",
            "Windows Explorer rất hay tự khởi động lại Widgets khi bạn vô tình di chuột vào biểu tượng thời tiết trên Taskbar.",
            "An toàn tuyệt đối để tắt hoặc dùng chế độ Ngủ chờ — không ảnh hưởng hoạt động hệ thống.",
            LikelyAutoRestarts: true),

        ["WidgetService"] = new("Windows Widget Service", "Dịch vụ nền cho Windows Widgets",
            "Cung cấp dữ liệu nền cho thanh Widgets trên Windows 11.",
            "Có thể tự bật lại khi mở bảng Widgets.",
            "An toàn để tắt nếu bạn không dùng bảng tin Widgets.",
            LikelyAutoRestarts: true),

        ["SearchHost"] = new("Windows Search UI", "Giao diện hộp tìm kiếm trên thanh Taskbar",
            "Hiển thị khung tìm kiếm khi bạn bấm nút Search / phím Windows trên Taskbar.",
            "Windows sẽ tự động bật lại ngay khi bạn mở khung tìm kiếm — đây là cơ chế tự phục hồi bình thường của Windows.",
            "Không cần tắt cứng (vì Windows sẽ bật lại ngay); nên dùng 'Gộp RAM & Ngủ chờ' để thu gọn RAM xuống tối thiểu.",
            LikelyAutoRestarts: true),

        ["SearchIndexer"] = new("Windows Search Indexer", "Bộ lập chỉ mục tìm kiếm tệp (Dịch vụ WSearch)",
            "Quét và lập chỉ mục nội dung tệp trên ổ đĩa giúp tìm kiếm nhanh trong File Explorer, nhưng hay gây tốn RAM và ổ đĩa nền.",
            "Thuộc dịch vụ Windows 'WSearch' (Tự động) — nếu chỉ tắt SearchIndexer.exe thì Windows sẽ tự bật lại sau vài giây!",
            "Hãy tắt dịch vụ 'WSearch' và chuyển sang 'Theo nhu cầu (Manual)' để ngừng lập chỉ mục nền cho đến khi cần.",
            LikelyAutoRestarts: true),

        ["GameBar"] = new("Xbox Game Bar", "Lớp phủ quay màn hình & hiệu năng chơi game",
            "Giao diện Xbox Game Bar (Windows + G) để quay màn hình, chụp ảnh và theo dõi FPS khi chơi game.",
            "Có thể tự khởi chạy ngầm khi mở game hoặc nhấn tổ hợp phím Win+G.",
            "An toàn tắt nếu bạn không dùng Xbox Game Bar để quay màn hình.",
            LikelyAutoRestarts: true),

        ["GameBarFTServer"] = new("Xbox Game Bar Server", "Tiến trình nền hỗ trợ Xbox Game Bar",
            "Thành phần nền hỗ trợ kết nối cho Xbox Game Bar.",
            "Tự bật lại khi mở Xbox Game Bar.",
            "An toàn tắt khi không sử dụng Xbox Game Bar.",
            LikelyAutoRestarts: true),

        ["RuntimeBroker"] = new("Windows Runtime Broker", "Trình quản lý quyền ứng dụng Microsoft Store (UWP)",
            "Kiểm soát quyền truy cập camera, vị trí, tệp tin cho các ứng dụng UWP (Photos, Calculator, Store, Settings...). Thường có nhiều tiến trình trùng lặp theo từng app UWP.",
            "Windows tự động tạo lại mỗi khi mở một ứng dụng Microsoft Store.",
            "Nên dùng 'Gộp RAM & Ngủ chờ' thay vì tắt nóng để tránh ảnh hưởng các ứng dụng Store đang mở.",
            LikelyAutoRestarts: true),

        ["AdobeCollabSync"] = new("Adobe Collaboration Sync", "Đồng bộ đám mây Adobe nền",
            "Tiến trình chạy nền đồng bộ tài liệu/nhận xét của Adobe Acrobat/Creative Cloud.",
            "Thường tự bật lại cùng Adobe Creative Cloud hoặc khi mở PDF.",
            "An toàn tắt khi không cần đồng bộ đám mây Adobe.",
            LikelyAutoRestarts: true),

        ["CCXProcess"] = new("Adobe Creative Cloud Experience", "Trình trợ giúp nền Adobe Creative Cloud",
            "Hiển thị thư viện và màn hình chào mừng cho các ứng dụng Adobe.",
            "Tự khởi động cùng hệ thống.",
            "An toàn tắt khi không sử dụng bộ ứng dụng Adobe.",
            LikelyAutoRestarts: true),

        ["Creative Cloud"] = new("Adobe Creative Cloud", "Trung tâm quản lý ứng dụng Adobe",
            "Ứng dụng quản lý cài đặt, cập nhật và bản quyền Adobe.",
            "Tự chạy nền và quản lý nhiều tiến trình con Adobe.",
            "An toàn tắt hoặc tạm dừng khi không dùng Photoshop/Premiere/Illustrator."),

        ["crashpad_handler"] = new("Crashpad Handler", "Trình thu thập báo cáo lỗi ứng dụng",
            "Tiến trình nền nhỏ do Chrome, Edge, Discord, VS Code... sinh ra để ghi lại file dump khi ứng dụng bị crash.",
            "Sẽ tự bật lại khi mở ứng dụng mẹ.",
            "An toàn để gộp ngủ chờ hoặc tắt khi ứng dụng mẹ đã đóng.",
            LikelyAutoRestarts: true),

        ["GoogleCrashHandler"] = new("Google Crash Handler", "Trình báo lỗi nền Google",
            "Theo dõi lỗi cho Google Chrome / Google Update.",
            "Tự khởi chạy theo tác vụ định kỳ của Google Update.",
            "An toàn tắt hoặc gộp ngủ chờ.",
            LikelyAutoRestarts: true),

        ["GoogleCrashHandler64"] = new("Google Crash Handler (64-bit)", "Trình báo lỗi nền Google 64-bit",
            "Theo dõi lỗi cho các ứng dụng Google 64-bit.",
            "Tự khởi chạy theo tác vụ định kỳ của Google Update.",
            "An toàn tắt hoặc gộp ngủ chờ.",
            LikelyAutoRestarts: true),

        ["MicrosoftEdgeUpdate"] = new("Microsoft Edge Update", "Trình kiểm tra cập nhật Edge nền",
            "Tự động kiểm tra và tải bản cập nhật mới cho Microsoft Edge.",
            "Chạy theo lịch định kỳ (Task Scheduler) và dịch vụ edgeupdate.",
            "An toàn tắt; nếu hay tự bật lại hãy chuyển dịch vụ 'edgeupdate' sang Theo nhu cầu.",
            LikelyAutoRestarts: true),

        ["svchost"] = new("Windows Service Host (svchost.exe)", "Tiến trình chủ chứa các dịch vụ Windows",
            "Mỗi svchost.exe chạy một hoặc nhiều dịch vụ Windows bên trong. ManagerPC đã tách riêng các dịch vụ có thể tắt an toàn ở bộ lọc 'Dịch vụ / Hay tự bật lại'.",
            "Là thành phần cốt lõi của Windows — tắt trực tiếp svchost.exe có thể gây mất mạng, mất âm thanh hoặc màn hình xanh.",
            "Được ManagerPC bảo vệ. Hãy chuyển sang lọc '🔄 Dịch vụ & File hay tự bật lại' để tắt an toàn đúng dịch vụ bạn không dùng!",
            LikelyAutoRestarts: true, IsProtectedCore: true),

        ["dwm"] = new("Desktop Window Manager (dwm.exe)", "Trình kết xuất giao diện đồ họa Windows",
            "Vẽ toàn bộ cửa sổ, hiệu ứng trong suốt và màn hình desktop trên Windows.",
            "Hệ thống lõi — bắt buộc chạy liên tục.",
            "Được ManagerPC bảo vệ tuyệt đối để tránh đen màn hình hoặc treo máy.",
            LikelyAutoRestarts: true, IsProtectedCore: true),

        ["explorer"] = new("Windows Explorer (explorer.exe)", "Giao diện Desktop, Taskbar & Trình quản lý tệp",
            "Hiển thị màn hình nền, thanh Taskbar, Start Menu và cửa sổ thư mục.",
            "Nếu bị tắt, thanh Taskbar và màn hình nền sẽ biến mất tạm thời.",
            "Được ManagerPC bảo vệ để tránh tắt nhầm giao diện Windows.",
            LikelyAutoRestarts: true, IsProtectedCore: true),

        ["MsMpEng"] = new("Windows Defender Antivirus", "Dịch vụ diệt virus mặc định của Windows",
            "Bảo vệ máy tính thời gian thực khỏi mã độc và phần mềm gián điệp.",
            "Được bảo vệ ở cấp độ nhân Windows (PPL).",
            "Được ManagerPC bảo vệ tuyệt đối nhằm đảm bảo an toàn cho máy tính.",
            LikelyAutoRestarts: true, IsProtectedCore: true)
    };

    // Danh sách dịch vụ Windows hay chạy ngầm / tự bật lại có thể Tắt & Chuyển sang Theo nhu cầu (Manual) an toàn
    private static readonly Dictionary<string, KnownServiceInfo> CuratedOptionalServices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SysMain"] = new(
            "SysMain (Superfetch)",
            "Tải trước ứng dụng thường dùng vào RAM",
            "Tự động dự đoán và nạp trước dữ liệu ứng dụng vào bộ nhớ RAM/ổ đĩa. Trên máy dùng SSD tốc độ cao, dịch vụ này thường không cần thiết và hay chiếm RAM/ổ đĩa nền.",
            "Mặc định chạy ở chế độ Tự động (Automatic) nên dọn xong vẫn tự nạp lại RAM. Chuyển sang 'Theo nhu cầu (Manual)' sẽ tắt hẳn mà không gây lỗi Windows.",
            "An toàn tắt & chuyển Theo nhu cầu (đặc biệt hữu ích trên SSD hoặc khi cần tiết kiệm RAM)."),

        ["WSearch"] = new(
            "Windows Search (Lập chỉ mục tìm kiếm)",
            "Quét nền tạo chỉ mục tìm kiếm tệp & email",
            "Chạy tiến trình SearchIndexer.exe để lập chỉ mục tệp trên ổ cứng giúp gõ tìm kiếm nhanh hơn trong File Explorer.",
            "Vì để chế độ Tự động, tắt SearchIndexer.exe sẽ tự bật lại ngay lập tức. Phải tắt dịch vụ WSearch và chuyển sang Theo nhu cầu (Manual) mới dừng triệt để.",
            "Tìm kiếm trong File Explorer vẫn hoạt động bình thường (chỉ tìm trực tiếp trên ổ đĩa thay vì đọc chỉ mục có sẵn)."),

        ["DiagTrack"] = new(
            "Connected User Experiences and Telemetry",
            "Thu thập & gửi dữ liệu chẩn đoán về Microsoft",
            "Ghi nhận thống kê sử dụng và báo cáo chẩn đoán hệ thống để gửi lên máy chủ Microsoft.",
            "Chạy ngầm liên tục ở chế độ Tự động (Automatic).",
            "An toàn tuyệt đối để tắt và chuyển sang chế độ Theo nhu cầu — không ảnh hưởng ứng dụng hay game."),

        ["Spooler"] = new(
            "Print Spooler (Dịch vụ Máy in)",
            "Quản lý hàng đợi in ấn trên Windows",
            "Tải trình điều khiển máy in và xử lý lệnh in tài liệu/in ra PDF.",
            "Mặc định chạy Tự động suốt ngày dù bạn không cắm máy in. Khi chuyển sang 'Theo nhu cầu (Manual)', dịch vụ sẽ tắt hoàn toàn và tự bật lại khi cần in.",
            "Rất an toàn nếu bạn không dùng máy in thường xuyên. Có thể bấm 'Bật lại' bất cứ lúc nào trước khi in."),

        ["WerSvc"] = new(
            "Windows Error Reporting (Báo cáo lỗi WER)",
            "Ghi log & gửi báo cáo khi ứng dụng gặp sự cố",
            "Thu thập file dump lỗi và gửi báo cáo lỗi về Microsoft (đây là nguyên nhân sinh ra thư mục rác WER sau khi dọn!).",
            "Thường được Windows kích hoạt lại khi có ứng dụng bị lỗi.",
            "An toàn tắt và giữ ở chế độ Theo nhu cầu — giúp giảm phát sinh file rác báo cáo lỗi."),

        ["MapsBroker"] = new(
            "Downloaded Maps Manager",
            "Quản lý bản đồ ngoại tuyến Windows Maps",
            "Hỗ trợ cập nhật và truy cập dữ liệu bản đồ tải sẵn cho ứng dụng Windows Maps.",
            "Thường đặt chế độ Tự động khởi động trễ cùng Windows dù rất ít người dùng ứng dụng Maps.",
            "An toàn tuyệt đối để tắt và chuyển sang Theo nhu cầu."),

        ["Fax"] = new(
            "Windows Fax Service",
            "Dịch vụ gửi & nhận Fax",
            "Cho phép gửi và nhận tài liệu qua đường dây Fax vật lý.",
            "Không cần thiết trên hầu hết máy tính cá nhân.",
            "An toàn tuyệt đối để tắt và để Theo nhu cầu."),

        ["XblAuthManager"] = new(
            "Xbox Live Auth Manager",
            "Xác thực tài khoản Xbox Live chạy nền",
            "Quản lý đăng nhập cho ứng dụng Xbox và các game từ Microsoft Store/Xbox Game Pass.",
            "Hay tự bật nền khi Windows kiểm tra tài khoản Microsoft. Chuyển sang 'Theo nhu cầu (Manual)' sẽ chỉ bật khi bạn thực sự mở game/app Xbox!",
            "An toàn tắt khi không chơi game Xbox; tự động bật lại khi bạn mở ứng dụng Xbox."),

        ["XblGameSave"] = new(
            "Xbox Live Game Save",
            "Đồng bộ file save game Xbox lên đám mây",
            "Đồng bộ tiến trình chơi game cho các game Microsoft Store / Xbox Game Pass.",
            "Chuyển sang Theo nhu cầu giúp tắt hoàn toàn lúc không chơi game và tự bật lại khi vào game Xbox.",
            "An toàn tắt khi không chơi game thuộc hệ sinh thái Xbox."),

        ["XboxNetApiSvc"] = new(
            "Xbox Live Networking Service",
            "Kết nối mạng nhiều người chơi Xbox Live",
            "Hỗ trợ kết nối multiplayer cho ứng dụng và game Xbox trên Windows.",
            "Khi để Theo nhu cầu (Manual), chỉ chạy khi game Xbox yêu cầu.",
            "An toàn tắt khi không chơi game Xbox Live."),

        ["XboxGipSvc"] = new(
            "Xbox Accessory Management Service",
            "Quản lý tay cầm & phụ kiện Xbox",
            "Hỗ trợ quản lý tay cầm Xbox và phụ kiện tương thích.",
            "Khi để Theo nhu cầu (Manual), tự bật lại khi cắm tay cầm hoặc mở app Xbox.",
            "An toàn tắt nếu bạn đang không dùng tay cầm Xbox."),

        ["PhoneSvc"] = new(
            "Phone Service",
            "Quản lý trạng thái điện thoại trên Windows",
            "Dịch vụ nền hỗ trợ tính năng gọi điện/liên kết điện thoại trên Windows.",
            "Chuyển sang Theo nhu cầu giúp tiết kiệm tài nguyên nếu không kết nối điện thoại.",
            "An toàn tắt nếu bạn không dùng tính năng điện thoại trên PC."),

        ["WMPNetworkSvc"] = new(
            "Windows Media Player Network Sharing",
            "Chia sẻ thư viện nhạc/video qua mạng LAN",
            "Chia sẻ thư viện Windows Media Player với các thiết bị khác trong mạng nội bộ.",
            "Ít dùng trên Windows 10/11 hiện đại nhưng hay chạy nền.",
            "An toàn tuyệt đối để tắt và chuyển sang Theo nhu cầu."),

        ["PcaSvc"] = new(
            "Program Compatibility Assistant",
            "Trợ lý tương thích phần mềm cũ",
            "Theo dõi các phần mềm cũ có thể không tương thích với Windows mới và ghi log chẩn đoán.",
            "Chạy Tự động cùng Windows.",
            "An toàn tắt & để Theo nhu cầu nếu các phần mềm của bạn đều hoạt động bình thường."),

        ["RetailDemo"] = new(
            "Retail Demo Service",
            "Chế độ trưng bày máy tại cửa hàng",
            "Chỉ dùng cho máy tính trưng bày ngoài siêu thị điện máy.",
            "Không cần thiết trên máy tính cá nhân.",
            "An toàn tuyệt đối để tắt."),

        ["RemoteRegistry"] = new(
            "Remote Registry",
            "Cho phép chỉnh sửa Registry từ xa qua mạng",
            "Cho phép máy tính khác trong mạng sửa đổi Windows Registry từ xa.",
            "Nên tắt trên máy tính cá nhân để tăng bảo mật và tiết kiệm tài nguyên.",
            "An toàn tuyệt đối để tắt."),

        ["SCardSvr"] = new(
            "Smart Card",
            "Quản lý đầu đọc thẻ thông minh (Smart Card)",
            "Hỗ trợ đăng nhập bằng thẻ từ/thẻ thông minh doanh nghiệp.",
            "Nếu không dùng đầu đọc thẻ Smart Card thì không cần chạy nền.",
            "An toàn tắt & để Theo nhu cầu.")
    };

    private readonly RamOptimizerService _ramOptimizer;
    private readonly ConcurrentDictionary<string, CachedExeMeta> _exeMetaCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _serviceDescriptionCache = new(StringComparer.OrdinalIgnoreCase);

    // Theo dõi trạng thái trong phiên để người dùng khôi phục bất kỳ lúc nào (và cảnh báo khi đóng app)
    private readonly object _stateLock = new();
    private readonly HashSet<int> _suspendedPids = new();
    private readonly HashSet<string> _suspendedProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ecoModeProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ServiceStartModeKind> _serviceOriginalStartModes = new(StringComparer.OrdinalIgnoreCase);

    public ProcessControlService(RamOptimizerService? ramOptimizer = null)
    {
        _ramOptimizer = ramOptimizer ?? new RamOptimizerService();
    }

    public static bool IsProtectedCoreProcess(string processName, int pid = -1)
    {
        if (pid == 0 || pid == 4) return true;
        if (string.IsNullOrWhiteSpace(processName)) return true;
        return HardProtectedProcesses.Contains(processName.Trim());
    }

    public static bool IsProtectedCoreService(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return true;
        return HardProtectedServices.Contains(serviceName.Trim());
    }

    public int GetSuspendedGroupCount()
    {
        lock (_stateLock) return _suspendedProcessNames.Count;
    }

    public int GetEcoOrSuspendedGroupCount()
    {
        lock (_stateLock) return _suspendedProcessNames.Count + _ecoModeProcessNames.Count;
    }

    /// <summary>
    /// Quét toàn bộ ứng dụng/tiến trình (đã gộp các tiến trình trùng lặp) và các dịch vụ nền hay tự bật lại.
    /// </summary>
    public Task<List<ProcessControlItem>> ScanAllAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var results = new List<ProcessControlItem>();
            int currentPid = Environment.ProcessId;

            // 1. Lấy danh sách cửa sổ đang hiển thị trên màn hình (nhanh < 2ms)
            var visibleWindowsByPid = GetVisibleWindowsByPid();

            // 2. Lấy danh sách dịch vụ Windows từ SCM (kèm PID của từng dịch vụ đang chạy)
            var allServices = EnumerateWindowsServices();
            var servicesByPid = new Dictionary<int, List<ScmServiceSnapshot>>();
            foreach (var svc in allServices)
            {
                if (svc.ProcessId > 0)
                {
                    if (!servicesByPid.TryGetValue(svc.ProcessId, out var list))
                    {
                        list = new List<ScmServiceSnapshot>();
                        servicesByPid[svc.ProcessId] = list;
                    }
                    list.Add(svc);
                }
            }

            // 3. Quét tiến trình đang chạy và gộp theo tên tiến trình (gộp tiến trình trùng lặp)
            var pidWorkingSets = new Dictionary<int, long>();
            var grouped = new Dictionary<string, (List<int> Pids, long Ws, long Priv, string WindowTitle, bool HasWindow)>(
                StringComparer.OrdinalIgnoreCase);

            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch { processes = Array.Empty<Process>(); }

            foreach (var proc in processes)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int pid = proc.Id;
                    string name = proc.ProcessName;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    long ws = SafeGetWorkingSet(proc);
                    long priv = SafeGetPrivateBytes(proc);
                    pidWorkingSets[pid] = ws;

                    bool hasWin = visibleWindowsByPid.TryGetValue(pid, out var title);
                    if (grouped.TryGetValue(name, out var agg))
                    {
                        agg.Pids.Add(pid);
                        grouped[name] = (
                            agg.Pids,
                            agg.Ws + ws,
                            agg.Priv + priv,
                            string.IsNullOrEmpty(agg.WindowTitle) && !string.IsNullOrEmpty(title) ? title! : agg.WindowTitle,
                            agg.HasWindow || hasWin);
                    }
                    else
                    {
                        grouped[name] = (new List<int> { pid }, ws, priv, title ?? string.Empty, hasWin);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally { proc.Dispose(); }
            }

            // Dọn danh sách _suspendedProcessNames / _ecoModeProcessNames nếu tiến trình đã thoát
            CleanupExitedTracking(grouped.Keys);

            // 4. Tạo các mục ProcessGroup
            foreach (var (procName, agg) in grouped)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isCurrent = agg.Pids.Contains(currentPid);
                bool isProtected = IsProtectedCoreProcess(procName, agg.Pids.FirstOrDefault());

                // Không bao giờ ẩn tiến trình người dùng dù Working Set vừa bị thu gọn về 0 B (sau Eco/Trim/Suspend)
                if (agg.Ws <= 0 && isProtected && !IsSuspendedProcessName(procName) && !IsEcoModeProcessName(procName))
                    continue;

                // Kiểm tra các dịch vụ Windows đang gắn với nhóm tiến trình này
                var backingServices = new List<ScmServiceSnapshot>();
                foreach (var pid in agg.Pids)
                {
                    if (servicesByPid.TryGetValue(pid, out var svcList))
                    {
                        foreach (var s in svcList)
                        {
                            if (!backingServices.Any(x => string.Equals(x.ServiceName, s.ServiceName, StringComparison.OrdinalIgnoreCase)))
                                backingServices.Add(s);
                        }
                    }
                }

                // Lấy metadata đường dẫn + mô tả file từ cache (hoặc Win32)
                var meta = GetOrResolveProcessMeta(procName, agg.Pids);
                var item = BuildProcessGroupItem(procName, agg.Pids, agg.Ws, agg.Priv, agg.HasWindow, agg.WindowTitle,
                    isProtected, isCurrent, backingServices, meta);
                results.Add(item);
            }

            // 5. Tạo các mục WindowsService cho nhóm dịch vụ hay chạy ngầm / tự bật lại
            foreach (var svc in allServices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ShouldIncludeServiceInManager(svc)) continue;

                long svcRam = svc.ProcessId > 0 && pidWorkingSets.TryGetValue(svc.ProcessId, out var ws) ? ws : 0;
                // Nếu nhiều dịch vụ dùng chung 1 svchost.exe, chia đều ước lượng để không cộng khống
                if (svc.ProcessId > 0 && servicesByPid.TryGetValue(svc.ProcessId, out var coHosted) && coHosted.Count > 1)
                {
                    svcRam /= coHosted.Count;
                }

                results.Add(BuildWindowsServiceItem(svc, svcRam));
            }

            // Sắp xếp ưu tiên: Dịch vụ đang chạy Auto -> App chạy ngầm/Trùng lặp tốn RAM -> App đang mở -> Dịch vụ đã tắt -> Hệ thống lõi
            return results
                .OrderBy(i => GetSortRank(i))
                .ThenByDescending(i => i.WorkingSetBytes)
                .ThenBy(i => i.AppDisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    private static int GetSortRank(ProcessControlItem item)
    {
        if (item.IsSuspended || item.IsEcoMode) return 0;
        if (item.Kind == ControlItemKind.WindowsService && item.IsServiceRunning) return 1;
        if (item.Category == ControlCategory.BackgroundUnused && item.IsDuplicateGroup) return 2;
        if (item.Category == ControlCategory.BackgroundUnused) return 3;
        if (item.Category == ControlCategory.AutoRestartService && item.Kind == ControlItemKind.ProcessGroup) return 4;
        if (item.Category == ControlCategory.ActiveWindowApp) return 5;
        if (item.Kind == ControlItemKind.WindowsService) return 6;
        return 7; // ProtectedSystemCore ở cuối danh sách
    }

    /// <summary>
    /// Tạm dừng (đóng băng 0% CPU + thu gọn Working Set) toàn bộ nhóm tiến trình — giữ nguyên trạng thái & dữ liệu đang mở.
    /// </summary>
    public Task<ProcessActionResult> SuspendProcessGroupAsync(ProcessControlItem item, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (item.Kind != ControlItemKind.ProcessGroup)
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = "Tạm dừng tiến trình",
                    Message = "Dịch vụ Windows không dùng chế độ Tạm dừng tiến trình — hãy dùng 'Tắt & Theo nhu cầu (Manual)'."
                };
            }

            if (item.IsProtectedCore || item.IsCurrentApp || IsProtectedCoreProcess(item.ProcessName))
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Bảo vệ {item.AppDisplayName}",
                    Message = "Tiến trình hệ thống lõi được bảo vệ, không cho phép tạm dừng để đảm bảo ổn định Windows."
                };
            }

            int affected = 0;
            int skipped = 0;
            long savedRam = 0;

            Process[] procs;
            try { procs = Process.GetProcessesByName(item.ProcessName); }
            catch { procs = Array.Empty<Process>(); }

            foreach (var proc in procs)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsProtectedCoreProcess(proc.ProcessName, proc.Id))
                    {
                        skipped++;
                        continue;
                    }

                    bool alreadySuspended;
                    lock (_stateLock) alreadySuspended = _suspendedPids.Contains(proc.Id);
                    if (alreadySuspended)
                    {
                        affected++;
                        continue;
                    }

                    long wsBefore = SafeGetWorkingSet(proc);
                    IntPtr handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                    if (handle == IntPtr.Zero)
                        handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, proc.Id);

                    if (handle == IntPtr.Zero)
                    {
                        skipped++;
                        continue;
                    }

                    try
                    {
                        int status = NtSuspendProcess(handle);
                        if (status == 0)
                        {
                            EmptyWorkingSet(handle);
                            lock (_stateLock)
                            {
                                _suspendedPids.Add(proc.Id);
                                _suspendedProcessNames.Add(item.ProcessName);
                            }
                            affected++;
                            proc.Refresh();
                            long wsAfter = SafeGetWorkingSet(proc);
                            if (wsBefore > wsAfter) savedRam += (wsBefore - wsAfter);
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch { skipped++; }
                finally { proc.Dispose(); }
            }

            bool needAdmin = affected == 0 && skipped > 0 && !ShellHelper.IsRunningAsAdministrator();
            return new ProcessActionResult
            {
                Succeeded = affected > 0,
                RequiresAdmin = needAdmin,
                ActionTitle = $"Tạm dừng {item.AppDisplayName}",
                AffectedCount = affected,
                SkippedCount = skipped,
                EstimatedRamSavedBytes = savedRam,
                Message = affected > 0
                    ? $"Đã tạm dừng {affected} tiến trình của {item.AppDisplayName} (0% CPU, thu gọn ~{FormatHelper.FormatBytes(savedRam)} RAM). Bấm 'Tiếp tục' để chạy lại ngay."
                    : needAdmin
                        ? $"Không đủ quyền tạm dừng {item.AppDisplayName} — thử nâng lên quyền Admin."
                        : $"Không thể tạm dừng {item.AppDisplayName} (tiến trình đã thoát hoặc bị hệ thống hạn chế)."
            };
        }, cancellationToken);
    }

    /// <summary>
    /// Tiếp tục chạy (Resume) nhóm tiến trình đã bị tạm dừng.
    /// </summary>
    public Task<ProcessActionResult> ResumeProcessGroupAsync(string processName, string displayName)
    {
        return Task.Run(() =>
        {
            int resumed = 0;
            int skipped = 0;

            Process[] procs;
            try { procs = Process.GetProcessesByName(processName); }
            catch { procs = Array.Empty<Process>(); }

            foreach (var proc in procs)
            {
                try
                {
                    IntPtr handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, proc.Id);
                    if (handle == IntPtr.Zero)
                    {
                        skipped++;
                        continue;
                    }

                    try
                    {
                        if (NtResumeProcess(handle) == 0)
                        {
                            resumed++;
                            lock (_stateLock) _suspendedPids.Remove(proc.Id);
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch { skipped++; }
                finally { proc.Dispose(); }
            }

            lock (_stateLock) _suspendedProcessNames.Remove(processName);

            return new ProcessActionResult
            {
                Succeeded = resumed > 0 || skipped == 0,
                ActionTitle = $"Tiếp tục {displayName}",
                AffectedCount = resumed,
                SkippedCount = skipped,
                Message = resumed > 0
                    ? $"Đã đánh thức lại {resumed} tiến trình của {displayName}."
                    : $"Đã khôi phục trạng thái cho {displayName}."
            };
        });
    }

    /// <summary>
    /// Khôi phục tất cả các ứng dụng đang bị tạm dừng bởi ManagerPC (dùng cho nút khôi phục nhanh hoặc khi đóng ứng dụng).
    /// </summary>
    public async Task<ProcessActionResult> ResumeAllSuspendedAsync()
    {
        List<string> names;
        lock (_stateLock) names = _suspendedProcessNames.ToList();

        if (names.Count == 0)
        {
            return new ProcessActionResult
            {
                Succeeded = true,
                ActionTitle = "Khôi phục ứng dụng đang tạm dừng",
                Message = "Hiện không có ứng dụng nào đang bị tạm dừng."
            };
        }

        int totalResumed = 0;
        foreach (var name in names)
        {
            var r = await ResumeProcessGroupAsync(name, name);
            totalResumed += r.AffectedCount;
        }

        lock (_stateLock)
        {
            _suspendedPids.Clear();
            _suspendedProcessNames.Clear();
        }

        return new ProcessActionResult
        {
            Succeeded = true,
            ActionTitle = "Khôi phục tất cả ứng dụng đang tạm dừng",
            AffectedCount = totalResumed,
            Message = $"Đã khôi phục hoạt động bình thường cho {names.Count} ứng dụng ({totalResumed} tiến trình)."
        };
    }

    /// <summary>
    /// Gộp & đưa nhóm tiến trình vào chế độ Ngủ chờ Tiết kiệm (Windows EcoQoS Efficiency Mode + BelowNormal Priority + Trim Working Set)
    /// — giảm mạnh CPU & RAM mà ứng dụng VẪN tự hoạt động lại bình thường ngay khi phần mềm hoặc bạn cần đến!
    /// </summary>
    public Task<ProcessActionResult> SetEcoSleepModeAsync(ProcessControlItem item, bool enableEco, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (item.Kind != ControlItemKind.ProcessGroup || item.IsProtectedCore || item.IsCurrentApp || IsProtectedCoreProcess(item.ProcessName))
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Chế độ ngủ chờ ({item.AppDisplayName})",
                    Message = "Mục này không hỗ trợ chế độ Eco hoặc thuộc hệ thống lõi được bảo vệ."
                };
            }

            int affected = 0;
            int skipped = 0;
            long savedRam = 0;

            Process[] procs;
            try { procs = Process.GetProcessesByName(item.ProcessName); }
            catch { procs = Array.Empty<Process>(); }

            foreach (var proc in procs)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsProtectedCoreProcess(proc.ProcessName, proc.Id))
                    {
                        skipped++;
                        continue;
                    }

                    long wsBefore = SafeGetWorkingSet(proc);
                    IntPtr handle = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                    if (handle == IntPtr.Zero)
                        handle = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_SET_QUOTA, false, proc.Id);

                    if (handle == IntPtr.Zero)
                    {
                        skipped++;
                        continue;
                    }

                    try
                    {
                        var throttle = new PROCESS_POWER_THROTTLING_STATE
                        {
                            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                            StateMask = enableEco ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
                        };

                        bool throttled = SetProcessInformation(handle, ProcessPowerThrottling, ref throttle, (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
                        bool prioOk = SetPriorityClass(handle, enableEco ? BELOW_NORMAL_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);
                        bool trimmed = enableEco && EmptyWorkingSet(handle);

                        if (throttled || prioOk || trimmed)
                        {
                            affected++;
                            if (enableEco)
                            {
                                proc.Refresh();
                                long wsAfter = SafeGetWorkingSet(proc);
                                if (wsBefore > wsAfter) savedRam += (wsBefore - wsAfter);
                            }
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch { skipped++; }
                finally { proc.Dispose(); }
            }

            if (affected > 0)
            {
                lock (_stateLock)
                {
                    if (enableEco) _ecoModeProcessNames.Add(item.ProcessName);
                    else _ecoModeProcessNames.Remove(item.ProcessName);
                }
            }

            bool needAdmin = affected == 0 && skipped > 0 && !ShellHelper.IsRunningAsAdministrator();
            return new ProcessActionResult
            {
                Succeeded = affected > 0,
                RequiresAdmin = needAdmin,
                ActionTitle = enableEco ? $"Gộp & Ngủ chờ: {item.AppDisplayName}" : $"Khôi phục hiệu năng: {item.AppDisplayName}",
                AffectedCount = affected,
                SkippedCount = skipped,
                EstimatedRamSavedBytes = savedRam,
                Message = enableEco
                    ? (affected > 0
                        ? $"Đã gộp & chuyển {affected} tiến trình của {item.AppDisplayName} sang chế độ Ngủ chờ (Eco) • Thu gọn ~{FormatHelper.FormatBytes(savedRam)} RAM. Ứng dụng sẽ tự phản hồi lại ngay khi bạn hoặc phần mềm khác cần!"
                        : needAdmin
                            ? $"Cần quyền Admin để điều chỉnh tiến trình {item.AppDisplayName}."
                            : $"Không thể chuyển chế độ cho {item.AppDisplayName}.")
                    : $"Đã khôi phục hiệu năng bình thường cho {affected} tiến trình của {item.AppDisplayName}."
            };
        }, cancellationToken);
    }

    /// <summary>
    /// Gộp & tối ưu hàng loạt tất cả các nhóm tiến trình trùng lặp (>= 2 tiến trình) không thuộc hệ thống lõi:
    /// đưa vào EcoQoS + thu gọn Working Set + gọi Memory Combining (nếu có Admin) để hợp nhất trang RAM trùng lặp!
    /// </summary>
    public async Task<ProcessActionResult> ConsolidateDuplicateProcessesAsync(
        IEnumerable<ProcessControlItem> duplicateGroups,
        CancellationToken cancellationToken = default)
    {
        var targets = duplicateGroups
            .Where(g => g.Kind == ControlItemKind.ProcessGroup && g.IsDuplicateGroup && g.CanConsolidateEco)
            .ToList();

        if (targets.Count == 0)
        {
            return new ProcessActionResult
            {
                Succeeded = true,
                ActionTitle = "Gộp & Ngủ chờ tiến trình trùng lặp",
                Message = "Hiện không có nhóm tiến trình trùng lặp nào cần tối ưu."
            };
        }

        int totalProcs = 0;
        long totalSaved = 0;
        int groupsOk = 0;

        foreach (var group in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var r = await SetEcoSleepModeAsync(group, enableEco: true, cancellationToken);
            if (r.Succeeded)
            {
                groupsOk++;
                totalProcs += r.AffectedCount;
                totalSaved += r.EstimatedRamSavedBytes;
            }
        }

        // Gọi thêm Memory Combining cấp hệ điều hành nếu đang có quyền Admin để gộp trang RAM vật lý trùng lặp
        string combineNote = string.Empty;
        if (ShellHelper.IsRunningAsAdministrator())
        {
            var combineRes = await _ramOptimizer.OptimizeAsync(new RamOptimizeOptions
            {
                TrimProcessWorkingSets = false,
                PurgeLowPriorityStandbyList = false,
                CombineMemoryLists = true,
                TrimSystemFileCache = false,
                PurgeAllStandbyAndModified = false
            }, isAutoTriggered: false, cancellationToken: cancellationToken);

            if (combineRes.CombinedMemoryBytes > 0)
                combineNote = $" • Gộp thêm {FormatHelper.FormatBytes(combineRes.CombinedMemoryBytes)} trang RAM trùng lặp ở tầng nhân Windows";
        }

        return new ProcessActionResult
        {
            Succeeded = groupsOk > 0,
            ActionTitle = "Gộp & Ngủ chờ tiến trình trùng lặp",
            AffectedCount = totalProcs,
            EstimatedRamSavedBytes = totalSaved,
            Message = $"Đã gộp & đưa {groupsOk} nhóm ({totalProcs} tiến trình trùng lặp) vào chế độ ngủ chờ Eco • Thu gọn ~{FormatHelper.FormatBytes(totalSaved)} Working Set{combineNote}. Các phần mềm vẫn tự hoạt động lại ngay khi cần."
        };
    }

    /// <summary>
    /// Tắt một ứng dụng/nhóm tiến trình an toàn (ưu tiên đóng cửa sổ lịch sự trước, sau đó mới kết thúc tiến trình còn sót).
    /// Nếu tiến trình thuộc dịch vụ Windows không cốt lõi, tự động tắt dịch vụ và chuyển sang Theo nhu cầu (Manual) để không bị tự bật lại!
    /// </summary>
    public Task<ProcessActionResult> StopProcessGroupAsync(ProcessControlItem item, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (item.IsProtectedCore || item.IsCurrentApp || IsProtectedCoreProcess(item.ProcessName))
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Bảo vệ {item.AppDisplayName}",
                    Message = "Tiến trình hệ thống lõi được bảo vệ tuyệt đối, không cho phép tắt."
                };
            }

            // Nếu tiến trình gắn với một Windows Service không cốt lõi -> tắt Service & chuyển Manual luôn để không tự bật lại!
            var controllableServices = item.BackingServiceNames
                .Where(s => !IsProtectedCoreService(s))
                .ToList();

            if (controllableServices.Count > 0)
            {
                if (!ShellHelper.IsRunningAsAdministrator())
                {
                    return new ProcessActionResult
                    {
                        Succeeded = false,
                        RequiresAdmin = true,
                        ActionTitle = $"Tắt {item.AppDisplayName} (Dịch vụ nền)",
                        Message = $"'{item.AppDisplayName}' thuộc dịch vụ Windows ({string.Join(", ", controllableServices)}) — nếu tắt tay sẽ bị tự bật lại ngay. Hãy chạy quyền Admin để tắt hẳn và chuyển sang chế độ Theo nhu cầu (Manual)."
                    };
                }

                int svcStopped = 0;
                foreach (var svcName in controllableServices)
                {
                    var svcRes = StopAndSetServiceOnDemandInternal(svcName, item.AppDisplayName);
                    if (svcRes.Succeeded) svcStopped++;
                }

                if (svcStopped > 0)
                {
                    return new ProcessActionResult
                    {
                        Succeeded = true,
                        ActionTitle = $"Tắt & Chuyển Theo nhu cầu: {item.AppDisplayName}",
                        AffectedCount = svcStopped,
                        Message = $"Đã tắt {item.AppDisplayName} và chuyển dịch vụ ({string.Join(", ", controllableServices)}) sang chế độ 'Theo nhu cầu (Manual)' để không tự bật lại cho đến khi có phần mềm cần dùng."
                    };
                }
            }

            // Nếu đang bị Suspend thì Resume trước khi gửi tín hiệu đóng (tránh treo CloseMainWindow)
            if (IsSuspendedProcessName(item.ProcessName))
            {
                ResumeProcessGroupAsync(item.ProcessName, item.AppDisplayName).GetAwaiter().GetResult();
            }

            int stopped = 0;
            int skipped = 0;
            long freedWs = 0;

            Process[] procs;
            try { procs = Process.GetProcessesByName(item.ProcessName); }
            catch { procs = Array.Empty<Process>(); }

            // Bước 1: Thử đóng cửa sổ lịch sự với tiến trình có giao diện
            foreach (var proc in procs)
            {
                try
                {
                    if (proc.MainWindowHandle != IntPtr.Zero)
                        proc.CloseMainWindow();
                }
                catch { }
            }

            if (procs.Any(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } }))
            {
                Thread.Sleep(450);
            }

            // Bước 2: Kết thúc các tiến trình con còn chạy
            foreach (var proc in procs)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsProtectedCoreProcess(proc.ProcessName, proc.Id))
                    {
                        skipped++;
                        continue;
                    }

                    if (proc.HasExited)
                    {
                        stopped++;
                        continue;
                    }

                    long ws = SafeGetWorkingSet(proc);
                    proc.Kill(entireProcessTree: false);
                    proc.WaitForExit(1500);
                    stopped++;
                    freedWs += ws;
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

            lock (_stateLock)
            {
                _suspendedProcessNames.Remove(item.ProcessName);
                _ecoModeProcessNames.Remove(item.ProcessName);
            }

            bool needAdmin = stopped == 0 && skipped > 0 && !ShellHelper.IsRunningAsAdministrator();
            return new ProcessActionResult
            {
                Succeeded = stopped > 0,
                RequiresAdmin = needAdmin,
                ActionTitle = $"Tắt {item.AppDisplayName}",
                AffectedCount = stopped,
                SkippedCount = skipped,
                EstimatedRamSavedBytes = freedWs,
                Message = stopped > 0
                    ? $"Đã tắt {stopped} tiến trình của {item.AppDisplayName} (giải phóng ~{FormatHelper.FormatBytes(freedWs)} RAM)."
                    : needAdmin
                        ? $"Không đủ quyền tắt {item.AppDisplayName} — thử nâng lên quyền Admin."
                        : $"Không thể tắt {item.AppDisplayName} (tiến trình có thể đã đóng hoặc được Windows bảo vệ)."
            };
        }, cancellationToken);
    }

    /// <summary>
    /// Tắt một dịch vụ Windows hay tự bật lại và chuyển chế độ khởi động sang Manual (Theo nhu cầu — chỉ tự bật khi có phần mềm/hệ thống cần!).
    /// </summary>
    public Task<ProcessActionResult> StopAndSetServiceOnDemandAsync(ProcessControlItem item)
    {
        return Task.Run(() =>
        {
            if (item.Kind != ControlItemKind.WindowsService || string.IsNullOrWhiteSpace(item.ServiceName))
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = "Tắt dịch vụ",
                    Message = "Mục được chọn không phải là dịch vụ Windows."
                };
            }

            if (IsProtectedCoreService(item.ServiceName) || item.IsProtectedCore)
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Bảo vệ dịch vụ {item.AppDisplayName}",
                    Message = "Dịch vụ hệ thống cốt lõi được bảo vệ tuyệt đối, không cho phép tắt."
                };
            }

            if (!ShellHelper.IsRunningAsAdministrator())
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    RequiresAdmin = true,
                    ActionTitle = $"Cần quyền Admin cho {item.AppDisplayName}",
                    Message = "Thay đổi dịch vụ Windows sang chế độ 'Theo nhu cầu (Manual)' và dừng dịch vụ yêu cầu quyền Quản trị viên (Admin)."
                };
            }

            return StopAndSetServiceOnDemandInternal(item.ServiceName, item.AppDisplayName);
        });
    }

    /// <summary>
    /// Bật lại dịch vụ (hoặc khôi phục lại chế độ Automatic ban đầu nếu người dùng muốn hoàn tác).
    /// </summary>
    public Task<ProcessActionResult> StartOrRestoreServiceAsync(ProcessControlItem item, bool restoreOriginalAutoMode)
    {
        return Task.Run(() =>
        {
            if (item.Kind != ControlItemKind.WindowsService || string.IsNullOrWhiteSpace(item.ServiceName))
                return new ProcessActionResult { Succeeded = false, ActionTitle = "Bật dịch vụ", Message = "Mục không hợp lệ." };

            if (!ShellHelper.IsRunningAsAdministrator())
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    RequiresAdmin = true,
                    ActionTitle = $"Cần quyền Admin cho {item.AppDisplayName}",
                    Message = "Khởi động hoặc khôi phục dịch vụ Windows yêu cầu quyền Quản trị viên (Admin)."
                };
            }

            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Khôi phục {item.AppDisplayName}",
                    Message = $"Không mở được Service Control Manager (Win32: {Marshal.GetLastWin32Error()})."
                };
            }

            try
            {
                IntPtr svc = OpenServiceW(scm, item.ServiceName, SERVICE_CHANGE_CONFIG | SERVICE_START | SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    return new ProcessActionResult
                    {
                        Succeeded = false,
                        ActionTitle = $"Khôi phục {item.AppDisplayName}",
                        Message = $"Không truy cập được dịch vụ '{item.ServiceName}' (Win32: {Marshal.GetLastWin32Error()})."
                    };
                }

                try
                {
                    if (restoreOriginalAutoMode)
                    {
                        ServiceStartModeKind original = ServiceStartModeKind.Automatic;
                        lock (_stateLock)
                        {
                            if (_serviceOriginalStartModes.TryGetValue(item.ServiceName, out var saved))
                                original = saved;
                        }

                        uint startVal = original == ServiceStartModeKind.Automatic ? SERVICE_AUTO_START : SERVICE_DEMAND_START;
                        ChangeServiceConfigW(svc, SERVICE_NO_CHANGE, startVal, SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null);
                        lock (_stateLock) _serviceOriginalStartModes.Remove(item.ServiceName);
                    }

                    bool started = StartServiceW(svc, 0, IntPtr.Zero);
                    int err = Marshal.GetLastWin32Error();
                    // 1056 = ERROR_SERVICE_ALREADY_RUNNING
                    bool ok = started || err == 1056;

                    return new ProcessActionResult
                    {
                        Succeeded = ok,
                        ActionTitle = restoreOriginalAutoMode ? $"Khôi phục {item.AppDisplayName}" : $"Bật lại {item.AppDisplayName}",
                        AffectedCount = ok ? 1 : 0,
                        Message = ok
                            ? (restoreOriginalAutoMode
                                ? $"Đã khôi phục chế độ khởi động mặc định và bật lại dịch vụ {item.AppDisplayName}."
                                : $"Đã bật lại dịch vụ {item.AppDisplayName}.")
                            : $"Không thể bật dịch vụ {item.AppDisplayName} (mã Win32: {err})."
                    };
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        });
    }

    #region Private Helpers

    private ProcessActionResult StopAndSetServiceOnDemandInternal(string serviceName, string displayName)
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return new ProcessActionResult
            {
                Succeeded = false,
                RequiresAdmin = true,
                ActionTitle = $"Tắt dịch vụ {displayName}",
                Message = $"Không mở được Windows Service Manager (Win32: {Marshal.GetLastWin32Error()})."
            };
        }

        try
        {
            IntPtr svc = OpenServiceW(scm, serviceName, SERVICE_QUERY_CONFIG | SERVICE_CHANGE_CONFIG | SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                return new ProcessActionResult
                {
                    Succeeded = false,
                    ActionTitle = $"Tắt dịch vụ {displayName}",
                    Message = $"Windows hạn chế quyền sửa dịch vụ '{serviceName}' (mã Win32: {Marshal.GetLastWin32Error()})."
                };
            }

            try
            {
                // Lưu lại chế độ khởi động ban đầu để hỗ trợ nút Khôi phục
                var (currentMode, _) = QueryServiceConfigBasic(svc);
                if (currentMode == ServiceStartModeKind.Automatic)
                {
                    lock (_stateLock)
                    {
                        _serviceOriginalStartModes.TryAdd(serviceName, ServiceStartModeKind.Automatic);
                    }
                }

                // Bước 1: Chuyển sang SERVICE_DEMAND_START (Manual — chỉ bật khi có phần mềm/hệ thống cần!)
                bool changedMode = ChangeServiceConfigW(
                    svc,
                    SERVICE_NO_CHANGE,
                    SERVICE_DEMAND_START,
                    SERVICE_NO_CHANGE,
                    null, null, IntPtr.Zero, null, null, null, null);

                // Bước 2: Gửi lệnh dừng dịch vụ nếu đang chạy
                bool stopped = true;
                if (QueryServiceStatus(svc, out var status) && status.dwCurrentState != SERVICE_STOPPED)
                {
                    stopped = ControlService(svc, SERVICE_CONTROL_STOP, out _);
                    int stopErr = Marshal.GetLastWin32Error();
                    if (!stopped && stopErr == 1062) // ERROR_SERVICE_NOT_ACTIVE
                        stopped = true;

                    if (stopped)
                    {
                        var sw = Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 4000)
                        {
                            if (QueryServiceStatus(svc, out var cur) && cur.dwCurrentState == SERVICE_STOPPED)
                                break;
                            Thread.Sleep(120);
                        }
                    }
                }

                bool ok = changedMode || stopped;
                return new ProcessActionResult
                {
                    Succeeded = ok,
                    ActionTitle = $"Tắt & Theo nhu cầu: {displayName}",
                    AffectedCount = ok ? 1 : 0,
                    Message = (changedMode && stopped)
                        ? $"Đã tắt '{displayName}' và chuyển sang chế độ Theo nhu cầu (Manual) — sẽ không tự bật lại cho tới khi có phần mềm hoặc Windows thực sự cần!"
                        : changedMode
                            ? $"Đã chuyển '{displayName}' sang chế độ Theo nhu cầu (Manual) — dịch vụ đang hoàn tất dừng hoặc sẽ không tự bật lại sau lần khởi động tới."
                            : $"Không thể dừng hoặc đổi cấu hình dịch vụ '{serviceName}' (dịch vụ có thể được Windows bảo vệ)."
                };
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private ProcessControlItem BuildProcessGroupItem(
        string procName,
        List<int> pids,
        long wsBytes,
        long privBytes,
        bool hasVisibleWindow,
        string windowTitle,
        bool isProtected,
        bool isCurrent,
        List<ScmServiceSnapshot> backingServices,
        CachedExeMeta meta)
    {
        bool hasKnown = KnownProcesses.TryGetValue(procName, out var known);
        bool isSuspended = IsSuspendedProcessName(procName);
        bool isEco = IsEcoModeProcessName(procName);

        string appName = hasKnown
            ? known!.AppName
            : !string.IsNullOrWhiteSpace(meta.FileDescription)
                ? meta.FileDescription
                : procName;

        string publisher = !string.IsNullOrWhiteSpace(meta.CompanyName)
            ? meta.CompanyName
            : (hasKnown && isProtected ? "Microsoft Windows" : "Không rõ nhà phát hành");

        bool hasAutoService = backingServices.Any(s => s.StartMode == ServiceStartModeKind.Automatic);
        bool likelyAutoRestarts = (hasKnown && known!.LikelyAutoRestarts) || hasAutoService;

        ControlCategory category;
        if (isProtected || (hasKnown && known!.IsProtectedCore))
            category = ControlCategory.ProtectedSystemCore;
        else if (hasAutoService)
            category = ControlCategory.AutoRestartService;
        else if (hasVisibleWindow)
            category = ControlCategory.ActiveWindowApp;
        else
            category = ControlCategory.BackgroundUnused;

        string shortSummary;
        if (hasKnown)
        {
            shortSummary = known!.ShortSummary;
        }
        else if (backingServices.Count > 0)
        {
            shortSummary = $"Chạy nền cho dịch vụ: {string.Join(", ", backingServices.Select(s => s.DisplayName).Take(2))}";
        }
        else if (hasVisibleWindow && !string.IsNullOrWhiteSpace(windowTitle))
        {
            shortSummary = $"Đang mở: {windowTitle}";
        }
        else if (!string.IsNullOrWhiteSpace(meta.FileDescription))
        {
            shortSummary = $"{meta.FileDescription} ({(hasVisibleWindow ? "đang mở" : "chạy ngầm")})";
        }
        else
        {
            shortSummary = hasVisibleWindow ? "Ứng dụng đang mở cửa sổ" : "Tiến trình chạy ngầm không có cửa sổ hiển thị";
        }

        string purpose = hasKnown
            ? known!.Purpose
            : backingServices.Count > 0
                ? $"Tệp thực thi {procName}.exe đang chạy để phục vụ dịch vụ Windows '{string.Join(", ", backingServices.Select(s => s.DisplayName))}'." +
                  (string.IsNullOrWhiteSpace(backingServices[0].WindowsDescription) ? "" : $"\n\nMô tả hệ thống: {backingServices[0].WindowsDescription}")
                : !string.IsNullOrWhiteSpace(meta.FileDescription)
                    ? $"Ứng dụng '{meta.FileDescription}' (nhà phát hành: {publisher}), tệp chạy {procName}.exe." +
                      (hasVisibleWindow ? " Hiện đang mở cửa sổ trên màn hình." : " Hiện đang chạy ngầm ở chế độ nền (không có cửa sổ hiển thị).")
                    : $"Tiến trình {procName}.exe đang hoạt động ở chế độ {(hasVisibleWindow ? "có cửa sổ" : "chạy ngầm")}. Bạn có thể bấm 'Mở vị trí tệp' để kiểm tra thư mục cài đặt gốc của phần mềm.";

        string autoRestartNote;
        if (backingServices.Count > 0)
        {
            var svcNames = string.Join(", ", backingServices.Select(s => $"{s.ServiceName} ({(s.StartMode == ServiceStartModeKind.Automatic ? "Tự động" : "Theo nhu cầu")})"));
            autoRestartNote = $"⚠ Tiến trình này gắn với dịch vụ Windows: {svcNames}. Nếu chỉ tắt tiến trình đơn lẻ, Windows có thể tự bật lại ngay. Bấm 'Tắt' (hoặc xử lý ở mục Dịch vụ) để chuyển sang chế độ Theo nhu cầu (Manual) — chỉ tự bật lại khi có phần mềm cần đến.";
        }
        else if (hasKnown)
        {
            autoRestartNote = known!.AutoRestartNote;
        }
        else if (pids.Count >= 2)
        {
            autoRestartNote = $"Đang có {pids.Count} tiến trình con trùng tên ({procName}.exe). Dùng nút 'Gộp RAM & Ngủ chờ (Eco)' để gom gọn toàn bộ về mức CPU/RAM tối thiểu — ứng dụng sẽ tự phản hồi ngay khi bạn hoặc phần mềm khác cần đến.";
        }
        else
        {
            autoRestartNote = hasVisibleWindow
                ? "Ứng dụng người dùng thông thường — không tự bật lại sau khi bạn đóng hẳn."
                : "Tiến trình chạy ngầm; nếu thuộc trình cập nhật hoặc ứng dụng khởi động cùng Windows, nó có thể mở lại sau khi khởi động lại máy.";
        }

        string impact = hasKnown
            ? known!.Impact
            : isProtected
                ? "Tiến trình hệ thống quan trọng — ManagerPC khóa thao tác tắt để bảo vệ Windows."
                : hasVisibleWindow
                    ? "Ứng dụng đang có cửa sổ mở — hãy lưu dữ liệu trước khi bấm Tắt, hoặc dùng 'Tạm dừng' / 'Gộp RAM & Ngủ chờ' để giữ nguyên toàn bộ phiên làm việc."
                    : "Đang chạy ngầm không có cửa sổ mở — an toàn để dùng 'Gộp RAM & Ngủ chờ', 'Tạm dừng' hoặc 'Tắt' nếu bạn hiện không dùng phần mềm này.";

        return new ProcessControlItem
        {
            Id = $"proc:{procName}",
            Kind = ControlItemKind.ProcessGroup,
            Category = category,
            AppDisplayName = appName,
            ExecutableOrServiceName = $"{procName}.exe",
            ProcessName = procName,
            ServiceName = backingServices.FirstOrDefault()?.ServiceName ?? string.Empty,
            BackingServiceNames = backingServices.Select(s => s.ServiceName).ToList(),
            ProcessIds = pids,
            ExecutablePath = meta.FullPath,
            Publisher = publisher,
            WindowTitleHint = windowTitle,
            WorkingSetBytes = wsBytes,
            PrivateBytes = privBytes,
            HasVisibleWindow = hasVisibleWindow,
            IsProtectedCore = isProtected || (hasKnown && known!.IsProtectedCore),
            IsCurrentApp = isCurrent,
            LikelyAutoRestarts = likelyAutoRestarts,
            RequiresAdminToStopOrChange = backingServices.Count > 0,
            IsSuspended = isSuspended,
            IsEcoMode = isEco,
            ShortSummary = shortSummary,
            PurposeExplanation = purpose,
            AutoRestartExplanation = autoRestartNote,
            ActionImpactExplanation = impact
        };
    }

    private ProcessControlItem BuildWindowsServiceItem(ScmServiceSnapshot svc, long estimatedRamBytes)
    {
        bool isCurated = CuratedOptionalServices.TryGetValue(svc.ServiceName, out var info);
        bool isRunning = svc.CurrentState == SERVICE_RUNNING;
        bool convertedInSession;
        lock (_stateLock) convertedInSession = _serviceOriginalStartModes.ContainsKey(svc.ServiceName);

        string exePath = ExtractExecutablePathFromCommandLine(svc.BinaryPath);
        string exeFile = string.IsNullOrWhiteSpace(exePath) ? svc.ServiceName : Path.GetFileName(exePath);
        string publisher = isCurated ? "Microsoft Windows (Dịch vụ tùy chọn)" : ResolvePublisherFromPath(exePath);

        string appName = isCurated ? info!.FriendlyName : svc.DisplayName;
        string shortSummary = isCurated
            ? info!.ShortSummary
            : $"Dịch vụ nền bên thứ ba ({exeFile})";

        string purpose = isCurated
            ? info!.Purpose
            : !string.IsNullOrWhiteSpace(svc.WindowsDescription)
                ? $"{svc.WindowsDescription}\n\nTệp chạy: {exePath}"
                : $"Dịch vụ chạy nền '{svc.DisplayName}' thuộc tệp {exePath}.";

        string autoRestartNote = isCurated
            ? info!.AutoRestartNote
            : svc.StartMode == ServiceStartModeKind.Automatic
                ? "Dịch vụ này đang ở chế độ 'Tự động bật cùng Windows (Automatic)' nên tắt tay hoặc dọn xong vẫn tự khởi động lại. Bấm 'Tắt & Theo nhu cầu (Manual)' để giữ tắt hoàn toàn cho đến khi phần mềm gốc cần dùng đến mới tự bật lại."
                : "Dịch vụ đã ở chế độ Theo nhu cầu (Manual) — chỉ chạy khi có phần mềm hoặc hệ thống thực sự gọi đến.";

        string impact = isCurated
            ? info!.Impact
            : "Tắt và chuyển sang 'Theo nhu cầu (Manual)' không xóa phần mềm; khi nào bạn mở lại ứng dụng của hãng đó, dịch vụ có thể tự khởi chạy theo nhu cầu hoặc bạn bấm 'Khôi phục' bất cứ lúc nào.";

        return new ProcessControlItem
        {
            Id = $"svc:{svc.ServiceName}",
            Kind = ControlItemKind.WindowsService,
            Category = ControlCategory.AutoRestartService,
            AppDisplayName = appName,
            ExecutableOrServiceName = $"Dịch vụ: {svc.ServiceName}",
            ServiceName = svc.ServiceName,
            ProcessName = Path.GetFileNameWithoutExtension(exeFile),
            ProcessIds = svc.ProcessId > 0 ? new List<int> { svc.ProcessId } : new List<int>(),
            ExecutablePath = exePath,
            Publisher = publisher,
            WorkingSetBytes = estimatedRamBytes,
            IsProtectedCore = IsProtectedCoreService(svc.ServiceName),
            LikelyAutoRestarts = svc.StartMode == ServiceStartModeKind.Automatic,
            RequiresAdminToStopOrChange = true,
            IsServiceRunning = isRunning,
            ServiceStartMode = svc.StartMode,
            WasConvertedToOnDemandBySession = convertedInSession,
            ShortSummary = shortSummary,
            PurposeExplanation = purpose,
            AutoRestartExplanation = autoRestartNote,
            ActionImpactExplanation = impact
        };
    }

    private bool ShouldIncludeServiceInManager(ScmServiceSnapshot svc)
    {
        if (IsProtectedCoreService(svc.ServiceName)) return false;

        // Luôn hiển thị các dịch vụ tùy chọn phổ biến trong danh sách đã tuyển chọn (nếu tồn tại trên máy)
        if (CuratedOptionalServices.ContainsKey(svc.ServiceName))
            return true;

        // Hoặc các dịch vụ bên thứ ba đang chạy / chế độ Tự động (không nằm trong C:\Windows\System32)
        // — đây là nhóm dịch vụ updater/helper (Google, Edge, Adobe, Razer, Asus, MSI, Steam...) rất hay tự bật lại!
        bool convertedInSession;
        lock (_stateLock) convertedInSession = _serviceOriginalStartModes.ContainsKey(svc.ServiceName);

        if (!convertedInSession && svc.CurrentState != SERVICE_RUNNING && svc.StartMode != ServiceStartModeKind.Automatic)
            return false;

        string exePath = ExtractExecutablePathFromCommandLine(svc.BinaryPath);
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (exePath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
            return false; // Không đụng dịch vụ Windows lõi ngoài danh sách CuratedOptionalServices

        // Tránh chạm tới các dịch vụ bảo mật/antivirus/anti-cheat của bên thứ ba
        string lower = (svc.ServiceName + " " + svc.DisplayName + " " + exePath).ToLowerInvariant();
        string[] securityKeywords = { "defender", "antivirus", "kaspersky", "bitdefender", "avast", "avg", "eset", "malwarebytes", "vanguard", "anticheat", "battleye", "faceit" };
        if (securityKeywords.Any(k => lower.Contains(k)))
            return false;

        return true;
    }

    private List<ScmServiceSnapshot> EnumerateWindowsServices()
    {
        var list = new List<ScmServiceSnapshot>();
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ENUMERATE_SERVICE | SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return list;

        try
        {
            uint resumeHandle = 0;
            EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL,
                IntPtr.Zero, 0, out uint bytesNeeded, out _, ref resumeHandle, null);

            if (bytesNeeded == 0) return list;

            uint allocSize = bytesNeeded + 4096;
            IntPtr buffer = Marshal.AllocHGlobal((int)allocSize);
            try
            {
                resumeHandle = 0;
                if (!EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL,
                        buffer, allocSize, out _, out uint servicesReturned, ref resumeHandle, null))
                {
                    return list;
                }

                int structSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
                for (int i = 0; i < servicesReturned; i++)
                {
                    IntPtr itemPtr = IntPtr.Add(buffer, i * structSize);
                    var entry = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(itemPtr);
                    string svcName = Marshal.PtrToStringUni(entry.lpServiceName) ?? string.Empty;
                    string dispName = Marshal.PtrToStringUni(entry.lpDisplayName) ?? svcName;
                    if (string.IsNullOrWhiteSpace(svcName)) continue;

                    uint state = entry.ServiceStatusProcess.dwCurrentState;
                    int pid = (int)entry.ServiceStatusProcess.dwProcessId;

                    // Chỉ gọi QueryServiceConfig cho các dịch vụ đang chạy, dịch vụ thuộc CuratedOptionalServices,
                    // hoặc dịch vụ đã thay đổi trong phiên (tránh mở thừa hàng trăm dịch vụ Windows đang tắt)
                    bool shouldQueryConfig = state == SERVICE_RUNNING || CuratedOptionalServices.ContainsKey(svcName);
                    if (!shouldQueryConfig)
                    {
                        lock (_stateLock) shouldQueryConfig = _serviceOriginalStartModes.ContainsKey(svcName);
                    }

                    ServiceStartModeKind startMode = ServiceStartModeKind.Unknown;
                    string binPath = string.Empty;
                    string desc = string.Empty;

                    if (shouldQueryConfig)
                    {
                        IntPtr hSvc = OpenServiceW(scm, svcName, SERVICE_QUERY_CONFIG);
                        if (hSvc != IntPtr.Zero)
                        {
                            try
                            {
                                (startMode, binPath) = QueryServiceConfigBasic(hSvc);
                                if (!CuratedOptionalServices.ContainsKey(svcName))
                                {
                                    desc = _serviceDescriptionCache.GetOrAdd(svcName, _ => QueryServiceDescription(hSvc));
                                }
                            }
                            finally
                            {
                                CloseServiceHandle(hSvc);
                            }
                        }
                    }

                    list.Add(new ScmServiceSnapshot(svcName, dispName, state, pid, startMode, binPath, desc));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch { }
        finally
        {
            CloseServiceHandle(scm);
        }

        return list;
    }

    private static (ServiceStartModeKind StartMode, string BinaryPath) QueryServiceConfigBasic(IntPtr hService)
    {
        QueryServiceConfigW(hService, IntPtr.Zero, 0, out uint needed);
        if (needed == 0) return (ServiceStartModeKind.Unknown, string.Empty);

        IntPtr ptr = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!QueryServiceConfigW(hService, ptr, needed, out _))
                return (ServiceStartModeKind.Unknown, string.Empty);

            var cfg = Marshal.PtrToStructure<QUERY_SERVICE_CONFIG>(ptr);
            var mode = cfg.dwStartType switch
            {
                SERVICE_AUTO_START => ServiceStartModeKind.Automatic,
                SERVICE_DEMAND_START => ServiceStartModeKind.Manual,
                SERVICE_DISABLED => ServiceStartModeKind.Disabled,
                _ => ServiceStartModeKind.Unknown
            };
            string binPath = Marshal.PtrToStringUni(cfg.lpBinaryPathName) ?? string.Empty;
            return (mode, binPath);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static string QueryServiceDescription(IntPtr hService)
    {
        QueryServiceConfig2W(hService, SERVICE_CONFIG_DESCRIPTION, IntPtr.Zero, 0, out uint needed);
        if (needed == 0 || needed > 32768) return string.Empty;

        IntPtr ptr = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!QueryServiceConfig2W(hService, SERVICE_CONFIG_DESCRIPTION, ptr, needed, out _))
                return string.Empty;

            var desc = Marshal.PtrToStructure<SERVICE_DESCRIPTION>(ptr);
            return Marshal.PtrToStringUni(desc.lpDescription)?.Trim() ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private Dictionary<int, string> GetVisibleWindowsByPid()
    {
        var map = new Dictionary<int, string>();
        var sb = new StringBuilder(256);
        try
        {
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                int len = GetWindowTextLengthW(hWnd);
                if (len <= 0) return true;

                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == 0 || map.ContainsKey((int)pid)) return true;

                sb.Clear();
                GetWindowTextW(hWnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(title))
                {
                    map[(int)pid] = title;
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return map;
    }

    private CachedExeMeta GetOrResolveProcessMeta(string processName, List<int> pids)
    {
        if (_exeMetaCache.TryGetValue(processName, out var cached))
            return cached;

        string fullPath = string.Empty;
        foreach (var pid in pids.Take(3))
        {
            fullPath = TryGetProcessExecutablePath(pid);
            if (!string.IsNullOrEmpty(fullPath)) break;
        }

        string desc = string.Empty;
        string company = string.Empty;
        if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
        {
            try
            {
                var ver = FileVersionInfo.GetVersionInfo(fullPath);
                desc = ver.FileDescription?.Trim() ?? string.Empty;
                company = ver.CompanyName?.Trim() ?? string.Empty;
            }
            catch { }
        }

        var meta = new CachedExeMeta(fullPath, desc, company);
        if (!string.IsNullOrEmpty(fullPath))
            _exeMetaCache[processName] = meta;
        return meta;
    }

    private static string TryGetProcessExecutablePath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return string.Empty;
        try
        {
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            if (QueryFullProcessImageNameW(handle, 0, buf, ref size) && size > 0)
                return new string(buf, 0, (int)size);
        }
        catch { }
        finally
        {
            CloseHandle(handle);
        }
        return string.Empty;
    }

    private string ResolvePublisherFromPath(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return "Phần mềm bên thứ ba";

        try
        {
            var ver = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(ver.CompanyName))
                return ver.CompanyName.Trim();
        }
        catch { }
        return "Phần mềm bên thứ ba";
    }

    public static string ExtractExecutablePathFromCommandLine(string rawCmd)
    {
        if (string.IsNullOrWhiteSpace(rawCmd)) return string.Empty;
        string trimmed = rawCmd.Trim();

        string candidate;
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            candidate = endQuote > 1 ? trimmed[1..endQuote] : trimmed.Trim('"');
        }
        else
        {
            int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
                candidate = trimmed[..(exeIdx + 4)];
            else
                candidate = trimmed.Split(' ', 2)[0];
        }

        candidate = Environment.ExpandEnvironmentVariables(candidate);
        if (candidate.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            candidate = Path.Combine(winDir, candidate[@"\SystemRoot\".Length..]);
        }

        return candidate;
    }

    private void CleanupExitedTracking(IEnumerable<string> activeProcessNames)
    {
        var activeSet = new HashSet<string>(activeProcessNames, StringComparer.OrdinalIgnoreCase);
        lock (_stateLock)
        {
            _suspendedProcessNames.RemoveWhere(n => !activeSet.Contains(n));
            _ecoModeProcessNames.RemoveWhere(n => !activeSet.Contains(n));
        }
    }

    private bool IsSuspendedProcessName(string processName)
    {
        lock (_stateLock) return _suspendedProcessNames.Contains(processName);
    }

    private bool IsEcoModeProcessName(string processName)
    {
        lock (_stateLock) return _ecoModeProcessNames.Contains(processName);
    }

    private static long SafeGetWorkingSet(Process proc)
    {
        try { return Math.Max(0, proc.WorkingSet64); }
        catch { return 0; }
    }

    private static long SafeGetPrivateBytes(Process proc)
    {
        try { return Math.Max(0, proc.PrivateMemorySize64); }
        catch { return 0; }
    }

    #endregion
}
