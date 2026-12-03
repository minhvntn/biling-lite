# ServerManagerBilling - Huong dan chay local de test

He thong quan ly phong may gom:

- Backend API: NestJS + Prisma + PostgreSQL
- Admin Web: React + Vite
- Server Admin Desktop App: WPF
- Client Agent: WPF agent tren may tram
- Watchdog Service: Windows Service giu agent hoat dong

## 1. Yeu cau moi truong

- Windows 10/11
- Node.js 18+
- .NET SDK 10
- PostgreSQL 16 hoac phien ban tuong thich

## 2. Tao database

Dung `pgAdmin` hoac `psql` de tao database:

```sql
CREATE DATABASE servermanagerbilling;
```

Cau hinh mac dinh backend:

| Thong tin | Gia tri |
| --- | --- |
| User | postgres |
| Password | postgres |
| Host | localhost |
| Port | 5432 |
| Database | servermanagerbilling |

Neu tai khoan hoac mat khau PostgreSQL khac, tao file `backend/.env` tu `backend/.env.example` va chinh `DATABASE_URL`.

## 3. Cai dependencies

Backend:

```powershell
cd I:\servermanagerbilling\backend
npm install
```

Admin Web:

```powershell
cd I:\servermanagerbilling\admin
npm install
```

Server Admin Desktop App:

```powershell
cd I:\servermanagerbilling\server-admin-app
dotnet restore
```

Client Agent:

```powershell
cd I:\servermanagerbilling\client
dotnet restore ServerManagerClient.slnx
```

## 4. Chay migration database

```powershell
cd I:\servermanagerbilling\backend
npx prisma migrate deploy
npx prisma generate
```

## 5. Chay cac service local

Mo cac terminal rieng biet.

Backend API, port `9000`:

```powershell
cd I:\servermanagerbilling\backend
npm run start:dev
```

Admin Web, port `5173`:

```powershell
cd I:\servermanagerbilling\admin
npm run dev
```

Mock Agent de gia lap may tram:

```powershell
cd I:\servermanagerbilling\admin
npm run mock:agent
```

Server Admin Desktop App:

```powershell
cd I:\servermanagerbilling\server-admin-app
dotnet run
```

Client Agent WPF:

```powershell
cd I:\servermanagerbilling\client\src\Client.Agent.Wpf
dotnet run
```

## 6. URL mac dinh

- Backend API: `http://localhost:39090/api/v1`
- Socket.IO namespace: `http://localhost:39090/billing`
- Admin Web: `http://localhost:5173`
- Server Admin Desktop config: `server-admin-app/appsettings.json`
- Client Agent config: `client/src/Client.Agent.Wpf/appsettings.json`

## 7. Checklist test nhanh

Sau khi chay du service, mo Server Admin Desktop App va kiem tra:

- May tram hien thi danh sach may, trang thai online/offline/in use/locked.
- Co the mo may, khoa may, tam dung/tiep tuc neu agent dang ket noi.
- Tao hoi vien moi, nhap username, mat khau, so dien thoai/CCCD neu can.
- Dang nhap hoi vien tu lock screen client.
- Nap tien, mua gio, dieu chinh so du, xem lich su giao dich.
- Xem nhat ky he thong, nhat ky giao dich, website logs neu bat tinh nang.
- Tao nhom may, dat gia theo nhom, gan may vao nhom.
- Tao mat hang dich vu va goi dich vu cho may.
- Luu cai dat client runtime, web filter, guest login, loyalty.

## 8. Dynamic pricing by group

Backend ho tro gia theo nhom may va gia mac dinh.

### API endpoints

- `GET /api/v1/pricing`: lay gia mac dinh va danh sach nhom.
- `PUT /api/v1/pricing/default-rate`: cap nhat gia mac dinh.
- `POST /api/v1/pricing/groups`: tao nhom gia.
- `PATCH /api/v1/pricing/groups/:groupId`: cap nhat ten/gia nhom.
- `POST /api/v1/pricing/pcs/:pcId/group`: gan may vao nhom.

### PowerShell examples

```powershell
# Dat gia mac dinh = 5000 VND/gio
Invoke-RestMethod -Method Put `
  -Uri "http://localhost:39090/api/v1/pricing/default-rate" `
  -ContentType "application/json" `
  -Body '{"hourlyRate":5000}'

# Tao nhom gia = 7000 VND/gio
$group = Invoke-RestMethod -Method Post `
  -Uri "http://localhost:39090/api/v1/pricing/groups" `
  -ContentType "application/json" `
  -Body '{"name":"Phong VIP","hourlyRate":7000}'

# Gan PC vao nhom vua tao
Invoke-RestMethod -Method Post `
  -Uri "http://localhost:39090/api/v1/pricing/pcs/<pcId>/group" `
  -ContentType "application/json" `
  -Body ("{""groupId"":""" + $group.id + """}")
```

## 9. Deploy client agent mot may

Chay PowerShell voi quyen Administrator:

```powershell
cd I:\servermanagerbilling\client\scripts
.\publish-day5.ps1 -Configuration Release -Runtime win-x64
.\configure-day5.ps1 -ServerUrl "http://<server-ip>:39090" -AgentId "PC-001"
.\deploy-day5-local.ps1
.\verify-day5.ps1
```

Log mac dinh:

- Agent: `%ProgramData%\ServerManagerBilling\logs\client-agent.log`
- Watchdog: `%ProgramData%\ServerManagerBilling\logs\watchdog-service.log`

## 10. Luu y bao mat

- Khong commit mat khau, API key, token, URL private hoac thong tin tai khoan ca nhan vao README.
- Doi mat khau agent-admin trong tab Cai dat cua Server Admin Desktop truoc khi dung ngoai moi truong test.
- Neu can chia se cau hinh, tao file `.env.example` hoac `appsettings.example.json` khong chua secret that.

## 11. Loi thuong gap

- Backend bao loi Prisma: kiem tra PostgreSQL dang chay va `DATABASE_URL`.
- PowerShell chan script: mo PowerShell Administrator va dieu chinh ExecutionPolicy cho phien hien tai neu can.
- Desktop app khong ket noi backend: kiem tra `BackendApiBaseUrl` trong `server-admin-app/appsettings.json`.
- Agent khong hien tren admin: kiem tra `Agent.ServerUrl`, firewall port `9000`, va log agent.

## 12. Public web bang Cloudflare Tunnel

Da co script setup san trong `scripts/cloudflare`.

### A) Quick tunnel (khong can domain, URL thay doi moi lan)

```powershell
# Terminal 1: backend
cd I:\servermanagerbilling\backend
npm run start:dev

# Terminal 2: admin web (da proxy /api va /billing ve backend:39090)
cd I:\servermanagerbilling\admin
npm run dev

# Terminal 3: cloudflare quick tunnel
cd I:\servermanagerbilling
.\scripts\cloudflare\start-quick-tunnel.ps1
```

### B) Named tunnel (co domain rieng, on dinh)

```powershell
cd I:\servermanagerbilling
.\scripts\cloudflare\setup-named-tunnel.ps1 -Hostname admin.yourdomain.com -TunnelName servermanagerbilling-admin
```

Sau khi setup xong, moi lan chay:

```powershell
cd I:\servermanagerbilling
.\scripts\cloudflare\run-named-tunnel.ps1 -TunnelName servermanagerbilling-admin
```

Luu y:
- May chu phai chay backend (`9000`) va admin (`5400`) truoc khi mo tunnel.
- Quick tunnel phu hop demo nhanh.
- Named tunnel phu hop van hanh on dinh.


Dùng prompt này mỗi lần mở project là ổn:

Dùng skill `servermanagerbilling-project` cho toàn bộ task trong repo này.
Trước khi sửa, xác định mình đang chạy backend ở `backend` hay `release/backend`.
Sau khi sửa, build đúng component liên quan và báo rõ file đã đổi + bước restart cần thiết.
Nếu muốn chi tiết hơn (khi làm task lớn), dùng bản này:

Hãy dùng skill `servermanagerbilling-project`.
1) Đọc nhanh code map và xác định runtime target (`backend` vs `release/backend/dist`).
2) Thực hiện thay đổi tối thiểu, đúng module.
3) Build/verify các component bị ảnh hưởng.
4) Trả lời gồm: nguyên nhân, thay đổi chính, file đã sửa, cách test, có cần restart gì không.

Wake On Lan cách dùng
Vào Cài đặt → Máy trạm → khung Wake-on-LAN tự động.
Nhập:
Khóa máy: nên nhập AgentId hoặc tên máy (ví dụ PC-001).
MAC Address: dạng AA:BB:CC:DD:EE:FF.
Broadcast: có thể để trống (hệ thống tự suy ra), hoặc nhập như 192.168.1.255.
Bấm Thêm/Cập nhật.
Bấm Lưu profile WOL.
Sau đó khi cần bật máy:

Qua danh sách máy, bấm chuột phải Khởi động máy trạm từ xa.
App sẽ tự lấy profile và gửi WOL ngay, không hỏi nữa.
Mẹo:

Nếu chưa biết MAC, có thể thử b
quay lại bảng này kiểm tra/lưu lại.
Mỗi máy chỉ cần cấu hình 1 lần.


Cách chạy tailsalce
npm run dev -- --host 0.0.0.0 --port 5400


đường dẫn game menu máy trạm
I:\servermanagergame\src\GameLauncher.Client\bin\Release\net8.0-windows\

I:\servermanagergame\src\GameLauncher.Client\bin\Release\net8.0-windows

Web Admin hiện đang được backend phục vụ trực tiếp trên port 39090 (0.0.0.0:39090, cấu hình PORT=39090 trong backend/.env và serve từ admin/dist tại main.ts):

Trên máy chủ: http://localhost:39090
Trên điện thoại / máy khác cùng mạng LAN: http://<IP-máy-chủ>:39090