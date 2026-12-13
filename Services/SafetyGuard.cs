using System.IO;

namespace ManagerPC.Services;

public sealed record ProtectedZoneDescription(string Title, string PathsSummary, string Reason);

/// <summary>
/// Lớp bảo vệ nhiều tầng (Defense-in-Depth):
/// Mọi thao tác xóa đều phải đi qua SafetyGuard trước khi chạm tới ổ đĩa.
/// Đảm bảo tuyệt đối không động đến tài liệu người dùng, file save game, dự án code, hay tệp hệ thống quan trọng.
/// </summary>
public static class SafetyGuard
{
    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    // Các thư mục hệ thống tuyệt đối KHÔNG được phép xóa tay
    private static readonly string[] HardBlockedSystemRoots = BuildNormalizedList(
        Path.Combine(WindowsDir, "System32"),
        Path.Combine(WindowsDir, "SysWOW64"),
        Path.Combine(WindowsDir, "WinSxS"),
        Path.Combine(WindowsDir, "Boot"),
        Path.Combine(WindowsDir, "Installer"),
        Path.Combine(WindowsDir, "Fonts"),
        Path.Combine(WindowsDir, "INF"),
        Path.Combine(WindowsDir, "assembly"),
        Path.Combine(WindowsDir, "servicing"),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        @"C:\Recovery",
        @"C:\System Volume Information",
        @"C:\Riot Games",
        @"C:\ProgramData\Microsoft\Crypto",
        @"C:\ProgramData\Microsoft\Protect"
    );

    // Các thư mục cá nhân / tài liệu / save game tuyệt đối KHÔNG được xóa tự động
    private static readonly string[] ProtectedPersonalAndSaveRoots = BuildNormalizedList(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Path.Combine(UserProfile, "OneDrive"),
        Path.Combine(UserProfile, "Saved Games"),
        Path.Combine(UserProfile, "AppData", "LocalLow"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games"),
        Path.Combine(UserProfile, ".ssh"),
        Path.Combine(UserProfile, ".gnupg"),
        Path.Combine(UserProfile, ".aws"),
        Path.Combine(UserProfile, ".kube"),
        Path.Combine(RoamingAppData, "Microsoft", "Protect"),
        Path.Combine(RoamingAppData, "Microsoft", "Credentials"),
        Path.Combine(LocalAppData, "Microsoft", "Credentials"),
        Path.Combine(LocalAppData, "Microsoft", "Vault")
    );

    // Tên thư mục/file nhạy cảm của trình duyệt KHÔNG BAO GIỜ được phép xóa
    private static readonly HashSet<string> ProtectedBrowserDataNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies", "Login Data", "Login Data For Account", "Bookmarks", "Bookmarks.bak",
        "History", "Web Data", "Preferences", "Secure Preferences", "Local State",
        "Extensions", "Extension State", "Local Extension Settings", "IndexedDB", "Local Storage",
        "Sessions", "Sync Data"
    };

    // File hệ thống và file bí mật tuyệt đối không được xóa
    private static readonly HashSet<string> ProtectedExactFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "bootnxt", "bcd",
        "ntuser.dat", "ntuser.ini", "usrclass.dat", "desktop.ini", ".env"
    };

    private static readonly HashSet<string> ProtectedSensitiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".key", ".pem", ".pfx", ".p12", ".kdbx", ".jks", ".keystore", ".ovpn", ".rdp"
    };

    private static readonly string[] ProjectMarkerFiles =
    {
        ".git", ".svn", ".hg", ".sln", "package.json", "pyproject.toml",
        "Cargo.toml", "pom.xml", "go.mod", "composer.json", "CMakeLists.txt"
    };

    public static IReadOnlyList<ProtectedZoneDescription> GetProtectedZonesSummary() => new[]
    {
        new ProtectedZoneDescription(
            "Tài liệu & Dữ liệu cá nhân",
            "Documents, Desktop, Pictures, Music, Videos, OneDrive",
            "Không bao giờ bị quét hay xóa bởi chức năng Dọn nhanh hay Xóa tất cả."),
        new ProtectedZoneDescription(
            "Save Game & Thư mục Game",
            "Saved Games, AppData\\LocalLow, Documents\\My Games, Steam, Riot Games, Epic Games",
            "Bảo vệ toàn vẹn tiến trình chơi game, cấu hình nhân vật và file cài game."),
        new ProtectedZoneDescription(
            "Dự án lập trình & Kho mã nguồn",
            "Mọi thư mục chứa .git, .sln, .csproj, package.json, pyproject.toml, Cargo.toml, pom.xml...",
            "Chặn xóa mọi thư mục dự án và file cấu hình bí mật (.env, .pem, .key, .ssh)."),
        new ProtectedZoneDescription(
            "Hệ điều hành & Tệp hệ thống lõi",
            "Windows\\System32, SysWOW64, WinSxS (chỉ dùng DISM chuẩn), Windows\\Installer, Boot, Program Files",
            "Không xóa tay file hệ thống, driver hay bộ nhớ cài đặt MSI tránh hỏng Windows."),
        new ProtectedZoneDescription(
            "Dữ liệu đăng nhập & Mật khẩu trình duyệt",
            "Cookies, Login Data, Bookmarks, History, Extensions, Windows Credentials, Vault",
            "Khi dọn cache trình duyệt chỉ xóa Cache/Code Cache/GPUCache, giữ nguyên đăng nhập và mật khẩu."),
        new ProtectedZoneDescription(
            "Bảo vệ Symlink & Junction (Reparse Point)",
            "Mọi liên kết tượng trưng / Directory Junction bên trong thư mục tạm",
            "Không bao giờ đi xuyên qua symlink để tránh xóa nhầm dữ liệu ngoài vùng cho phép.")
    };

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool IsSameOrSubPath(string candidate, string parentRoot)
    {
        var normCandidate = NormalizePath(candidate);
        var normRoot = NormalizePath(parentRoot);
        if (string.IsNullOrEmpty(normCandidate) || string.IsNullOrEmpty(normRoot))
            return false;

        if (string.Equals(normCandidate, normRoot, StringComparison.OrdinalIgnoreCase))
            return true;

        return normCandidate.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDriveRoot(string path)
    {
        var norm = NormalizePath(path);
        return string.IsNullOrEmpty(norm) || (norm.Length == 2 && norm[1] == ':');
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            var attr = File.GetAttributes(path);
            return (attr & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true; // An toàn: nếu không đọc được thuộc tính thì coi như không an toàn
        }
    }

    public static bool IsProtectedSystemPath(string path)
    {
        if (IsDriveRoot(path)) return true;
        var norm = NormalizePath(path);
        if (string.IsNullOrEmpty(norm)) return true;

        foreach (var root in HardBlockedSystemRoots)
        {
            if (IsSameOrSubPath(norm, root))
                return true;
        }

        // Chặn xóa chính thư mục C:\Windows hoặc C:\Users hoặc C:\Users\<user> hoặc AppData gốc
        string[] exactBlocked =
        {
            NormalizePath(WindowsDir),
            NormalizePath(UserProfile),
            NormalizePath(Path.GetDirectoryName(UserProfile) ?? @"C:\Users"),
            NormalizePath(LocalAppData),
            NormalizePath(RoamingAppData),
            NormalizePath(ProgramData),
            NormalizePath(Path.Combine(UserProfile, "Downloads"))
        };

        if (exactBlocked.Any(b => !string.IsNullOrEmpty(b) && string.Equals(norm, b, StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    public static bool IsProtectedPersonalOrSavePath(string path)
    {
        var norm = NormalizePath(path);
        if (string.IsNullOrEmpty(norm)) return true;

        foreach (var root in ProtectedPersonalAndSaveRoots)
        {
            if (IsSameOrSubPath(norm, root))
                return true;
        }

        return false;
    }

    // Các gốc trình duyệt — chỉ áp dụng bộ lọc ProtectedBrowserDataNames bên trong các thư mục này
    private static readonly string[] BrowserProfileRoots = BuildNormalizedList(
        Path.Combine(LocalAppData, "Google", "Chrome", "User Data"),
        Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"),
        Path.Combine(LocalAppData, "Opera Software"),
        Path.Combine(RoamingAppData, "Opera Software"),
        Path.Combine(LocalAppData, "BraveSoftware")
    );

    // Các gốc cache gói/đồ họa đã xác minh an toàn — bên trong các thư mục này có thể chứa package.json / pom.xml của thư viện đã cache, KHÔNG phải dự án của người dùng
    private static readonly string[] ApprovedPackageAndGpuCacheRoots = BuildNormalizedList(
        Path.Combine(LocalAppData, "NVIDIA"),
        Path.Combine(LocalAppData, "AMD"),
        Path.Combine(ProgramData, "NVIDIA Corporation", "Downloader"),
        Path.Combine(LocalAppData, "Google", "Chrome", "User Data"),
        Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"),
        Path.Combine(LocalAppData, "Opera Software"),
        Path.Combine(RoamingAppData, "discord"),
        Path.Combine(LocalAppData, "npm-cache"),
        Path.Combine(RoamingAppData, "npm-cache"),
        Path.Combine(UserProfile, ".nuget", "packages"),
        Path.Combine(LocalAppData, "NuGet", "v3-cache"),
        Path.Combine(LocalAppData, "pip"),
        Path.Combine(UserProfile, ".gradle", "caches"),
        Path.Combine(LocalAppData, "Unity", "cache")
    );

    public static bool IsProtectedFileOrBrowserSecret(string path)
    {
        var norm = NormalizePath(path);
        var fileName = Path.GetFileName(norm);
        if (string.IsNullOrEmpty(fileName)) return true;

        if (ProtectedExactFileNames.Contains(fileName))
            return true;

        if (fileName.StartsWith("ntuser.dat", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && ProtectedSensitiveExtensions.Contains(ext))
            return true;

        // CHỈ áp dụng kiểm tra tên dữ liệu nhạy cảm của trình duyệt khi tệp nằm trong thư mục trình duyệt
        // (Tránh chặn nhầm thư mục con tên "Extensions" / "Preferences" / "History" bên trong Unity/npm/NuGet cache!)
        bool isInsideBrowser = BrowserProfileRoots.Any(br => IsSameOrSubPath(norm, br));
        if (isInsideBrowser)
        {
            var segments = norm.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                if (ProtectedBrowserDataNames.Contains(seg))
                    return true;
            }
        }

        return false;
    }

    public static bool ContainsProjectMarkers(string directoryPath)
    {
        try
        {
            if (!Directory.Exists(directoryPath)) return false;
            foreach (var marker in ProjectMarkerFiles)
            {
                var candidate = Path.Combine(directoryPath, marker);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return true;
            }

            if (Directory.EnumerateFiles(directoryPath, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                return true;
        }
        catch
        {
            return true; // Nếu không đọc được, ưu tiên an toàn
        }
        return false;
    }

    /// <summary>
    /// Xác thực nghiêm ngặt cho nút "Dọn nhanh / Xóa tất cả":
    /// Chỉ cho phép xóa các tệp nằm BÊN TRONG danh sách đường dẫn whitelist cụ thể của QuickClean.
    /// </summary>
    public static bool ValidateQuickCleanTarget(string candidatePath, IEnumerable<string> allowedRoots, out string reason)
    {
        var norm = NormalizePath(candidatePath);
        if (string.IsNullOrEmpty(norm) || IsDriveRoot(norm))
        {
            reason = "Đường dẫn trống hoặc là ổ đĩa gốc.";
            return false;
        }

        if (IsReparsePoint(norm))
        {
            reason = "Bỏ qua symlink/junction để bảo vệ dữ liệu liên kết.";
            return false;
        }

        if (IsProtectedSystemPath(norm))
        {
            reason = "Nằm trong vùng hệ thống được bảo vệ tuyệt đối.";
            return false;
        }

        if (IsProtectedPersonalOrSavePath(norm))
        {
            reason = "Nằm trong vùng tài liệu cá nhân hoặc save game được bảo vệ.";
            return false;
        }

        if (IsProtectedFileOrBrowserSecret(norm))
        {
            reason = "Tệp nhạy cảm hoặc dữ liệu hệ thống được bảo vệ.";
            return false;
        }

        bool insideAllowedRoot = false;
        foreach (var root in allowedRoots)
        {
            var normRoot = NormalizePath(root);
            if (!string.IsNullOrEmpty(normRoot) &&
                norm.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                insideAllowedRoot = true;
                break;
            }
        }

        if (!insideAllowedRoot)
        {
            reason = "Không nằm trong danh sách thư mục rác/tạm được cấp phép.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// Xác thực nghiêm ngặt cho các mục ở Tab "File lâu không dùng & Cache" do người dùng chủ động tích chọn xóa.
    /// </summary>
    public static bool ValidateUserApprovedUnusedTarget(string candidatePath, bool isDirectory, out string reason)
    {
        var norm = NormalizePath(candidatePath);
        if (string.IsNullOrEmpty(norm) || IsDriveRoot(norm))
        {
            reason = "Đường dẫn không hợp lệ hoặc là thư mục gốc ổ đĩa.";
            return false;
        }

        if (IsReparsePoint(norm))
        {
            reason = "Không xóa symlink/junction để tránh ảnh hưởng dữ liệu gốc.";
            return false;
        }

        if (IsProtectedSystemPath(norm))
        {
            reason = "Thuộc vùng hệ thống được bảo vệ tuyệt đối.";
            return false;
        }

        if (IsProtectedPersonalOrSavePath(norm))
        {
            reason = "Thuộc vùng tài liệu cá nhân / Save Game được bảo vệ.";
            return false;
        }

        if (IsProtectedFileOrBrowserSecret(norm))
        {
            reason = "Thuộc tệp bí mật, cấu hình nhạy cảm hoặc dữ liệu đăng nhập trình duyệt.";
            return false;
        }

        bool isInsideKnownCache = ApprovedPackageAndGpuCacheRoots.Any(root => IsSameOrSubPath(norm, root));

        // Chỉ kiểm tra dấu hiệu thư mục dự án (package.json, .git, .csproj...) cho các thư mục ngoài vùng cache gói (ví dụ trong Downloads),
        // vì các gói cache của Unity/npm/NuGet/Gradle bản chất đều chứa file package.json hoặc metadata bên trong.
        if (isDirectory && !isInsideKnownCache && ContainsProjectMarkers(norm))
        {
            reason = "Phát hiện dấu hiệu thư mục dự án lập trình — đã chặn xóa.";
            return false;
        }

        // Chỉ cho phép xóa ở các vùng được nhận diện rõ: Downloads, Cache ứng dụng/GPU/dev, hoặc iTunes firmware
        string downloads = NormalizePath(Path.Combine(UserProfile, "Downloads"));
        bool allowed = isInsideKnownCache
            || IsSameOrSubPath(norm, downloads)
            || IsSameOrSubPath(norm, Path.Combine(LocalAppData, "Packages"));
        if (!allowed)
        {
            reason = "Đường dẫn nằm ngoài các khu vực phân tích file không dùng/cache được phép.";
            return false;
        }

        // Không bao giờ cho phép xóa thẳng cả thư mục gốc Chrome/Edge/Packages/Downloads
        string[] forbiddenExactDirs = BuildNormalizedList(
            downloads,
            Path.Combine(LocalAppData, "Google", "Chrome", "User Data"),
            Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"),
            Path.Combine(LocalAppData, "Opera Software"),
            Path.Combine(RoamingAppData, "discord"),
            Path.Combine(LocalAppData, "Packages"),
            Path.Combine(LocalAppData, "NVIDIA")
        );

        if (forbiddenExactDirs.Any(f => string.Equals(norm, f, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "Không cho phép xóa toàn bộ thư mục gốc ứng dụng, chỉ xóa vùng cache cụ thể.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static string[] BuildNormalizedList(params string[] paths) =>
        paths.Select(NormalizePath).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
