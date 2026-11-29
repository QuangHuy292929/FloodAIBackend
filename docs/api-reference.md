# Hợp đồng API FloodAI

Các đường dẫn bên dưới bắt đầu bằng `/api/v1`. Xem [hướng dẫn tích hợp](frontend-handoff.md) để chọn URL theo môi trường, hoặc nhập [OpenAPI JSON](openapi.v1.json) để tra schema.

## Quy ước chung

- JSON dùng camelCase. Request có body JSON dùng `Content-Type: application/json`. Upload ảnh dùng `multipart/form-data`.
- Endpoint ghi **Đăng nhập** hoặc **ADMIN** cần header `Authorization: Bearer <accessToken>`. Token là chuỗi phiên, thời hạn 8 giờ. Dùng `expiresAt` để biết khi nào cần đăng nhập lại.
- `200` và `201` thường trả JSON, ngoại trừ tải ảnh trả dữ liệu nhị phân. `202` ở luồng quên mật khẩu và `204` có thể trả body rỗng. Kiểm tra status trước khi giải mã JSON.
- Danh sách có phân trang trả `{ "page": 1, "pageSize": 20, "hasNextPage": false, "items": [] }`. Trang bắt đầu từ 1. Chỉ lấy trang kế tiếp nếu `hasNextPage` là `true`. Danh mục thông thường trả mảng JSON. `pageSize` mặc định/tối đa là 20/50 cho cộng đồng, theo dõi và kiểm duyệt, 20/100 cho nhật ký và quan trắc Admin, 250/1.000 cho quan trắc công khai.

| Mã lỗi | Frontend xử lý |
| --- | --- |
| `400` | Dữ liệu không hợp lệ. Hiển thị lỗi theo trường nếu có `errors`. |
| `401` | Đăng nhập thất bại hoặc phiên thiếu, hết hạn hay bị thu hồi. Với endpoint yêu cầu đăng nhập, chuyển về màn hình đăng nhập. |
| `403` | Tài khoản thiếu quyền, ví dụ tài khoản USER truy cập API quản trị. |
| `404` | Tài nguyên thiếu, không công khai hoặc người dùng hiện tại không thể thấy. |
| `409` | Xung đột như email trùng, quá số ảnh, trạng thái kiểm duyệt đã đổi hoặc khóa danh mục bị trùng. |
| `422` | Chưa đủ điều kiện xử lý. Ví dụ khu vực chưa có tọa độ Weather, hoặc dự báo lịch sử thiếu dữ liệu, mô hình hay Q95. |
| `429` | Quá tần suất. Chờ rồi thử lại. Các nhóm xác thực có giới hạn, ghi cộng đồng và dự báo có chính sách riêng, mỗi chính sách 30 yêu cầu/phút/IP. |
| `503` | Nguồn thời tiết, dịch vụ dự báo hoặc email đặt lại mật khẩu không khả dụng. |

Lỗi thường theo `ProblemDetails` với `status`, `title`, `detail` nếu có. Lỗi xác thực đầu vào có thể thêm `errors` chứa mảng thông báo theo tên trường. Chuẩn bị thông báo mặc định nếu phản hồi lỗi có body rỗng.

## Thời tiết hiện tại

`GET /api/v1/weather/current?areaId=1` công khai và trả `200` cho khu vực hoạt động có tọa độ. Lấy ID từ `GET /api/v1/areas?hasWeatherLocation=true`. Thiếu hoặc sai `areaId` trả `400`. Khu vực không tồn tại hoặc bị tắt trả `404`. Khu vực chưa có tọa độ trả `422`. Khi Open-Meteo lỗi, quá thời gian chờ hoặc không trả được dữ liệu hợp lệ, API dùng bản cache còn trong giới hạn. Nếu hết bản phù hợp, API trả `503`.

Ví dụ phản hồi cho Hải Phòng.

```json
{
  "areaId": 1,
  "areaName": "Hải Phòng",
  "latitude": 20.86472,
  "longitude": 106.68333,
  "source": "Open-Meteo",
  "sourceUrl": "https://open-meteo.com/",
  "dataOrigin": "WEATHER_PROVIDER",
  "timeZone": "Asia/Ho_Chi_Minh",
  "validAt": "2026-11-26T16:15:00+00:00",
  "fetchedAt": "2026-11-26T16:18:00+00:00",
  "intervalSeconds": 900,
  "temperatureC": 19.8,
  "apparentTemperatureC": 21.7,
  "relativeHumidityPercent": 83,
  "precipitationMm": 0,
  "windSpeedKmh": 3.1,
  "windDirectionDegrees": 62,
  "weatherCode": 2,
  "isDay": false,
  "isStale": false
}
```

- `validAt` là mốc dữ liệu của nhà cung cấp. `fetchedAt` là thời điểm backend lấy được dữ liệu. Cả hai là thời điểm ISO 8601 có UTC offset. Dùng `timeZone` để hiển thị giờ Việt Nam.
- `intervalSeconds` là độ dài khoảng thời gian từ nhà cung cấp. Lượng mưa là tổng trong khoảng ngay trước `validAt`. Dữ liệu thời tiết được tính từ mô hình khí tượng của Open-Meteo. Ghi nguồn trên giao diện. [Tài liệu Open-Meteo](https://open-meteo.com/en/docs#current-weather)
- Các giá trị thời tiết từ `temperatureC` đến `isDay` có thể là `null` nếu nhà cung cấp thiếu giá trị. Giữ `0` là giá trị hợp lệ đối với lượng mưa. Dùng `weatherCode` để ánh xạ biểu tượng thời tiết theo bảng WMO của nhà cung cấp. [Bảng mã thời tiết](https://open-meteo.com/en/docs#api-documentation)

## Dự báo theo giờ và 7 ngày

`GET /api/v1/weather/forecast?areaId=1` là API công khai nhận ID khu vực hoạt động có tọa độ Weather. Mã phản hồi gồm `200`, `400`, `404`, `422` và `503`, cùng ý nghĩa với API thời tiết hiện tại. Phản hồi lỗi có dạng ProblemDetails.

| Phần phản hồi | Trường |
| --- | --- |
| Thông tin khu vực và nguồn | `areaId, areaName, latitude, longitude, source, sourceUrl, dataOrigin, timeZone, fetchedAt, isStale` |
| `hourly` | 168 mốc gồm `validAt, temperatureC, relativeHumidityPercent, precipitationMm, precipitationProbabilityPercent, windSpeedKmh, weatherCode` |
| `daily` | 7 ngày gồm `date, minTemperatureC, maxTemperatureC, precipitationMm, maxPrecipitationProbabilityPercent, weatherCode` |

- Chuỗi `hourly` bắt đầu từ **00:00 của hôm nay tại Việt Nam**, gồm cả các giờ đã qua trong ngày. `validAt` là ISO 8601 có offset `+07:00`. Nếu giao diện chỉ hiển thị các giờ sắp tới, lọc theo thời điểm hiện tại.
- `daily.date` là ngày địa phương theo định dạng `YYYY-MM-DD`. Hiển thị như ngày lịch và giữ nguyên ngày khi đổi múi giờ thiết bị. `fetchedAt` là thời điểm backend lấy dữ liệu.
- `precipitationMm` trong chuỗi giờ là lượng mưa trong giờ trước mốc `validAt`. Trong chuỗi ngày, đó là tổng lượng mưa của ngày. Các biến thời tiết có thể là `null` khi nhà cung cấp thiếu dữ liệu. Giữ `0` là giá trị riêng. [Tài liệu biến dự báo Open-Meteo](https://open-meteo.com/en/docs#api-documentation)

Ví dụ một phần tử của `hourly`.

```json
{
  "validAt": "2026-11-26T00:00:00+07:00",
  "temperatureC": 20.1,
  "relativeHumidityPercent": 82,
  "precipitationMm": 0,
  "precipitationProbabilityPercent": null,
  "windSpeedKmh": 6.2,
  "weatherCode": 2
}
```

### Trạng thái cache của hai API Weather

Phản hồi `200` của cả hai API luôn có `isStale`. Giá trị `false` gồm dữ liệu vừa tải hoặc bản cache còn thời hạn sử dụng bình thường. Giá trị `true` báo backend đã dùng bản cũ vì lần tải mới thất bại và bản cũ còn trong giới hạn tuổi. Khi đó, hiện **Dữ liệu cập nhật lần cuối** cùng `fetchedAt` gốc. Trạng thái này độc lập với `validAt` của nhà cung cấp.

Dự báo chỉ dùng bản cache khớp với ngày hiện tại ở Việt Nam. Khi tọa độ khu vực đổi, backend dùng tọa độ mới để tra cache. Nếu trả `503`, hiển thị trạng thái tạm thời không lấy được thời tiết và cho phép người dùng thử lại sau. Backend chờ theo `Weather:Cache:RetryAfterFailure` giữa các lần thử lại cho cùng mục cache.

## Dự báo lưu lượng Vu Gia Thu Bồn

Gọi GET /api/v1/flow-forecasts/nong_son hoặc GET /api/v1/flow-forecasts/thanh_my để lấy 8 ngày lưu lượng GloFAS v4. API công khai nhận mã điểm cố định, trả m³/s, ngày GMT, tín hiệu phân vị, giờ tải và mã snapshot. Trường officialAlertLevel có giá trị null. Mã 404 chỉ mã điểm không hỗ trợ. Mã 503 thể hiện dữ liệu hoặc lưu trữ tạm thời không khả dụng. [Hợp đồng và ví dụ thực tế](flow-direct/README.md)

## Danh mục, quan trắc và dự báo

Tất cả endpoint trong mục này công khai.

| Endpoint | Kết quả |
| --- | --- |
| `GET /basins` | `200` mảng lưu vực hoạt động gồm `id, code, name, description`. |
| `GET /basins/{id}/branches` | `200` mảng nhánh sông `id, basinId, code, name` của lưu vực đang hoạt động. |
| `GET /basins/{id}/stations` | `200` mảng trạm gồm `id, code, name, type, latitude, longitude, riverBranchId, updateSourceStatus`. Có thể lọc theo `branchId`. |
| `GET /stations/{id}/metrics` | `200` mảng `code, name, quantityType, unit`. Đơn vị của bộ demo có thể là `null`. |
| `GET /stations/{id}/observations` | `200` trang quan trắc. Gửi `metric, from, to` và tùy chọn `page, pageSize, sourceId, dataOrigin`. |
| `GET /stations/{id}/models` | `200` mảng `version, horizonHours` của mô hình đang bật. Mảng rỗng nếu trạm chưa có mô hình hoạt động. |
| `POST /forecasts/historical` | `200` lượt dự báo mới. Gửi `stationId, issueTimeLocal`. |

Ví dụ quan trắc: `GET /api/v1/stations/1/observations?metric=water_level&from=2021-01-01&to=2021-01-02&pageSize=1`.

- `from` bao gồm, `to` loại trừ. Dùng ngày ISO hoặc giờ ISO theo dữ liệu nguồn. Các mốc như `2021-01-01T08:00:00` đi dưới dạng chuỗi, giữ nguyên giá trị đồng hồ và bỏ qua chuyển đổi múi giờ của trình duyệt.
- Mỗi điểm gồm `timestampLocal, valueRaw, qualityStatus, availableAt, source, dataOrigin, unit, unitStatus, ingestedAt`. `source` gồm `id, name, url, sourceType, timeBasis`. Có thể lọc `dataOrigin` theo `OBSERVED` (thực đo), `ESTIMATED` (ước tính hoặc nội suy), `UNCLASSIFIED` (chưa phân loại) hoặc `SYNTHETIC` (mô phỏng, chỉ trả khi yêu cầu rõ). Mốc thiếu không tạo điểm giá trị 0.
- `unitStatus=UNVERIFIED` khi `unit=null`. Đơn vị trong danh sách đại lượng chỉ được điền khi các điểm của đại lượng ở trạm có cùng đơn vị đã xác minh. `availableAt` và `ingestedAt` là thời điểm có offset nếu biết. Quan trắc Văn Úc có xuất xứ `OBSERVED`, trạng thái `SOURCE_UNVERIFIED`, giữ số và giờ nguồn.
- `source.timeBasis` gồm `SOURCE_LOCAL_UNVERIFIED`, `VIETNAM_LOCAL` hoặc `UTC`. Khi truy vấn có nhiều quy ước giờ, `timeBasis` cấp trang là `PER_SOURCE`. Bộ lọc khoảng thời gian áp dụng lên đồng hồ của từng nguồn. Khi vẽ biểu đồ, dùng `sourceId` để lấy từng chuỗi và đọc `source.timeBasis` trước khi so sánh giờ.
- `updateSourceStatus=CONFIGURED` nghĩa là trạm có liên kết tới nguồn đang hoạt động và hỗ trợ cập nhật. `NOT_CONNECTED` nghĩa là chưa có cấu hình như vậy. Trạng thái cấu hình không xác nhận đã nhận được số liệu mới.
- Nút dự báo dùng mốc đầu giờ giữa 2021 và 2022 theo dữ liệu nguồn, định dạng chính xác `YYYY-MM-DDTHH:mm:ss` với phút và giây đều bằng 0. Gửi chuỗi như `2022-10-15T12:00:00`, không gắn `Z` hoặc offset. Backend cần 48 mốc liên tiếp cho mực nước và lưu lượng Trung Trang cùng mực nước Hòn Dấu.
- Phản hồi dự báo gồm `runId, stationId, issueTimeLocal, timeBasis, modelVersion, modelBundleHash, inputHash, sourceName, dataQualityStatus, unitStatus, thresholdType, thresholdSource, thresholdValueRaw, predictions`. Mỗi phần tử `predictions` gồm `horizonHours, targetTimeLocal, predictedWaterLevelRaw, observedWaterLevelRaw, warningStatus`. Thực đo có thể là `null`. `warningStatus` có giá trị `NORMAL` hoặc `THRESHOLD_EXCEEDED` khi dự báo lớn hơn hoặc bằng Q95. Chú thích giao diện là **so với ngưỡng nghiên cứu**.
- API gọi worker cho từng request hợp lệ. Nếu worker không hoạt động, yêu cầu trả `503` kể cả với thời điểm từng chạy.

Ví dụ điểm dự báo +1 giờ trong mảng `predictions`.

```json
{
  "horizonHours": 1,
  "targetTimeLocal": "2022-10-15T13:00:00",
  "predictedWaterLevelRaw": 134.6441650390625,
  "observedWaterLevelRaw": 132,
  "warningStatus": "NORMAL"
}
```

## Xác thực và hồ sơ

| Quyền | Endpoint | Body và kết quả |
| --- | --- | --- |
| Công khai | `POST /auth/register` | `{ email, password, displayName }` → `201` hồ sơ. Tài khoản mới có vai trò `USER`. |
| Công khai | `POST /auth/login` | `{ email, password }` → `200` với `accessToken, tokenType, expiresAt, user`. |
| Đăng nhập | `POST /auth/logout` | Body rỗng → `204`. Thu hồi phiên hiện tại. |
| Đăng nhập | `GET /me` | `200` hồ sơ hiện tại. |
| Đăng nhập | `PATCH /me` | `{ displayName }` → `200` hồ sơ đã cập nhật. |
| Đăng nhập | `POST /auth/change-password` | `{ currentPassword, newPassword }` → `204`. Đăng nhập lại sau khi đổi. |
| Công khai | `POST /auth/forgot-password` | `{ email }` → `202` khi dịch vụ gửi đã được cấu hình. Dùng chung thông báo cho mọi email. |
| Công khai | `POST /auth/reset-password` | `{ token, newPassword }` → `204`. Mã gửi qua email, dùng một lần trong 30 phút. |
| ADMIN | `GET /admin/users` | `200` danh sách tài khoản. Hỗ trợ `search, role, status, page, pageSize`. |
| ADMIN | `GET /admin/users/{id}` | `200` hồ sơ theo ID. Trả `404` nếu không tìm thấy. |
| ADMIN | `PATCH /admin/users/{id}/status` | `{ locked: true }` để khóa `USER`, `false` để mở khóa. Trả `200` hồ sơ. |

Hồ sơ gồm `id, email, displayName, role, status, createdAt`. Vai trò gồm `USER, ADMIN`, trạng thái gồm `ACTIVE, LOCKED`. Mật khẩu mới dài 12–128 ký tự. `displayName` tối đa 100 ký tự. Đổi hoặc đặt lại mật khẩu thu hồi các phiên. Khi khóa tài khoản `USER`, backend thu hồi toàn bộ phiên đăng nhập. Mở khóa cho phép người dùng đăng nhập lại.

Danh sách Admin tìm theo một phần email hoặc tên hiển thị, không phân biệt chữ hoa và chữ thường. Kết quả xếp tài khoản mới nhất trước. Phản hồi gồm `page, pageSize, hasNextPage, items`. Trang bắt đầu từ 1, mặc định 20 và tối đa 50 mục mỗi trang. Dùng `role=USER&status=ACTIVE` để chọn tài khoản đủ điều kiện phân công kiểm duyệt viên. Ví dụ `GET /api/v1/admin/users?search=example&role=USER&status=ACTIVE&page=1`.

Ví dụ đăng nhập bằng tài khoản thử đã được đăng ký, sau đó lấy hồ sơ bằng `accessToken` nhận được.

```http
POST /api/v1/auth/login
Content-Type: application/json

{"email":"frontend@example.test","password":"ReplaceWithDemoPassword"}
```

```http
GET /api/v1/me
Authorization: Bearer <accessToken>
```

## Cộng đồng

| Quyền | Endpoint | Body và kết quả |
| --- | --- | --- |
| Công khai | `GET /areas` | `200` mảng khu vực hoạt động gồm `id, parentId, code, name, level, weatherLatitude, weatherLongitude`. Tùy chọn `search` và `hasWeatherLocation`. |
| Công khai | `GET /areas/{id}/posts` | `200` bảng tin theo khu vực và khu vực con hoạt động. Lọc theo `type, from, to, page, pageSize`. |
| Công khai | `GET /posts/{id}` | `200` chi tiết bài đã xuất bản. |
| Công khai | `GET /posts/{id}/comments` | `200` danh sách bình luận công khai có phân trang. |
| Đăng nhập | `GET /me/posts`, `GET /me/posts/{id}` | `200` danh sách hoặc chi tiết bài của mình. |
| Đăng nhập | `GET /me/comments`, `GET /me/comments/{id}` | `200` danh sách hoặc chi tiết bình luận của mình. |
| Đăng nhập | `POST /posts` | `{ areaId, stationId?, title, content, postType, observedAt }` → `201` bài chờ duyệt. |
| Tác giả | `PATCH /posts/{id}` | Gửi các trường cần sửa → `200` bài chờ duyệt. `stationId: null` bỏ liên kết trạm. |
| Tác giả | `DELETE /posts/{id}` | Body rỗng → `204`, xóa mềm. |
| Đăng nhập | `POST /posts/{id}/comments` | `{ content }` → `201` bình luận hiển thị ngay trên bài công khai. |
| Tác giả | `PATCH /comments/{id}`, `DELETE /comments/{id}` | PATCH nhận `{ content }`, DELETE body rỗng. Cả hai trả `204`. |
| Tác giả | `POST /posts/{postId}/media` | Multipart trường `file` → `201` với `id, mediaType, sortOrder`. |
| Theo quyền xem bài | `GET /posts/{postId}/media/{mediaId}` | `200` dữ liệu ảnh. Với bài chưa công khai, tác giả hoặc ADMIN gửi Bearer token. |
| Tác giả | `DELETE /posts/{postId}/media/{mediaId}` | Body rỗng → `204`. |
| Đăng nhập | `POST /content-reports` | `{ postId, reason }` hoặc `{ commentId, reason }` → `201` với `id, status`. |

- `GET /api/v1/areas?search=hai%20phong&hasWeatherLocation=true` tìm khu vực có tọa độ Weather. `search` tìm theo tên hoặc mã, tối đa 100 ký tự, hỗ trợ có dấu hoặc không dấu. Với danh sách khu vực cộng đồng, bỏ bộ lọc tọa độ. `weatherLatitude` và `weatherLongitude` cùng là `null` khi chưa cấu hình.
- `postType` và bộ lọc `type` nhận `FLOOD_REPORT, WEATHER_UPDATE, DISCUSSION, OTHER`. Tiêu đề tối đa 160 ký tự, nội dung bài 5.000, bình luận 2.000, lý do báo cáo 1.000.
- `observedAt` và `from/to` của **cộng đồng** dùng ISO có offset, ví dụ `2022-10-15T12:00:00+07:00`. Khi đưa offset vào query string, dùng `URLSearchParams` để mã hóa dấu `+`. Bộ lọc bảng tin chạy trên `publishedAt`, bao gồm `from` và loại trừ `to`.
- Bài mới hoặc sửa có trạng thái `PENDING`. Danh sách công khai chỉ thấy nội dung `APPROVED` đã xuất bản. Tác giả đọc trạng thái, `moderationReason` và `rejectionReason` qua `/me`. Bình luận mới hiển thị ngay dưới bài công khai. Sửa bình luận `APPROVED` giữ nguyên trạng thái. Bản sửa bình luận `HIDDEN` hoặc `REJECTED` chuyển sang `PENDING` để Admin xem lại.
- Đối tượng bài gồm `id, areaId, stationId, author, title, content, postType, observedAt, moderationStatus, publishedAt, moderationReason, rejectionReason, media`. Bình luận gồm `id, postId, author, content, moderationStatus, createdAt, publishedAt, moderationReason, rejectionReason`. `author` gồm `id, displayName`.
- Tối đa 5 ảnh mỗi bài, 5 MiB mỗi ảnh, định dạng JPEG, PNG hoặc WebP. Dùng `FormData` và để trình duyệt đặt header multipart. Với ảnh cần Bearer token, dùng `fetch` lấy blob để hiển thị.

## Theo dõi cá nhân

Tất cả endpoint cần đăng nhập. PUT và DELETE trả `204` với body rỗng. GET trả `200`.

| Endpoint | Chức năng |
| --- | --- |
| `GET /me/followed-areas` | Mảng khu vực theo dõi đang hoạt động. |
| `PUT /me/followed-areas/{areaId}`, `DELETE /me/followed-areas/{areaId}` | Theo dõi hoặc bỏ theo dõi khu vực. |
| `GET /me/followed-areas/posts` | Trang bài đã xuất bản ở các khu vực theo dõi và khu vực con. Nhận `page, pageSize`. |
| `GET /me/followed-stations` | Mảng trạm theo dõi thuộc lưu vực đang hoạt động. |
| `PUT /me/followed-stations/{stationId}`, `DELETE /me/followed-stations/{stationId}` | Theo dõi hoặc bỏ theo dõi trạm. |

Mỗi mục trong danh sách theo dõi có `followedAt`. Gửi lại PUT giữ thời điểm theo dõi ban đầu. PUT trả `404` nếu đối tượng không khả dụng.

## Kiểm duyệt

Các API dưới `/admin` yêu cầu `ADMIN`.

| Endpoint | Body và kết quả |
| --- | --- |
| `GET /admin/moderation/queue` | `200` danh sách chờ, lọc `kind=post` (mặc định) hoặc `kind=comment`. |
| `POST /admin/posts/{id}/{decision}` | `204` sau khi xử lý. `decision` gồm `approve, reject, hide`. |
| `POST /admin/comments/{id}/{decision}` | `204` sau khi xử lý. Cùng quy tắc như quyết định cho bài. |
| `GET /admin/content-reports` | `200` danh sách báo cáo chờ, có `pendingReporterCount` để hiển thị số người báo cáo khác nhau. |
| `POST /admin/content-reports/{id}/resolve` | `{ resolution, reason }` → `204`. Nhận `RESOLVED` hoặc `DISMISSED`. |
| `GET /admin/content-reports/history` | `200` trang báo cáo đã xử lý, mới nhất trước. Lọc `reportId`, `resolution` và một trong hai tham số `postId`, `commentId`. |
| `GET /admin/moderation/history` | `200` trang nhật ký có `adminId, postId, commentId, action, reason, createdAt`. |

`reject` và `hide` cần body `{ reason }`, `approve` có thể gửi body rỗng. Các danh sách nhận `page, pageSize`. Báo cáo và nhật ký nhận tối đa một bộ lọc trong `postId, commentId`. Việc gửi hoặc xử lý báo cáo không tự ẩn nội dung. Admin dùng quyết định `hide` khi cần.

Khi xử lý báo cáo, `reason` là lý do của Admin, bắt buộc và tối đa 1.000 ký tự. Yêu cầu dùng ID báo cáo trong hàng đợi. Báo cáo đã xử lý trả `409` nếu gửi lại quyết định. Ví dụ body.

```json
{
  "resolution": "DISMISSED",
  "reason": "Đã kiểm tra nội dung và không thấy vi phạm."
}
```

Lịch sử gồm `id, reporterId, postId, commentId, parentPostId, reportReason, resolution, resolutionReason, resolvedById, resolvedAt`. `reportReason` là lý do của người báo cáo. `resolutionReason` và `resolvedAt` có thể là `null` với báo cáo đã xử lý từ trước khi có migration. Dùng `resolvedAt` để hiển thị thời điểm xử lý. Các bản ghi chưa biết thời điểm được xếp sau các bản ghi có thời điểm.

### Phân công và kiểm duyệt theo khu vực

| Endpoint | Quyền và kết quả |
| --- | --- |
| `GET /admin/areas/{areaId}/moderators` | Admin xem phân công đang hiệu lực, gồm `userId, displayName, areaId, assignedById, assignedAt`. |
| `PUT /admin/areas/{areaId}/moderators/{userId}` | Admin phân công tài khoản `USER` đang hoạt động cho địa phương đang hoạt động. Trả `204`, gửi lại giữ lần phân công hiện tại. |
| `DELETE /admin/areas/{areaId}/moderators/{userId}` | Admin thu hồi phân công. Trả `204` kể cả khi đã thu hồi. |
| `GET /moderation/queue` | Hàng chờ có phân trang. Dùng `kind=post` hoặc `kind=comment` cho bản sửa bình luận chờ duyệt lại. |
| `POST /moderation/posts/{id}/{decision}` | Duyệt, từ chối hoặc ẩn bài trong vùng phụ trách. |
| `POST /moderation/comments/{id}/{decision}` | Ẩn bình luận hoặc duyệt, từ chối bản sửa đang chờ. |
| `GET /moderation/reports` | Danh sách báo cáo chờ của các địa phương được giao, phân trang và ưu tiên theo số người báo cáo khác nhau. |
| `POST /moderation/reports/{id}/resolve` | Gửi `{ resolution, reason }` như API Admin. Ẩn nội dung là thao tác riêng. |
| `GET /moderation/posts/{postId}/media/{mediaId}` | Tải ảnh kiểm duyệt bằng Bearer token, kể cả ảnh thuộc bài chưa xuất bản. |

Các API dùng prefix `/api/v1`. Kiểm duyệt viên dùng chính tài khoản `USER` đã được phân công. Phạm vi bao gồm địa phương được giao và các địa phương con đang hoạt động. Bài đổi địa phương chuyển sang phạm vi mới. Bình luận, ảnh và báo cáo kế thừa địa phương của bài gốc. Admin dùng `GET /admin/moderation/queue?unassigned=true` để tìm hàng chờ ở các địa phương chưa có người phụ trách còn hiệu lực.

Các API `/moderation` trả `401` khi thiếu phiên hợp lệ và `403` khi tài khoản chưa được phân công, đã bị thu hồi toàn bộ phân công hoặc thực hiện quyết định trên nội dung hay báo cáo của mình. Đối tượng ngoài phạm vi trả `404`. Gửi quyết định khi người khác đã xử lý trả `409`. Nhật ký Admin dùng trường `adminId` hiện có để ghi ID người xử lý, bao gồm kiểm duyệt viên khu vực.

## Quản trị danh mục

Các API dưới `/admin` yêu cầu `ADMIN`. Với mỗi nhóm dưới đây, dùng `GET /admin/catalog/{collection}` để liệt kê (`200`), `POST /admin/catalog/{collection}` để tạo (`201`) và `PUT /admin/catalog/{collection}/{id}` để cập nhật đầy đủ (`200`). Gửi các trường trạng thái tường minh khi sửa.

| Collection | JSON cho POST và PUT |
| --- | --- |
| `basins` | `code, name, description?, isActive` |
| `areas` | `code, name, level, parentId?, isActive` |
| `branches` | `code, name, basinId`. Mã nhánh duy nhất trong mỗi lưu vực. |
| `stations` | `code, name, type, basinId, areaId, latitude?, longitude?` |
| `sources` | `name, sourceType, url?, isActive, timeBasis?, supportsUpdates?`. Phản hồi trả `status` là `ACTIVE` hoặc `INACTIVE`. Nguồn CSV lịch sử không gắn cờ cập nhật. |
| `metrics` | `code, name, quantityType` |

Mã danh mục, lưu vực của trạm, tên và loại nguồn, loại đại lượng của metric là các khóa ổn định khi sửa. Trường có dấu `?` là tùy chọn. Trạng thái lưu vực, khu vực và nguồn có thể được cập nhật qua `isActive`.

| Endpoint | Body và kết quả |
| --- | --- |
| `PUT /admin/catalog/areas/{id}/weather-location` | `{ latitude, longitude }` → `200` khu vực. Gửi đủ hai trường, theo phạm vi −90…90 và −180…180, hoặc đặt cả hai thành `null` để xóa tọa độ. |
| `PUT /admin/catalog/stations/{id}/hydrology-links` | `{ riverBranchId, updateSourceId }` → `200`. Gửi cả hai trường, đặt `null` để bỏ liên kết. Nhánh phải cùng lưu vực, nguồn phải hoạt động và hỗ trợ cập nhật. |
| `GET /admin/catalog/observations` | `200` trang quan trắc, có bộ lọc `stationId, qualityStatus, page, pageSize`. |
| `PUT /admin/catalog/observations/{id}/metadata` | `{ qualityStatus, availableAt }` → `200`. Dùng ISO có offset hoặc `null` để xóa `availableAt`. Các trạng thái gồm `SOURCE_UNVERIFIED, VALID, SUSPECT, INVALID`. |
| `GET /admin/catalog/actions` | `200` trang nhật ký gồm `id, adminId, action, resourceType, resourceKey, createdAt`. Lọc `resourceType, page, pageSize`. |
| `GET /admin/stations/{stationId}/models` | `200` mảng `id, version, horizonHours, artifactPath, manifestHash, isActive`. |
| `POST /admin/stations/{stationId}/models/register-van-uc` | Body rỗng → `204`. Cần dữ liệu Văn Úc và worker đang chạy. |
| `PATCH /admin/stations/{stationId}/models/{version}/status` | `{ isActive: true/false }` → `204`. Đổi trạng thái tất cả kỳ trong phiên bản. |
| `GET /admin/stations/{stationId}/thresholds` | `200` mảng `id, thresholdType, valueRaw, source, unitStatus, isActive`. |
| `PATCH /admin/stations/{stationId}/thresholds/{thresholdId}/status` | `{ isActive: true/false }` → `204`. |

API metadata giữ nguyên giá trị và giờ đo gốc. Dự báo bỏ qua bản ghi `SUSPECT` và `INVALID` khi lấy đầu vào và thực đo đối chiếu. Góc nhìn Admin về mô hình gồm cả phiên bản đã tắt.
