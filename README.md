# Flood AI Backend

Backend ASP.NET Core Web API chạy trên .NET 10. Cơ sở dữ liệu dùng PostgreSQL và EF Core Code First.

| Project | Trách nhiệm |
| --- | --- |
| `FloodAI.Api` | HTTP API, controllers, cấu hình và đăng ký dịch vụ |
| `FloodAI.Business` | Nghiệp vụ |
| `FloodAI.DataAccess` | `FloodAiDbContext`, entity, cấu hình bảng và migrations |

## Tài liệu bàn giao frontend

Bắt đầu từ [hướng dẫn tích hợp](docs/frontend-handoff.md), sau đó tra [hợp đồng API](docs/api-reference.md) hoặc nhập [OpenAPI JSON](docs/openapi.v1.json) vào công cụ phát triển.

## Chạy API

Chạy các lệnh sau trong thư mục `backend` với .NET 10 SDK.

```powershell
dotnet restore FloodAI.slnx
dotnet tool restore
dotnet build FloodAI.slnx --no-restore
dotnet run --project FloodAI.Api --launch-profile http
```

- `http://localhost:5289/health` kiểm tra tiến trình API. Endpoint này chạy được khi chưa cấu hình PostgreSQL.
- `http://localhost:5289/openapi/v1.json` trả tài liệu OpenAPI trong môi trường Development.

## Cấu hình PostgreSQL trên Supabase

1. Trong Supabase Dashboard, mở project và chọn **Connect**. Lấy host, port, tên database và username từ **Direct connection**. Nếu mạng chỉ có IPv4, chọn **Session pooler** ở cổng `5432` và dùng username hiển thị cho chế độ đó.
2. Tải CA certificate từ **Database Settings → SSL Configuration** và lưu ở một đường dẫn trên máy.
3. Trong Visual Studio, nhấp phải project `FloodAI.Api` và chọn **Manage User Secrets**. Thêm khóa `ConnectionStrings:FloodAI` vào JSON hiện có. Điền thông tin PostgreSQL và đường dẫn chứng chỉ của bạn.

```json
{
  "ConnectionStrings:FloodAI": "Host=YOUR_HOST;Port=5432;Database=postgres;Username=YOUR_USERNAME;Password=YOUR_DATABASE_PASSWORD;SSL Mode=VerifyFull;Root Certificate=C:/path/to/supabase-ca.crt"
}
```

Dùng mật khẩu database của project Supabase. Lưu chuỗi kết nối trong User Secrets trên máy phát triển và cung cấp qua biến môi trường `ConnectionStrings__FloodAI` khi triển khai.

Để kiểm tra kết nối từ thư mục `backend`, chạy:

```powershell
dotnet ef migrations list --project FloodAI.DataAccess --startup-project FloodAI.Api -- --environment Development
```

Lệnh này đọc trạng thái migration. Khi kết nối thành công và database chưa có schema FloodAI, `InitialCreate` xuất hiện với trạng thái `Pending`.

[Hướng dẫn kết nối Supabase](https://supabase.com/docs/guides/database/connecting-to-postgres) · [Tham số kết nối Npgsql](https://www.npgsql.org/doc/connection-string-parameters)

## Migration đầu tiên

Migration `InitialCreate` đã được tạo trong project DataAccess. Khi đã kiểm tra kết nối và muốn áp dụng lên PostgreSQL, chạy lệnh sau.

```powershell
dotnet ef database update --project FloodAI.DataAccess --startup-project FloodAI.Api -- --environment Development
```

Project khởi động cung cấp cấu hình kết nối. Project DataAccess giữ migration và snapshot của schema.

## API thời tiết

Gọi `GET /api/v1/weather/current?areaId=1` để thử với Hải Phòng trên dữ liệu demo. Nếu dùng database khác, lấy ID bằng `GET /api/v1/areas?hasWeatherLocation=true`. API gọi Open-Meteo từ backend và dùng tọa độ đại diện của khu vực. Cơ sở dữ liệu cần migration `AddAreaWeatherLocation` từ gói danh mục. Xem hợp đồng phản hồi trong [tài liệu API](docs/api-reference.md).

Gọi `GET /api/v1/weather/forecast?areaId=1` để lấy 168 mốc theo giờ và 7 ngày địa phương, bắt đầu từ 00:00 hôm nay theo giờ Việt Nam.

Máy chạy backend cần kết nối HTTPS đến `api.open-meteo.com`. Cấu hình `Weather__BaseUrl` nếu cần trỏ đến một nguồn mô phỏng hợp đồng Open-Meteo trong kiểm thử. Khi trình bày dữ liệu, ghi nguồn Open-Meteo và nêu rõ dữ liệu đã được chuẩn hóa nếu có thay đổi khi hiển thị. [Tài liệu Open-Meteo](https://open-meteo.com/en/docs) · [Điều khoản và ghi công](https://open-meteo.com/en/pricing#faq)

### Mô phỏng mưa lớn trong Development

Từ thư mục backend, bật mô phỏng cho các khu vực gắn với điểm dự báo đang hoạt động.

```powershell
$env:Weather__Simulation__ForecastAreasHeavyRain = 'true'
dotnet run --project FloodAI.Api --launch-profile http
```

| Điểm dự báo | Khu vực dùng trên API thời tiết | Mã khu vực |
| --- | --- | --- |
| Nông Sơn, Thành Mỹ | Đà Nẵng | `da_nang` |
| Sơn Tây | Hà Nội | `ha_noi` |
| Củng Sơn | Đắk Lắk | `dak_lak` |

Có thể bật thêm Hải Phòng bằng `$env:Weather__Simulation__HaiPhongHeavyRain = 'true'` trước khi chạy backend. Hải Phòng cần tọa độ thời tiết đã cấu hình. Với các khu vực gắn với điểm dự báo, backend ưu tiên tọa độ thời tiết đã cấu hình và dùng tọa độ ô GloFAS đã xác minh của một điểm trong lưu vực khi danh mục còn thiếu. Tọa độ thay thế chỉ phục vụ mô phỏng.

Lấy ID từ `GET /api/v1/areas?hasWeatherLocation=true` rồi gọi `GET /api/v1/weather/current?areaId=<id>` hoặc `GET /api/v1/weather/forecast?areaId=<id>`. Phản hồi mô phỏng có `dataOrigin` bằng `SIMULATED`, `source` bằng `Dữ liệu mô phỏng` và `sourceUrl` rỗng. Flutter có thể dùng các trường này để hiển thị nhãn và ẩn liên kết nguồn.

Mỗi lần khởi động backend để test, hệ thống tạo một bộ lượng mưa ngẫu nhiên cho từng khu vực được bật. Cùng một lần chạy, hai API thời tiết dùng chung bộ số của khu vực. Khởi động lại backend để lấy bộ số mới.

Mưa kéo dài 4 giờ liên tiếp, từ 13:00 đến 17:00 theo giờ Việt Nam. Các mốc 14:00 và 17:00 có lượng mưa từ 20 đến 35 mm trong giờ vừa qua. Hai mốc giữa có từ 30 đến 50 mm mỗi giờ. Tổng đợt mưa từ 100 đến 170 mm. Từ 17:00, chuỗi dự báo chuyển đợt mưa sang ngày mai để còn hiển thị trong các giờ sắp tới. API thời tiết hiện tại trả lượng mưa theo khoảng 15 phút. Mô phỏng thời tiết chạy trong Development, độc lập với dự báo lưu lượng GloFAS.

Để tắt mô phỏng, dừng backend, gỡ biến môi trường đã bật và khởi động lại.

```powershell
Remove-Item Env:Weather__Simulation__ForecastAreasHeavyRain -ErrorAction SilentlyContinue
Remove-Item Env:Weather__Simulation__HaiPhongHeavyRain -ErrorAction SilentlyContinue
```

### Cache thời tiết

Backend dùng `IMemoryCache` trong tiến trình .NET. Hai API dùng cache riêng theo khu vực và tọa độ đại diện. Khi nhiều request cùng cần làm mới một mục, chúng dùng chung kết quả của lần tải đó. Sau khi khởi động lại ứng dụng, cache sẽ được tạo lại theo nhu cầu. [Tài liệu IMemoryCache](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/memory?view=aspnetcore-10.0)

| Cấu hình dưới `Weather:Cache` | Mặc định |
| --- | --- |
| `CurrentFreshFor` | 15 phút |
| `CurrentMaxAge` | 1 giờ tuổi tối đa của bản thời tiết hiện tại |
| `ForecastFreshFor` | 1 giờ |
| `ForecastMaxAge` | 6 giờ tuổi tối đa, trong cùng ngày theo giờ Việt Nam |
| `RetryAfterFailure` | 1 phút trước khi thử lại nhà cung cấp |

Các mốc tuổi được tính từ lúc backend tải dữ liệu thành công. Đặt giá trị theo định dạng `hh:mm:ss` trong appsettings hoặc dùng biến môi trường, ví dụ `Weather__Cache__CurrentFreshFor=00:15:00`. API đánh dấu bản dùng lại sau lỗi bằng `isStale: true` và giữ `fetchedAt` gốc. Khi hết bản phù hợp, API trả `503`.

## Danh mục địa lý và nguồn dữ liệu

Áp dụng migration `AddHydrologyMetadata` trước khi khởi động bản backend này. Dùng `GET /api/v1/basins/{id}/branches` để lấy nhánh sông, rồi thêm `branchId` khi gọi danh sách trạm trong lưu vực. Trạm chưa phân nhánh vẫn có trong danh sách lưu vực. Thuộc tính `updateSourceStatus` cho biết trạm đã được liên kết với nguồn có khả năng cập nhật hay chưa.

Migration `RemoveLegacyHydrology` xóa sáu bảng quan trắc và mô phỏng XGBoost cũ. Sao lưu các bảng nếu cần lưu trữ trước khi chạy migration. Rollback chỉ tạo lại cấu trúc bảng, dữ liệu được phục hồi từ bản sao lưu. Dự báo hiện hành dùng [danh mục và ngưỡng GloFAS](docs/multi-basin/README.md).

## Tài khoản và phân quyền

Áp dụng migration `AddUserSessions` vào database mà bạn dùng để phát triển trước khi thử đăng nhập. Migration tạo bảng `user_sessions`.

| Endpoint | Quyền | Chức năng |
| --- | --- | --- |
| `POST /api/v1/auth/register` | Công khai | Đăng ký với `email`, `password`, `displayName`. Tài khoản mới có vai trò `USER`. |
| `POST /api/v1/auth/login` | Công khai | Đăng nhập bằng `email`, `password`. Trả `accessToken` và thời hạn phiên. |
| `POST /api/v1/auth/logout` | Đăng nhập | Thu hồi phiên hiện tại. |
| `GET /api/v1/me` và `PATCH /api/v1/me` | Đăng nhập | Xem hồ sơ hoặc đổi `displayName`. |
| `POST /api/v1/auth/change-password` | Đăng nhập | Gửi `currentPassword` và `newPassword`. Đổi mật khẩu thu hồi mọi phiên. |
| `POST /api/v1/auth/forgot-password` | Công khai | Gửi `email` để nhận token đặt lại mật khẩu khi SMTP đã được cấu hình. |
| `POST /api/v1/auth/reset-password` | Công khai | Dùng `token` trong email và `newPassword`. Token hết hạn sau 30 phút. |
| `PATCH /api/v1/admin/users/{id}/status` | `ADMIN` | Gửi `{"locked":true}` để khóa tài khoản `USER` hoặc `{"locked":false}` để mở khóa. |

Gửi token trong header `Authorization: Bearer <accessToken>` qua HTTPS. Phiên hết hạn sau 8 giờ, sau đó người dùng đăng nhập lại. Để cấp vai trò Admin cho một tài khoản đã đăng ký, chạy lệnh nội bộ trong thư mục `backend`:

```powershell
dotnet run --project FloodAI.Api --launch-profile https -- --promote-admin admin@example.com
```

Lệnh thu hồi phiên cũ khi đổi vai trò. Admin đăng nhập lại để nhận phiên mới.

Để bật email đặt lại mật khẩu, cấu hình `AuthSmtp:Host`, `AuthSmtp:Port`, `AuthSmtp:From` và thông tin `AuthSmtp:Username`, `AuthSmtp:Password` nếu máy chủ yêu cầu xác thực. Lưu thông tin xác thực trong User Secrets khi phát triển. Cổng mặc định là `587` với STARTTLS, cổng `465` dùng TLS ngay khi kết nối. Có thể đặt `Auth:DataProtectionKeysPath` nếu cần lưu khóa bảo vệ token ở thư mục riêng.

## Cộng đồng

Bài viết mới hoặc được cập nhật vào trạng thái `PENDING` để Admin duyệt trước khi lên bảng tin. Tác giả xem lại bài viết, bình luận và trạng thái trong các endpoint `/me`.

| Endpoint | Chức năng |
| --- | --- |
| `GET /api/v1/areas` | Danh mục khu vực hoạt động |
| `GET /api/v1/areas/{id}/posts` | Bảng tin công khai của khu vực và các khu vực con hoạt động |
| `GET /api/v1/posts/{id}` | Chi tiết bài công khai |
| `GET /api/v1/posts/{id}/comments` | Bình luận công khai của bài |
| `GET /api/v1/me/posts` và `GET /api/v1/me/posts/{id}` | Bài viết của người đăng nhập, kèm trạng thái và lý do từ chối nếu có |
| `GET /api/v1/me/comments` và `GET /api/v1/me/comments/{id}` | Bình luận của người đăng nhập |
| `POST /api/v1/posts`, `PATCH /api/v1/posts/{id}`, `DELETE /api/v1/posts/{id}` | Đăng bài, cập nhật trường được gửi hoặc xóa mềm bài của mình |
| `POST /api/v1/posts/{id}/comments`, `PATCH /api/v1/comments/{id}`, `DELETE /api/v1/comments/{id}` | Bình luận dưới bài công khai, sửa hoặc xóa mềm bình luận của mình |
| `POST /api/v1/posts/{id}/media` | Tải một ảnh qua `multipart/form-data` với trường `file` |
| `GET /api/v1/posts/{id}/media/{mediaId}`, `DELETE /api/v1/posts/{id}/media/{mediaId}` | Đọc ảnh theo quyền xem bài, hoặc xóa ảnh khỏi bài của mình |
| `POST /api/v1/content-reports` | Báo cáo đúng một bài hoặc bình luận công khai bằng `postId` hoặc `commentId` và `reason` |

Bảng tin hỗ trợ `type`, `from`, `to`, `page` và `pageSize`. Khoảng thời gian lọc theo ngày xuất bản, gồm `from` và loại trừ `to`. Trường `observedAt` và các mốc lọc dùng thời điểm ISO có múi giờ, ví dụ `2022-10-15T12:00:00+07:00`. Giá trị `postType` gồm `FLOOD_REPORT`, `WEATHER_UPDATE`, `DISCUSSION` và `OTHER`.

Mỗi bài có tối đa 5 ảnh JPEG, PNG hoặc WebP, mỗi ảnh tối đa 5 MiB. Backend lưu tệp riêng trên máy chạy API và kiểm tra quyền khi tải xuống. Đặt `CommunityMedia:RootPath` để chọn thư mục lưu trên máy chạy API. Mặc định là thư mục ứng dụng cục bộ của tài khoản chạy process, dưới `FloodAI/community-media`. DB hiện có hỗ trợ các endpoint này qua các bảng cộng đồng đã tạo.

### Kiểm duyệt và báo cáo

Người dùng đã đăng nhập có thể đăng bình luận và thấy bình luận xuất hiện ngay dưới bài công khai. Sửa bình luận đang công khai giữ nguyên trạng thái. Người dùng có thể báo cáo bình luận. Nếu Admin đã ẩn hoặc từ chối bình luận, bản sửa chuyển sang `PENDING` để được xem lại. Giới hạn tần suất ghi cộng đồng vẫn áp dụng. Trong hồ sơ riêng, tác giả có thể xem `moderationReason` khi nội dung bị ẩn hoặc từ chối.

| Endpoint Admin | Chức năng |
| --- | --- |
| `GET /api/v1/admin/moderation/queue?kind=post` | Bài viết chờ duyệt. Dùng `kind=comment` để xem bình luận cần duyệt lại. |
| `POST /api/v1/admin/posts/{id}/{decision}` | Duyệt, từ chối hoặc ẩn bài. |
| `POST /api/v1/admin/comments/{id}/{decision}` | Duyệt, từ chối hoặc ẩn bình luận. |
| `GET /api/v1/admin/content-reports` | Báo cáo chờ xử lý, ưu tiên nội dung có nhiều người báo cáo. Có thể lọc `postId` hoặc `commentId`. |
| `POST /api/v1/admin/content-reports/{id}/resolve` | Gửi `resolution` (`RESOLVED` hoặc `DISMISSED`) và `reason` (lý do xử lý). |
| `GET /api/v1/admin/content-reports/history` | Lịch sử báo cáo đã xử lý. Lọc theo `reportId`, `resolution` và một trong hai tham số `postId`, `commentId`. |
| `GET /api/v1/admin/moderation/history` | Nhật ký quyết định, có thể lọc `postId` hoặc `commentId`. |

Dùng `approve`, `reject` hoặc `hide` cho `decision`. `reject` và `hide` cần JSON chứa `reason`. Báo cáo chỉ tạo việc cần xem xét. Admin quyết định ẩn dựa trên nội dung và lý do vi phạm. Áp dụng migration `AddContentReportResolutionDetails` trước khi dùng luồng báo cáo với bản backend này.

## Theo dõi cá nhân

Các endpoint dưới đây yêu cầu Bearer token của người dùng. Dùng ID từ API danh mục khu vực hoặc trạm.

| Endpoint | Kết quả |
| --- | --- |
| `GET /api/v1/me/followed-areas` | Khu vực đang hoạt động mà tài khoản đang theo dõi |
| `PUT /api/v1/me/followed-areas/{areaId}` | Theo dõi khu vực |
| `DELETE /api/v1/me/followed-areas/{areaId}` | Bỏ theo dõi khu vực |
| `GET /api/v1/me/followed-areas/posts?page=1&pageSize=20` | Bài đã xuất bản ở các khu vực đang theo dõi và khu vực con đang hoạt động, mới nhất trước |
| `GET /api/v1/me/followed-stations` | Trạm đang theo dõi trong các lưu vực hoạt động, kèm ID để truy cập dữ liệu quan trắc |
| `PUT /api/v1/me/followed-stations/{stationId}` | Theo dõi trạm |
| `DELETE /api/v1/me/followed-stations/{stationId}` | Bỏ theo dõi trạm |

`PUT` và `DELETE` thành công trả `204`. Gửi lại `PUT` giữ thời điểm theo dõi ban đầu. `PUT` với đối tượng thiếu hoặc không hoạt động trả `404`.

## Quản trị danh mục

Các API bên dưới cần Bearer token của tài khoản `ADMIN`. Áp dụng migration `AddCatalogActions` vào cơ sở dữ liệu đích trước khi dùng các thao tác ghi và xem nhật ký.

| Endpoint | Chức năng |
| --- | --- |
| `GET`, `POST /api/v1/admin/catalog/{collection}`, `PUT /api/v1/admin/catalog/{collection}/{id}` | Liệt kê, thêm và cập nhật. Các collection là `basins`, `areas`, `branches`, `stations`, `sources` và `metrics`. |
| `PUT /api/v1/admin/catalog/stations/{id}/hydrology-links` | Gán hoặc xóa liên kết nhánh sông và nguồn cập nhật của trạm. |
| `GET /api/v1/admin/catalog/actions` | Xem nhật ký, có thể lọc `resourceType` như `BASIN` hoặc `FORECAST_BUNDLE`. |

Khi cập nhật danh mục, gửi đầy đủ trường của đối tượng. Mã danh mục, lưu vực của trạm, tên và loại nguồn, và loại đại lượng của metric được cố định sau khi tạo. Dùng `isActive: false` để tắt lưu vực, khu vực hoặc nguồn. Trạm thuộc lưu vực đã tắt sẽ bị ẩn khỏi API danh mục công khai. Trạm và đại lượng hiện dùng cấu trúc dữ liệu gốc, không có trường trạng thái riêng.

## Dự báo lưu lượng Vu Gia Thu Bồn

GloFAS Direct cung cấp tám ngày dự báo cho Nông Sơn và Thành Mỹ qua GET /api/v1/flow-forecasts/{stationCode}. Xem hợp đồng API, cách chạy bộ nghiên cứu và hướng dẫn lưu snapshot trong [tài liệu GloFAS Direct](docs/flow-direct/README.md).
