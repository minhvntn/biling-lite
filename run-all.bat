@echo off
chcp 65001 >nul
title KHỞI ĐỘNG HỆ THỐNG - SERVER MANAGER BILLING (DEV MODE)
color 0B
cd /d "%~dp0"

echo =======================================================================
echo        HỆ THỐNG QUẢN LÝ PHÒNG MÁY - SERVER MANAGER BILLING
echo       KHỞI ĐỘNG LẦN LƯỢT: BACKEND --^> SERVER APP --^> CLIENT APP
echo =======================================================================
echo.

set "ROOT_DIR=%~dp0"
if exist "%ROOT_DIR%..\backend" (
    set "ROOT_DIR=%ROOT_DIR%..\"
)

:: =======================================================================
:: BƯỚC 1: KHỞI ĐỘNG BACKEND SERVICE (npm run start:dev)
:: =======================================================================
echo =======================================================================
echo [1/3] KHỞI ĐỘNG VÀ CHỜ BACKEND SERVICE SẴN SÀNG (CỔNG 39090)
echo =======================================================================

:: Kiểm tra nếu Backend đã chạy sẵn trên cổng 39090
netstat -ano | findstr "39090" | findstr "LISTENING" >nul 2>nul
if %errorlevel% equ 0 goto backend_already_running

echo Đang khởi chạy Backend Service trong cửa sổ riêng...
start "1. BACKEND SERVICE [CỔNG 39090]" /D "%ROOT_DIR%backend" cmd /k "npm run start:dev"

echo.
echo ⏳ Đang chờ Backend biên dịch TypeScript và khởi tạo Cơ sở dữ liệu...
echo    (Chỉ mở Server App và Client App sau khi Backend đã chạy xong hoàn toàn)
echo.

set "WAIT_SECONDS=0"

:wait_backend_loop
netstat -ano | findstr "39090" | findstr "LISTENING" >nul 2>nul
if %errorlevel% equ 0 goto backend_is_ready

ping 127.0.0.1 -n 3 >nul
set /a WAIT_SECONDS+=2
echo    ... Đã đợi %WAIT_SECONDS% giây (đang chờ Backend mở cổng 39090)...

if %WAIT_SECONDS% geq 90 goto backend_timeout
goto wait_backend_loop

:backend_already_running
echo [OK] Backend Service đã đang chạy sẵn trên cổng 39090!
goto backend_ready_buffer

:backend_is_ready
echo.
echo ✅ BACKEND ĐÃ CHẠY XONG VÀ SẴN SÀNG NHẬN KẾT NỐI! [Thời gian khởi động: %WAIT_SECONDS%s]
goto backend_ready_buffer

:backend_timeout
echo.
echo ⚠️ CẢNH BÁO: Đã chờ 90 giây nhưng chưa thấy cổng 39090 mở.
echo    Vui lòng kiểm tra cửa sổ Backend xem có lỗi build hoặc database không.
echo    Hệ thống sẽ tiếp tục thử mở Server App và Client App...
echo.

:backend_ready_buffer
:: Đệm thêm 2 giây để socket.io và toàn bộ router API sẵn sàng 100%
echo Đang ổn định dịch vụ Backend (2 giây)...
ping 127.0.0.1 -n 3 >nul

:: =======================================================================
:: BƯỚC 2: KHỞI ĐỘNG SERVER ADMIN APP (dotnet run)
:: =======================================================================
echo.
echo =======================================================================
echo [2/3] BACKEND ĐÃ XONG! BẮT ĐẦU MỞ SERVER ADMIN APP (QUẢN TRỊ)
echo =======================================================================
echo Đang khởi chạy Server Admin App (dotnet run)...
start "2. SERVER ADMIN APP" /D "%ROOT_DIR%server-admin-app" cmd /k "dotnet run"

:: Chờ Server Admin App mở giao diện (khoảng 3 giây)
echo Đang đợi Server Admin App mở giao diện...
ping 127.0.0.1 -n 4 >nul

:: =======================================================================
:: BƯỚC 3: KHỞI ĐỘNG CLIENT AGENT APP (dotnet run)
:: =======================================================================
echo.
echo =======================================================================
echo [3/3] BẮT ĐẦU MỞ CLIENT AGENT APP (MÁY TRẠM)
echo =======================================================================
echo Đang khởi chạy Client Agent App (dotnet run)...
start "3. CLIENT AGENT APP" /D "%ROOT_DIR%client\src\Client.Agent.Wpf" cmd /k "dotnet run"

:: =======================================================================
:: HOÀN TẤT TOÀN BỘ HỆ THỐNG
:: =======================================================================
echo.
echo =======================================================================
echo        KHỞI ĐỘNG CẢ 3 THÀNH PHẦN HOÀN TẤT THÀNH CÔNG!
echo =======================================================================
echo   1. Backend Service   : npm run start:dev [Đã chạy xong - Cổng 39090]
echo   2. Server Admin App  : dotnet run [Đang chạy giao diện quản lý]
echo   3. Client Agent App  : dotnet run [Đang chạy giao diện máy trạm]
echo =======================================================================
echo.
echo Cửa sổ điều phối này sẽ tự động đóng sau 4 giây...
ping 127.0.0.1 -n 5 >nul
exit
