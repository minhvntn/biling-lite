# ==============================================================================
# SCRIPT ĐÓNG GÓI TRỌN GÓI HỆ THỐNG SERVERMANAGER BILLING THÀNH 2 FILE SETUP EXE
# 1. Server_Setup.exe (Trọn gói: Server Admin App, Web Admin, Backend Service, DB)
# 2. Client_Setup.exe (Máy trạm Client Agent Single-File)
# ==============================================================================

param(
    [switch]$SkipWebBuild = $false
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$rootDir = (Get-Item $PSScriptRoot).Parent.FullName
Set-Location $rootDir

Write-Host "=======================================================================" -ForegroundColor Cyan
Write-Host "   BẮT ĐẦU ĐÓNG GÓI HỆ THỐNG SERVERMANAGER BILLING (2 FILE EXE DUY NHẤT)" -ForegroundColor Yellow
Write-Host "=======================================================================" -ForegroundColor Cyan
Write-Host "Thư mục gốc: $rootDir`n"

$outDir = Join-Path $rootDir "dist-packages"
$tempDir = Join-Path $rootDir ".temp_packaging"
$tempServer = Join-Path $tempDir "Server"
$tempClient = Join-Path $tempDir "Client"

if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
New-Item -ItemType Directory -Force -Path $tempServer | Out-Null
New-Item -ItemType Directory -Force -Path $tempClient | Out-Null
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# -----------------------------------------------------------------------------
# BƯỚC 1: BUILD WEB ADMIN (REACT / VITE)
# -----------------------------------------------------------------------------
if (-not $SkipWebBuild) {
    Write-Host "[1/6] Đang build Web Admin (React/Vite)..." -ForegroundColor Green
    Set-Location (Join-Path $rootDir "admin")
    cmd /c "npm run build"
    if ($LASTEXITCODE -ne 0) { throw "Build Web Admin thất bại!" }
} else {
    Write-Host "[1/6] Bỏ qua build Web Admin (SkipWebBuild)..." -ForegroundColor Gray
}

# -----------------------------------------------------------------------------
# BƯỚC 2: BUILD BACKEND (NESTJS) & TÍCH HỢP WEB ADMIN
# -----------------------------------------------------------------------------
Write-Host "[2/6] Đang build Backend Service (NestJS)..." -ForegroundColor Green
Set-Location (Join-Path $rootDir "backend")
cmd /c "npm run build"
if ($LASTEXITCODE -ne 0) { throw "Build Backend thất bại!" }

# Đồng bộ dist sang release/backend
$relBackendDist = Join-Path $rootDir "release\backend\dist"
if (Test-Path $relBackendDist) { Remove-Item -Recurse -Force $relBackendDist }
New-Item -ItemType Directory -Force -Path $relBackendDist | Out-Null
Copy-Item -Recurse -Force (Join-Path $rootDir "backend\dist\*") $relBackendDist

# Tích hợp web admin vào backend
$adminDistSrc = Join-Path $rootDir "admin\dist"
$adminDistDest = Join-Path $rootDir "release\backend\admin-dist"
if (Test-Path $adminDistDest) { Remove-Item -Recurse -Force $adminDistDest }
if (Test-Path $adminDistSrc) {
    Copy-Item -Recurse -Force $adminDistSrc $adminDistDest
}

# -----------------------------------------------------------------------------
# BƯỚC 3: BUILD SERVER ADMIN APP (WPF) & GÓI SERVER PAYLOAD
# -----------------------------------------------------------------------------
Write-Host "[3/6] Đang xuất bản Server Admin App..." -ForegroundColor Green
Set-Location $rootDir
$serverAppOut = Join-Path $tempServer "Server-Admin-App"
dotnet publish "server-admin-app/Server.Admin.App.csproj" -c Release -o $serverAppOut --no-restore
if ($LASTEXITCODE -ne 0) { throw "Build Server Admin App thất bại!" }

Write-Host "   -> Sao chép Backend Service vào gói Server..." -ForegroundColor DarkGray
$serverBackendOut = Join-Path $tempServer "Backend"
New-Item -ItemType Directory -Force -Path $serverBackendOut | Out-Null
Copy-Item -Recurse -Force (Join-Path $rootDir "release\backend\*") $serverBackendOut

# Sao chép .env mẫu nếu chưa có
$envSrc = Join-Path $rootDir "backend\.env"
$envDest = Join-Path $serverBackendOut ".env"
if ((Test-Path $envSrc) -and (-not (Test-Path $envDest))) {
    Copy-Item $envSrc $envDest
}

Write-Host "   -> Đang nén Server Payload..." -ForegroundColor DarkGray
$serverZip = Join-Path $rootDir "tools\packaging\ServerInstaller\payload.zip"
if (Test-Path $serverZip) { Remove-Item -Force $serverZip }
[System.IO.Compression.ZipFile]::CreateFromDirectory($tempServer, $serverZip)

# -----------------------------------------------------------------------------
# BƯỚC 4: BUILD CLIENT AGENT (WPF SINGLE-FILE) & GÓI CLIENT PAYLOAD
# -----------------------------------------------------------------------------
Write-Host "[4/6] Đang xuất bản Client Agent (Single-File)..." -ForegroundColor Green
Set-Location $rootDir
dotnet publish "client/src/Client.Agent.Wpf/Client.Agent.Wpf.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $tempClient --no-restore
if ($LASTEXITCODE -ne 0) { throw "Build Client Agent thất bại!" }

# Xóa bớt file .pdb để gói nhẹ nhất
Get-ChildItem -Path $tempClient -Filter "*.pdb" | Remove-Item -Force

Write-Host "   -> Đang nén Client Payload..." -ForegroundColor DarkGray
$clientZip = Join-Path $rootDir "tools\packaging\ClientInstaller\payload.zip"
if (Test-Path $clientZip) { Remove-Item -Force $clientZip }
[System.IO.Compression.ZipFile]::CreateFromDirectory($tempClient, $clientZip)

# -----------------------------------------------------------------------------
# BƯỚC 5: XUẤT BẢN FILE SERVER_SETUP.EXE
# -----------------------------------------------------------------------------
Write-Host "[5/6] Đang đóng gói Server_Setup.exe..." -ForegroundColor Green
$serverInstallerProj = Join-Path $rootDir "tools\packaging\ServerInstaller\ServerInstaller.csproj"
$tempServerInstaller = Join-Path $tempDir "ServerInstallerOut"
dotnet publish $serverInstallerProj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $tempServerInstaller
if ($LASTEXITCODE -ne 0) { throw "Đóng gói Server_Setup.exe thất bại!" }

$finalServerExe = Join-Path $outDir "Server_Setup.exe"
Copy-Item (Join-Path $tempServerInstaller "ServerInstaller.exe") $finalServerExe -Force

# -----------------------------------------------------------------------------
# BƯỚC 6: XUẤT BẢN FILE CLIENT_SETUP.EXE
# -----------------------------------------------------------------------------
Write-Host "[6/6] Đang đóng gói Client_Setup.exe..." -ForegroundColor Green
$clientInstallerProj = Join-Path $rootDir "tools\packaging\ClientInstaller\ClientInstaller.csproj"
$tempClientInstaller = Join-Path $tempDir "ClientInstallerOut"
dotnet publish $clientInstallerProj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $tempClientInstaller
if ($LASTEXITCODE -ne 0) { throw "Đóng gói Client_Setup.exe thất bại!" }

$finalClientExe = Join-Path $outDir "Client_Setup.exe"
Copy-Item (Join-Path $tempClientInstaller "ClientInstaller.exe") $finalClientExe -Force

# -----------------------------------------------------------------------------
# DỌN DẸP & BÁO CÁO KẾT QUẢ
# -----------------------------------------------------------------------------
Write-Host "`nĐang dọn dẹp các tệp tạm..." -ForegroundColor DarkGray
if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
if (Test-Path $serverZip) { Remove-Item -Force $serverZip }
if (Test-Path $clientZip) { Remove-Item -Force $clientZip }

$serverSize = (Get-Item $finalServerExe).Length / 1MB
$clientSize = (Get-Item $finalClientExe).Length / 1MB

Write-Host "`n=======================================================================" -ForegroundColor Cyan
Write-Host "   🎉 ĐÓNG GÓI THÀNH CÔNG RỰC RỠ 2 FILE EXE TRỌN GÓI!" -ForegroundColor Yellow
Write-Host "=======================================================================" -ForegroundColor Cyan
Write-Host "Thư mục xuất bản: $outDir`n" -ForegroundColor White
Write-Host "1. $finalServerExe" -ForegroundColor Green
Write-Host "   Dung lượng: $([Math]::Round($serverSize, 2)) MB (Trọn gói: App Thu ngân, Web Admin, Backend Service, Database scripts)`n" -ForegroundColor Gray
Write-Host "2. $finalClientExe" -ForegroundColor Green
Write-Host "   Dung lượng: $([Math]::Round($clientSize, 2)) MB (Trọn gói: Máy trạm Client Agent, Tự khóa máy, Tự nhận diện IP Máy chủ)`n" -ForegroundColor Gray
Write-Host "=======================================================================" -ForegroundColor Cyan
