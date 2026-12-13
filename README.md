# ⚡ ManagerPC — Ứng dụng Kiểm soát File Rác, Tệp Tạm & Tối ưu RAM Windows

**ManagerPC** là ứng dụng desktop Windows gọn nhẹ (.NET 8 WPF, không dùng thư viện bên thứ ba nặng nề) giúp bạn kiểm soát, xem trước và dọn dẹp an toàn các **thư mục rác**, **tệp tạm**, **bản cập nhật Windows cũ**, **giải phóng dung lượng RAM trực tiếp**, đồng thời **phân tích và giải thích rõ công dụng** các tệp lâu không dùng / cache nặng để bạn chủ động quyết định xóa hay giữ.

---

## Tính năng nổi bật

### 1. Dọn nhanh với 1 nút `⚡ Xóa tất cả` (Minh bạch & An toàn tuyệt đối)
Nút **`Xóa tất cả`** **chỉ** xử lý đúng 3 nhóm an toàn:
* **Thư mục rác:** Thùng rác Windows (`Recycle Bin`), Báo cáo lỗi Windows (`WER`), tệp Dump lỗi ứng dụng (`CrashDumps`, `Minidump`).
* **Tệp tạm:** Tệp tạm người dùng (`%TEMP%`), Tệp tạm hệ thống (`C:\Windows\Temp`), Bộ đệm hình thu nhỏ (`thumbcache_*.db`), DirectX Shader tạm của Windows (`D3DSCache`), Tệp tạm mạng (`INetCache`).
* **Bản cập nhật Windows cũ:** Bộ nhớ đệm tải xuống Windows Update (`SoftwareDistribution\Download` — tự tạm dừng và bật lại dịch vụ `wuauserv`/`bits` an toàn), Cache `Delivery Optimization`, thư mục `Windows.old` (nếu có) và tùy chọn chạy lệnh chuẩn Microsoft `DISM /StartComponentCleanup` cho WinSxS.

**Minh bạch trước khi xóa:**
* Bấm **`👁 Xem file`** trên bất kỳ hạng mục nào để xem danh sách tệp cụ thể (tên, dung lượng, ngày cập nhật, đường dẫn đầy đủ, có ô tìm kiếm và mở thư mục).
* Trước khi xóa luôn hiện **hộp thoại xác nhận chi tiết** liệt kê rõ các hạng mục/tệp sẽ xóa và ước tính dung lượng giải phóng.

### 2. Giải phóng dung lượng RAM trực tiếp & An toàn (`⚡ Giải phóng RAM`)
* **Theo dõi RAM thời gian thực** (cập nhật mỗi 2 giây) ngay trên thẻ Dashboard trên cùng và tab **`⚡ Giải phóng RAM`**: hiển thị RAM đang dùng (`In Use`), khả dụng (`Available`), bộ đệm chờ (`Standby / Cache`), và bộ nhớ cam kết (`Commit`).
* **Giải phóng 1-click không đóng ứng dụng:**
  * **Thu gọn Working Set tiến trình (`EmptyWorkingSet`):** Hoạt động ngay cả ở quyền người dùng thường, đẩy các trang RAM nhàn rỗi của ứng dụng (Chrome, Edge, VS Code, Game...) ra khỏi bộ nhớ đang dùng mà **không đóng ứng dụng** hay làm mất dữ liệu đang mở.
  * **Tối ưu nâng cao khi có quyền Admin:** Dọn `Low-Priority Standby List`, gộp trang RAM trùng lặp (`Memory Combining`), thu gọn `System File Cache`, và tùy chọn nâng cao **Xả sâu Standby & Modified List** trước khi chơi game nặng/render.
* **Thu gọn theo từng ứng dụng:** Liệt kê Top ứng dụng tốn RAM nhất (gom nhóm theo tên ứng dụng) kèm nút **`⚡ Thu gọn`** riêng cho từng app, đồng thời tự động bảo vệ các tiến trình hệ thống nhạy cảm (`dwm`, `audiodg`, `lsass`, `System`...).
* **Tự động giải phóng RAM (Auto-Optimize):** Tùy chọn tự động tối ưu khi RAM vượt ngưỡng **75% / 80% / 85% / 90%** (có giãn cách tối thiểu 60 giây).

### 3. Quản lý Tiến trình chạy ngầm, Trùng lặp & Dịch vụ hay tự bật lại (`🧩 Tiến trình & Dịch vụ`)
* **Giải thích rõ ràng từng file / ứng dụng / dịch vụ:** Khi bấm vào bất kỳ mục nào, khung bên phải luôn hiển thị tên ứng dụng, tên file `.exe`/dịch vụ, nhà phát hành, đường dẫn đầy đủ (`📂 Mở vị trí tệp`) cùng 3 khung giải thích tiếng Việt:
  * **📌 File / Ứng dụng này dùng để làm gì?**
  * **🔄 Có tự bật lại sau khi tắt/dọn không?** (chỉ rõ tiến trình nào thuộc Windows Service chế độ `Automatic` hay background helper nên tắt tay sẽ bị tự bật lại).
  * **⚖ Điều gì xảy ra nếu Tắt / Tạm dừng?**
* **Gộp tiến trình trùng lặp & Chế độ Ngủ chờ (`EcoQoS + Memory Combining`):** Tự động gộp các tiến trình con trùng tên (`Chrome`, `Edge`, `WebView2`, `Discord`, `Steam WebHelper`, `VS Code`...) thành 1 nhóm duy nhất. Nút **`🧩 Gộp & Ngủ chờ`** áp dụng Windows Efficiency Mode + thu gọn Working Set + gộp trang RAM trùng lặp — đưa RAM/CPU xuống mức tối thiểu và **vẫn tự bật/phản hồi lại ngay khi có phần mềm hoặc bạn cần đến**.
* **Tạm dừng nhanh (`⏸ Suspend`) & Khôi phục (`▶ Resume`):** Đóng băng tiến trình xuống `0% CPU` và thu gọn RAM mà giữ nguyên toàn bộ dữ liệu/tab đang mở; ManagerPC tự theo dõi và nhắc khôi phục trước khi thoát ứng dụng.
* **Tắt triệt để dịch vụ hay tự bật lại (`⏹ Tắt & Theo nhu cầu - Manual`):** Dừng các dịch vụ chạy nền tùy chọn (`SysMain`, `WSearch`, `DiagTrack`, `Spooler`, `WerSvc`, `Xbox*`, dịch vụ cập nhật bên thứ ba...) và chuyển sang chế độ **`Manual (Demand Start)`** để **không tự bật lại cho tới khi có phần mềm hoặc Windows thực sự cần dùng**, kèm nút **`↺ Khôi phục mặc định`** 1-click.
* **Bảo vệ hệ thống lõi tuyệt đối:** Tự động khóa thao tác tắt/tạm dừng đối với các tiến trình & dịch vụ cốt lõi (`System`, `csrss`, `lsass`, `dwm`, `explorer`, `svchost`, `WinDefend`, `RpcSs`, `Audiosrv`...).

### 4. Chạy và xóa trực tiếp dưới quyền Quản trị viên (Admin)
* Giao diện hiển thị rõ trạng thái quyền hiện tại (**Quyền Admin** hay **Quyền thường**).
* Có nút **`🛡 Chạy với quyền Admin`** (1-click UAC) ngay ở thanh bên và trong hộp thoại xác nhận, giúp bạn nâng quyền tức thì để dọn triệt để các vùng hệ thống (`Windows\Temp`, `SoftwareDistribution\Download`, `Delivery Optimization`, `NVIDIA Downloader`, `DISM`).

### 5. Phân tích File lâu không dùng & Cache nặng *(Người dùng tự quyết định)*
Tab **`🔍 File lâu không dùng`** tự động quét và liệt kê các mục làm nặng ổ đĩa nhưng **KHÔNG nằm trong nút "Xóa tất cả"**, bao gồm:
* File tải dở bị hỏng (`.crdownload`, `.part`, `.partial`...) trong `Downloads`.
* Bộ cài đặt cũ (`.exe`, `.msi`...), file nén/ảnh đĩa lớn cũ (`.zip`, `.rar`, `.7z`, `.iso`...) và file dung lượng lớn lâu không mở trong `Downloads` (tùy chọn ngưỡng **14 / 30 / 60 / 90 ngày**).
* Cache GPU & bộ cài driver cũ (`NVIDIA DXCache`, `GLCache`, `NVIDIA Downloader`, `AMD DxCache`).
* Cache trình duyệt & ứng dụng (`Chrome`, `Edge`, `Discord` — **chỉ** quét vùng Cache/Code Cache/GPUCache và Chrome On-Device AI model; giữ nguyên tuyệt đối mật khẩu, cookies, lịch sử, dấu trang).
* Cache gói thư viện lập trình (`npm-cache`, `NuGet`, `pip`, `Gradle`, `Unity cache`).
* Gói firmware iOS cũ (`.ipsw`) trong iTunes.

Với **mỗi mục**, khung bên phải luôn giải thích rõ:
* **📌 File / Thư mục này dùng để làm gì?**
* **⚖ Điều gì xảy ra nếu bạn xóa?**
* Hỗ trợ nút **`📂 Mở vị trí trong Windows Explorer`** để bạn kiểm tra tận mắt, và cho phép chọn **Đưa vào Thùng rác (có thể khôi phục)** hoặc **Xóa vĩnh viễn**.

---

## Cơ chế bảo vệ dữ liệu (`SafetyGuard`)

Mọi thao tác xóa đều đi qua lớp kiểm tra nhiều tầng trong `Services/SafetyGuard.cs`:
* **Không bao giờ chạm tới tài liệu cá nhân:** `Documents`, `Desktop`, `Pictures`, `Music`, `Videos`, `OneDrive`.
* **Không bao giờ chạm tới Save Game & Game:** `Saved Games`, `AppData\LocalLow`, `Documents\My Games`, `Riot Games`, `Program Files`, `Program Files (x86)`.
* **Không bao giờ chạm tới dự án lập trình:** Chặn các thư mục chứa `.git`, `.svn`, `.sln`, `.csproj`, `package.json`, `pyproject.toml`, `Cargo.toml`, `pom.xml`, `go.mod`, và các file cấu hình/khóa bí mật (`.env`, `.key`, `.pem`, `.pfx`, `.kdbx`, `.ssh`).
* **Không xóa tay tệp hệ thống lõi:** Chặn `Windows\System32`, `SysWOW64`, `WinSxS`, `Boot`, `Windows\Installer`, `Fonts`, `pagefile.sys`, `hiberfil.sys`, `ntuser.dat*`.
* **Chống đi xuyên Symlink / Directory Junction:** Bỏ qua mọi `ReparsePoint` để không bao giờ xóa nhầm dữ liệu ngoài vùng cho phép.
* **Tệp đang sử dụng:** Tự động bỏ qua nhẹ nhàng, không treo hay làm crash ứng dụng khác, đồng thời ghi rõ vào **Nhật ký hoạt động**.

---

## Yêu cầu hệ thống & Hướng dẫn chạy

### Yêu cầu
* Windows 10 hoặc Windows 11 (64-bit).
* [.NET 8 Desktop Runtime / SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (máy hiện tại đã cài sẵn `.NET 8` và `.NET 9`).

### Chạy trực tiếp từ mã nguồn
Mở PowerShell tại thư mục dự án (`ManagerPC`) và chạy:
```powershell
dotnet run
```

### Build bản phát hành gọn nhẹ (`.exe`)
```powershell
dotnet build -c Release
```
Tệp chạy sẽ nằm tại:
```text
bin\Release\net8.0-windows\ManagerPC.exe
```
*(Bạn có thể tạo shortcut ra Desktop hoặc chuột phải chọn **Run as administrator** để chạy thẳng dưới quyền Admin).*

### Chạy kiểm thử tự động bộ bảo vệ an toàn (`SafetyGuard`)
```powershell
dotnet run --project tests\ManagerPC.Tests\ManagerPC.Tests.csproj
```

---

## Cấu trúc dự án

```text
ManagerPC/
├── Assets/
│   ├── app-icon.ico                # Icon đa kích thước (16–256px) cho .exe & cửa sổ
│   └── logo.png                    # Logo chính của ứng dụng trên giao diện
├── ManagerPC.csproj                # Cấu hình dự án .NET 8 WPF
├── app.manifest                    # Manifest DPI PerMonitorV2, LongPathAware & UAC
├── App.xaml / App.xaml.cs          # Theme Fluent Dark & Styles giao diện
├── MainWindow.xaml / .xaml.cs      # Cửa sổ chính 5 tab + Dashboard ổ đĩa & RAM trực tiếp
├── Models/
│   ├── CleanupModels.cs            # Các model dữ liệu dọn đĩa, báo cáo kết quả & định dạng
│   ├── RamModels.cs                # Model thông số RAM, nhóm tiến trình & kết quả tối ưu RAM
│   └── ProcessControlModels.cs     # Model tiến trình trùng lặp, dịch vụ tự bật lại & hành động
├── Services/
│   ├── SafetyGuard.cs              # Lớp bảo vệ đa tầng chặn xóa nhầm dữ liệu
│   ├── ShellHelper.cs              # Win32 API: UAC Admin, Recycle Bin, Explorer
│   ├── QuickCleanService.cs        # Quét & dọn 3 nhóm Rác / Tạm / Update cũ
│   ├── RamOptimizerService.cs      # Win32 API theo dõi & giải phóng RAM an toàn
│   ├── ProcessControlService.cs    # Win32 API quản lý tiến trình (Suspend/Eco/Stop) & Windows Services
│   └── UnusedFilesAnalyzer.cs      # Đọc, phân tích, giải thích & xóa cache người dùng chọn
├── Views/
│   ├── FilePreviewDialog.xaml/.cs  # Hộp thoại xem chi tiết tệp trước khi xóa
│   ├── ConfirmDeleteDialog.xaml/.cs# Hộp thoại xác nhận minh bạch trước khi xóa
│   └── CleanResultDialog.xaml/.cs  # Báo cáo chi tiết từng mục đã xóa hay chưa & lý do
├── tests/
│   └── ManagerPC.Tests/            # Unit test kiểm chứng SafetyGuard & Logic xóa
└── README.md                       # Tài liệu hướng dẫn sử dụng
```

---

## Hướng dẫn sử dụng nhanh

1. Mở **`ManagerPC.exe`** — ứng dụng tự động đọc sức khỏe ổ `C:` và quét toàn bộ hệ thống trong vài giây.
2. Nếu thấy thẻ màu vàng **`⚠ Quyền người dùng thường`** ở góc dưới bên trái, bấm **`🛡 Chạy với quyền Admin`** nếu bạn muốn dọn luôn `Windows\Temp` và `Windows Update cũ`.
3. Ở tab **`🧹 Dọn nhanh`**:
   * Bấm **`👁 Xem file`** ở từng dòng nếu muốn kiểm tra chính xác tệp bên trong.
   * Bấm **`⚡ Xóa tất cả`** (hoặc tích chọn từng mục rồi bấm **`Xóa mục đã chọn`**) → xem lại danh sách ở hộp thoại xác nhận → bấm **Xác nhận**.
4. Chuyển sang tab **`🔍 File lâu không dùng`**:
   * Bấm vào từng dòng để đọc giải thích **"File này dùng để làm gì?"** và **"Điều gì xảy ra nếu xóa?"**.
   * Bấm **`📂 Mở vị trí trong Windows Explorer`** nếu cần kiểm tra trực tiếp.
   * Tự tích chọn những mục bạn đồng ý xóa → bấm **`🗑 Xóa các mục đã chọn`**.
5. Chuyển sang tab **`🛡 Nhật ký & Bảo vệ`** để xem lại chi tiết lịch sử đã xóa hoặc xuất báo cáo `.txt`.
