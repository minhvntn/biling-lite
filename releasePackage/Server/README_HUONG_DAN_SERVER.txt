======================================================================
         HƯỚNG DẪN CÀI ĐẶT VÀ SỬ DỤNG MÁY CHỦ (SERVER)
======================================================================

1. YÊU CẦU HỆ THỐNG MÁY CHỦ:
- Hệ điều hành: Windows 10 / 11 / Windows Server (64-bit).
- Đã cài đặt Node.js (phiên bản LTS 18+ hoặc 20+): https://nodejs.org/
- Đã cài đặt PostgreSQL 16 (Cổng mặc định: 5432, Mật khẩu: postgres).
  👉 Tải nhanh: https://www.enterprisedb.com/downloads/postgres-postgresql-downloads
  👉 Hoặc gõ lệnh CMD Administrator: winget install PostgreSQL.PostgreSQL.16
- Kết nối mạng LAN nội bộ ổn định giữa Máy chủ và các Máy trạm.

2. CÁC BƯỚC THỰC HIỆN:
Bước 1: Chạy file "1-Cai-Dat-Server.bat"
        -> Chương trình sẽ tự kiểm tra Node.js, kiểm tra PostgreSQL, cài thư viện và khởi tạo cơ sở dữ liệu.
        -> Chỉ cần chạy file này trong lần đầu tiên cài đặt máy chủ (hoặc khi cập nhật cấu trúc database).

Bước 2: Chạy file "2-Khoi-Dong-Server.bat"
        -> Chương trình sẽ khởi động dịch vụ Backend (cổng 39090) và tự động mở giao diện phần mềm quản lý Server Admin App.

3. LƯU Ý KHI SỬ DỤNG:
- Để biết địa chỉ IP của máy chủ cho các máy trạm kết nối tới:
  Mở CMD trên máy chủ, gõ: ipconfig (tìm dòng IPv4 Address, ví dụ: 192.168.1.100).
  Khuyến nghị đặt IP tĩnh cho máy tính tiền (192.168.1.100) để máy trạm luôn kết nối ổn định.
- Tường lửa (Windows Firewall): Đảm bảo cho phép mở cổng 39090 cho mạng Private/Domain.
- Tài khoản quản trị mặc định: Admin / 123456 (hoặc tạo mới trong ứng dụng).
- Nếu gặp sự cố kết nối: Mở Menu "Công cụ" -> "Kiểm tra sức khỏe hệ thống" -> Bấm "⚡ Tự động sửa chữa (1-Click)".
======================================================================