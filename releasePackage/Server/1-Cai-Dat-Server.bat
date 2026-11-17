@echo off
chcp 65001 >nul
title CÀI ĐẶT MÁY CHỦ TRỌN GÓI (SERVER MANAGER BILLING)
color 0A
cd /d "%~dp0Backend"

echo =======================================================================
echo        CÀI ĐẶT VÀ KHỞI TẠO MÁY CHỦ TỰ ĐỘNG - SERVER MANAGER BILLING
echo =======================================================================
echo.

:: 1. Kiểm tra Node.js
echo [1/4] Đang kiểm tra môi trường Node.js...
where node >nul 2>nul
if %errorlevel% neq 0 (
    echo [THÔNG BÁO] Chưa tìm thấy Node.js trên máy tính!
    echo Đang tự động tải và cài đặt Node.js LTS qua Microsoft winget...
    winget install OpenJS.NodeJS.LTS --silent --accept-source-agreements --accept-package-agreements
    where node >nul 2>nul
    if %errorlevel% neq 0 (
        color 0C
        echo [LỖI] Cài đặt Node.js tự động chưa hoàn tất. Vui lòng tải tại: https://nodejs.org/
        pause
        exit /b 1
    )
)
echo [1/4] Kiểm tra môi trường Node.js: ĐÃ SẴN SÀNG!
echo.

:: 2. Kiểm tra PostgreSQL
echo [2/4] Đang kiểm tra Cơ sở dữ liệu PostgreSQL (cổng 5432)...
powershell -NoProfile -Command "$c = New-Object System.Net.Sockets.TcpClient; try { $c.Connect('127.0.0.1', 5432); exit 0 } catch { exit 1 }" >nul 2>nul
if %errorlevel% neq 0 (
    echo [THÔNG BÁO] Chưa thấy cổng 5432 mở. Đang thử kích hoạt dịch vụ PostgreSQL...
    powershell -NoProfile -Command "Get-Service *postgres* -ErrorAction SilentlyContinue | Start-Service" >nul 2>nul
    timeout /t 2 /nobreak >nul
    powershell -NoProfile -Command "$c = New-Object System.Net.Sockets.TcpClient; try { $c.Connect('127.0.0.1', 5432); exit 0 } catch { exit 1 }" >nul 2>nul
)
if %errorlevel% neq 0 (
    echo [THÔNG BÁO] Máy tính chưa có PostgreSQL.
    echo Đang tự động tải và cài đặt PostgreSQL 16 qua Microsoft winget (vui lòng đợi 1-2 phút)...
    winget install PostgreSQL.PostgreSQL.16 --silent --accept-source-agreements --accept-package-agreements
    timeout /t 5 /nobreak >nul
    powershell -NoProfile -Command "Get-Service *postgres* -ErrorAction SilentlyContinue | Start-Service" >nul 2>nul
    timeout /t 3 /nobreak >nul
)

powershell -NoProfile -Command "$c = New-Object System.Net.Sockets.TcpClient; try { $c.Connect('127.0.0.1', 5432); exit 0 } catch { exit 1 }" >nul 2>nul
if %errorlevel% neq 0 (
    color 0E
    echo.
    echo [CẢNH BÁO]: Cổng PostgreSQL 5432 chưa sẵn sàng.
    echo Vui lòng đảm bảo PostgreSQL đã được cài đặt và đang chạy với pass 'postgres'.
    echo.
) else (
    echo [2/4] Kiểm tra PostgreSQL: ĐÃ KẾT NỐI SẴN SÀNG!
)
echo.

:: 3. Cài đặt thư viện Backend
echo [3/4] Đang cài đặt thư viện cần thiết (npm install)...
call npm install --omit=dev
if %errorlevel% neq 0 (
    color 0C
    echo [LỖI] Cài đặt thư viện thất bại! Vui lòng kiểm tra kết nối mạng Internet.
    pause
    exit /b 1
)
echo Cài đặt thư viện thành công!
echo.

:: 4. Khởi tạo Database Prisma
echo [4/4] Đang khởi tạo và đồng bộ Cơ sở dữ liệu (Database)...
call npx prisma generate
call npx prisma db push
if %errorlevel% neq 0 (
    echo [CẢNH BÁO] Đồng bộ database có cảnh báo (hãy đảm bảo PostgreSQL đang chạy)...
)
echo.

echo =======================================================================
echo     🎉 CÀI ĐẶT MÁY CHỦ HOÀN TẤT TỰ ĐỘNG TỪ A - Z!
echo =======================================================================
echo.
echo Bây giờ bạn có thể:
echo 👉 Chạy file "2-Khoi-Dong-Server.bat" để mở Hệ thống Quản lý và Máy chủ.
echo.
pause
