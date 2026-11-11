@echo off
chcp 65001 >nul
title ĐÓNG GÓI SERVERMANAGER BILLING (2 FILE EXE DUY NHẤT)
color 0B
cd /d "%~dp0"

echo =======================================================================
echo        ĐÓNG GÓI TRỌN GÓI HỆ THỐNG SERVERMANAGER BILLING
echo              (XUẤT BẢN THÀNH 2 FILE SETUP EXE DUY NHẤT)
echo =======================================================================
echo.
echo Đang chạy kịch bản đóng gói tự động...
echo Vui lòng đợi trong giây lát...
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\package-release.ps1"

if %errorlevel% neq 0 (
    color 0C
    echo.
    echo [LỖI] Quá trình đóng gói gặp sự cố!
    pause
    exit /b %errorlevel%
)

echo.
echo =======================================================================
echo 👉 BẠN ĐÃ CÓ 2 FILE CÀI ĐẶT DUY NHẤT TẠI THƯ MỤC: dist-packages\
echo    1. Server_Setup.exe  - Mang sang máy chủ thu ngân
echo    2. Client_Setup.exe  - Mang sang các máy trạm phòng net
echo =======================================================================
echo.
pause

