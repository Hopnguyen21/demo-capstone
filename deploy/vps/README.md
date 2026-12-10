# Chạy SmartFarm trên Linux VPS

Cấu hình này chạy frontend, API .NET, PostgreSQL 16 và broker MQTT tích hợp trong API. Caddy phục vụ web và chuyển tiếp `/api/*` trên cùng tên miền. PostgreSQL có PostGIS và pgvector. Các volume giữ database, backup ứng dụng và chứng chỉ qua lần tạo lại container.

## Khởi động

Cần Linux, Docker Engine với Docker Compose, và một tên miền trỏ về VPS. Cho phép TCP 80/443 cho web. Cấu hình interface và firewall của VPS để chỉ mạng thiết bị/VPN được truy cập cổng 1883. PostgreSQL chỉ ở mạng Docker riêng.

Từ thư mục gốc của dự án trên VPS:

```sh
cd deploy/vps
cp .env.example .env
chmod 600 .env
openssl rand -hex 32
openssl rand -hex 32
```

Mẫu `.env.example` khớp với IP/Nginx hiện tại: Caddy bind loopback cổng 80, Nginx tiếp tục giữ cổng public. Để `/health` hoạt động qua Nginx, cấu hình Nginx hiện tại cần proxy path này đến API. Khi có domain, chuyển Nginx/Caddy theo một cấu hình duy nhất, dùng HTTPS origin ở `SITE_ORIGIN`, bật Caddy HTTPS và HTTPS redirection, rồi cập nhật hook thành `https://TEN-MIEN/api/v1/integrations/github/firmware/webhook`.

Dùng credential database hiện tại của VPS, không thay mật khẩu vì volume database đã được khởi tạo. Giữ `JWT_ISSUER=SmartFarmApi`, `JWT_AUDIENCE=SmartFarmApp` và signing key hiện tại của VPS. Đặt `FIRMWARE_GITHUB_REPOSITORY=Hopnguyen21/smartfarm-firmware`. API GitHub trên VPS đang trả 200 unauthenticated, nên token chưa bắt buộc nếu không bị rate limit. Tạo webhook riêng trên repo firmware với content type `application/json`, sự kiện Releases và secret sinh riêng cho VPS. HTTP hiện tại có thể nhận hook để thử, nhưng dùng HTTPS khi domain sẵn sàng.

Gateway đang kết nối broker MQTT trên cổng 1883. Để giữ kết nối, đặt `MQTT_HOST=160.191.50.86`, `MQTT_BIND_IP=0.0.0.0` (giữ binding hiện tại) và cho firewall qua TCP 1883. Nếu chuyển sang VPN, tạo tunnel trước rồi đổi cả hai giá trị và cấp lại cấu hình gateway. Broker hiện không có TLS hoặc mật khẩu riêng theo thiết bị; dùng kết nối IP hiện tại chỉ trong demo có thiết bị được kiểm soát, không coi đây là hardening production. API tự áp dụng migration khi khởi động. Sao lưu database trước deploy.

Trước khi deploy cập nhật, sao lưu repo và database. Lưu các thay đổi cần giữ bằng stash hoặc commit deploy, sau đó mới đồng bộ source. Không chạy `git pull` trên working tree đang bẩn.

Để nền tảng “giống local”, nhớ rằng production tắt `SimulatedIot`. Cần gateway MQTT thật hoặc bật giả lập riêng cho demo. Database production cũng cần người dùng, farm/zone và dữ liệu demo được seed có chủ đích. Script `seed-demo.sql` chỉ dành cho môi trường demo và tuyệt đối không chạy nguyên trạng trên database VPS đang có dữ liệu.

```sh
docker compose config --quiet
docker compose up -d --build
docker compose ps
docker compose logs --tail=100 db api web
curl --fail --retry 12 --retry-delay 5 https://TEN-MIEN/health
docker compose exec db psql -U smartfarm -d smartfarm -c "SELECT extname FROM pg_extension WHERE extname IN ('postgis', 'vector');"
```

Kiểm tra thêm đăng nhập từ frontend để xác nhận proxy, API và database hoạt động cùng nhau. Gemini cần khóa API. Upload ảnh, PayOS và nhập firmware từ GitHub cần cấu hình tương ứng nếu dùng các tính năng đó. Đặt thông tin GitHub trong các biến `FIRMWARE_GITHUB_*` nếu bật tích hợp kho firmware.

### Kiểm tra web qua đường hầm SSH

Đường hầm SSH chỉ dùng kiểm tra, không dùng cho webhook GitHub ổn định. Webhook production cần HTTPS với tên miền hợp lệ.

## Kết nối và xác nhận MQTT

1. Với gateway đang dùng IP public hiện tại, đặt `MQTT_BIND_IP=160.191.50.86` và `MQTT_HOST=160.191.50.86`. Mở TCP 1883. Nếu dùng VPN, thay bằng IP VPN sau khi VPN đã hoạt động.
2. Chạy `docker compose config --quiet` để rà cấu hình, rồi `docker compose up -d api` để nạp môi trường mới. Từ mạng Wi-Fi của gateway, dùng `Test-NetConnection <IP-VPN> -Port 1883` trên Windows để xác nhận tuyến TCP.
3. Dùng luồng cấp phát SmartFarm cho ESP32-C3 v2. Cấp lại cấu hình firmware qua bước provisioning để gateway nhận `mqtt.host` mới cùng `mqtt.clientId` đã đăng ký. Gateway đang lưu địa chỉ cũ không thể nhận thay đổi qua broker mới cho đến khi nó kết nối được. Các sketch đời cũ có IP LAN gắn sẵn, cần đổi cấu hình và nạp lại nếu vẫn dùng.
4. Xem `docker compose logs -f api` và Serial của ESP32. Kiểm tra gateway kết nối với đúng ID, heartbeat cập nhật trạng thái Online và telemetry xuất hiện trên dashboard đúng zone. Xác nhận lệnh thử bằng simulator hoặc thiết bị đã ngắt tải. Chỉ tính thành công khi feedback cập nhật trạng thái Acknowledged.
5. Broker hiện xác thực dựa trên client ID đã đăng ký, chưa kiểm tra quyền publish/subscribe theo topic và firmware dùng MQTT TCP thường. Cấu hình này phù hợp thử nghiệm qua VPN có giới hạn truy cập. Muốn kết nối thiết bị trực tiếp qua Internet cần TLS có kiểm tra chứng chỉ, thông tin xác thực riêng cho từng gateway và ACL topic.

Xem thêm [quy trình IoT E2E của dự án](../../SMARTFARM_IOT_E2E_TEST_RUNBOOK.md).
