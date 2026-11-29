# Dự báo dòng chảy đa lưu vực

Backend dùng danh mục phiên bản hóa [forecast-locations.json](../../FloodAI.Business/Forecasting/forecast-locations.json). Area là mã hành chính tra cứu. Basin có mã lưu vực và danh sách nhánh sông. Forecast location có mã riêng, tọa độ tham chiếu, ô lưới, trạng thái, bằng chứng và bộ phân vị. Mã điểm là định danh ổn định cho URL, cache nghiệp vụ và snapshot. Danh mục dự báo không cấp phát ID trạm quan trắc của PostgreSQL.

## Phạm vi đang hỗ trợ

| Lưu vực | Điểm và mã | Ô GloFAS v4 | Trạng thái và quyết định |
|---|---|---|---|
| Vu Gia–Thu Bồn | Nông Sơn, nong_son | 15,725 N · 108,025 E | ACTIVE, giữ hợp đồng và bộ phân vị cũ. |
| Vu Gia–Thu Bồn | Thành Mỹ, thanh_my | 15,725 N · 107,775 E | ACTIVE, giữ hợp đồng và bộ phân vị cũ. |
| Sông Hồng | Sơn Tây, son_tay | 21,175 N · 105,525 E | ACTIVE. Cách điểm tham chiếu 2,70 km. Diện tích 136.317 km² so với 143.600 km². |
| Sông Ba | Củng Sơn, cung_son | 13,025 N · 108,975 E | ACTIVE. Cách điểm tham chiếu 3,37 km. Diện tích 12.427 km² so với 12.800 km². Củng Sơn là điểm đại diện được chọn cho lưu vực sông Ba. |
| Sông Ba | Phú Lâm, phu_lam | — | DRAFT. Có tài liệu nhận diện trạm, tọa độ và diện tích góp nước chưa được xác minh trong đợt này. |
| Sông Hương | Kim Long, kim_long | — | PENDING_VERIFICATION. Gọi được 8 ngày, còn thiếu diện tích tham chiếu độc lập để xác nhận ô theo tiêu chí hiện tại. |
| Đồng Nai | Tà Lài, ta_lai | — | PENDING_VERIFICATION. Bốn ô qua kiểm tra hình học, nhưng tỷ lệ ngày Q > 0 chỉ 85,93–93,31%, dưới tiêu chí 95% của thí điểm. Ô gần nhất có Q tối đa 12,58 m³/s. |

Sơn Tây và Củng Sơn đại diện cho đoạn sông trên lưới GloFAS. Chưa có đánh giá kỹ năng dự báo đối chiếu trực tiếp với chuỗi thực đo tại hai trạm này. P90/P95/P99 dùng trong forecast là mức tương đối theo cùng ô và mô hình.

| Điểm mới | P90 (m³/s) | P95 (m³/s) | P99 (m³/s) |
|---|---:|---:|---:|
| Sơn Tây | 7.815,28 | 9.884,53 | 15.119,64 |
| Củng Sơn | 523,81 | 761,08 | 1.573,49 |

Mỗi bộ mới gồm 5.844 ngày, 01/01/1997–31/12/2012, nội suy phân vị tuyến tính trên lưu lượng ngày Open-Meteo consolidated_v4. CSV và mã băm được lưu trong evidence. Registry không ghép ngưỡng thuộc ô khác hoặc phiên bản khác. Kim Long, Tà Lài, Phú Lâm trả THRESHOLD_UNAVAILABLE và trạng thái đăng ký khi truy vấn.

[Tọa độ và diện tích tham chiếu của Do và cộng sự](https://doi.org/10.15625/2615-9783/16980) · [Bản đồ JRC GloFAS v4](https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86) · [Tọa độ Kim Long](https://openjicareport.jica.go.jp/pdf/1000051593.pdf) · [Hồ sơ khảo sát](discovery/discovery.json) · [Các ô thay thế quanh Tà Lài](discovery/ta-lai-alternatives.json)

## Quy trình đăng ký điểm

1. Tạo bản ghi ứng viên gồm mã điểm, nguồn tọa độ, lưu vực, nhánh và diện tích lưu vực góp nước tại trạm nếu có. Mẫu đầu vào CLI nằm ở [candidates.json](candidates.json).
2. Chạy khảo sát từ thư mục backend. CLI đọc thư viện Python của gói ML để dùng lại trình tải, kiểm tra đơn vị và thời gian. Gói khảo sát giữ bản đồ JRC trong thư mục cache, xử lý tuần tự tối đa 12 ứng viên mỗi lần và có timeout, retry giới hạn ở client.
3. Đối chiếu tọa độ trả về trong dung sai 0,002°, kiểm tra đúng nhánh tại nguồn tham chiếu, khoảng cách ô ≤8 km, diện tích lưới lệch không quá 20% so với diện tích tham chiếu, ô kế tiếp theo LDD có diện tích tăng, và diện tích cộng từ mạng ô sai khác không quá 2% với diện tích JRC.
4. Yêu cầu chuỗi D0–D7 đầy đủ, GMT và m³/s. Bộ lịch sử cố định trong đợt này phải khớp ô, đủ mọi ngày và có ít nhất 95% ngày có Q dương. Ngưỡng 95% là tiêu chí sàng lọc tính liên tục cho các điểm thí điểm, không phải quy luật thủy văn áp dụng cho mọi sông. Mọi trường hợp thiếu hoặc không đạt vẫn ở trạng thái chờ.
5. Duyệt bằng chứng rồi đưa điểm đạt vào registry. Cờ promote chỉ đánh dấu đề xuất từ CLI sau khi toàn bộ phép kiểm tra đạt. CLI xuất báo cáo cùng CSV lịch sử và không sửa cấu hình đang chạy. Khi cần dùng danh mục riêng, cấu hình FlowForecast__RegistryPath và khởi động lại. Backend từ chối danh mục ACTIVE có ô chưa xác minh hoặc ngưỡng sai phiên bản, sai ô hay thiếu mẫu. Không tạo migration hoặc bản ghi Supabase cho danh mục JSON.

```
python -B inference/discover_glofas.py --candidates docs/multi-basin/candidates.json --maps ./.glofas-maps --output ./.glofas-discovery --promote son_tay --promote cung_son
```

## API và tích hợp Expo

| Endpoint | Dữ liệu |
|---|---|
| GET /api/v1/river-basins | Danh sách lưu vực và nhánh, cùng trạng thái danh mục. |
| GET /api/v1/river-basins/{basinCode} | Lưu vực và các điểm, gồm điểm ứng viên cùng trạng thái. |
| GET /api/v1/forecast-locations | Lọc theo basinCode, areaCode, status và provider. |
| GET /api/v1/flow-forecasts/{stationCode} | Giữ DTO cũ và các trường phân tích v2. HTTP 404 cho mã lạ và HTTP 422 cùng trạng thái khi điểm đã đăng ký nhưng chưa kích hoạt. |
| GET /api/v1/river-basins/{basinCode}/flow-summary | Danh sách tóm tắt theo điểm. Một điểm lỗi chỉ làm trạng thái của điểm đó thành UNAVAILABLE. |
| GET /api/v1/areas/{areaCode}/hydrology | Quan hệ có nguồn về trạm tham chiếu nằm trong địa phương. Trả UNMAPPED với danh sách rỗng cho mã chưa có ánh xạ. ImpactStatus là NOT_EVALUATED. |

Expo gọi hydrology khi chọn địa phương, tải chi tiết lưu vực để hiện nhánh và điểm, rồi gọi flow-forecasts cho điểm ACTIVE. Giữ danh sách yêu thích theo mã điểm ở bộ nhớ ứng dụng, để hiển thị trạng thái mới nếu registry thay đổi. Trên biểu đồ, dùng dailyForecasts, flowRiskReference và summary. Dùng dataQuality để phân biệt fallback với bản mới. Trạm quan trắc có danh mục và ID riêng. Phần Expo là hướng dẫn hợp đồng vì repo này chứa backend.

Hà Nội, Đắk Lắk, Đà Nẵng, Đồng Nai và Huế có liên kết tham chiếu. Liên kết giúp điều hướng đến lưu vực và không đánh giá ảnh hưởng ngập cho tỉnh, xã hoặc phường. Tóm tắt lưu vực giữ nguyên số liệu riêng từng điểm. officialAlertLevel và waterLevelM vẫn null. [OpenAPI](../openapi.v1.json) · [Mẫu Hà Nội](evidence/area-ha-noi.json) · [Mẫu sông Ba](evidence/basin-song-ba.json)

## Vận hành

- Mọi điểm dùng chung GlofasDataProvider và các analyzer đã có. Cache upstream theo provider, phiên bản, ô lưới, ngày UTC và cửa sổ 8 ngày. Hai mã dùng chung ô có thể dùng một lần fetch trong cùng tiến trình. Kết quả theo mã điểm, lịch sử revision và snapshot vẫn tách theo từng điểm. Snapshot chứa mã điểm, ô lưới, phiên bản, đường dẫn tương đối và DTO gồm các ngày mục tiêu, metadata và chất lượng.
- Tối đa bốn lượt tải upstream cùng lúc. Request lấy từ cache trong 15 phút mặc định; nguồn lỗi có khoảng chờ thử lại mặc định 1 phút và giữ fallback riêng từng mã điểm. Cache nằm trong tiến trình. Replica riêng có thể thực hiện thêm lần lấy.
- Bật FlowForecast__PrefetchEnabled=true để server lấy trước tự động. Chu kỳ FlowForecast__PrefetchInterval mặc định 00:30:00. Khi triển khai nhiều replica, bật lịch trên một replica để tránh nhân lưu lượng. Gắn volume bền vững cho FlowForecast__SnapshotRoot.
- Danh mục chỉ có các điểm đã khai báo. Các bản ghi dự báo không phát cảnh báo theo cấp báo động hoặc đánh giá ngập hành chính.

## Kiểm thử

```
dotnet test FloodAI.slnx
dotnet build FloodAI.slnx --no-restore
python -B FloodAI.Tests/multi_basin_smoke.py --dll FloodAI.Api/bin/Debug/net10.0/FloodAI.Api.dll --output ./.multi-basin-smoke
```

[Biên bản HTTP thật](evidence/result.json) · [Nông Sơn](evidence/nong_son.json) · [Thành Mỹ](evidence/thanh_my.json) · [Sơn Tây](evidence/son_tay.json) · [Củng Sơn](evidence/cung_son.json)


## Tệp thay đổi trong đợt này

| Khu vực | Tệp |
|---|---|
| API | FloodAI.Api/Program.cs, FloodAI.Api/Controllers/DirectFlowForecastsController.cs, FloodAI.Api/Controllers/ForecastGeographyController.cs |
| Khai báo dữ liệu và DTO | FloodAI.Business/FloodAI.Business.csproj, FloodAI.Business/Forecasting/forecast-locations.json, ForecastLocationRegistry.cs, DirectFlowContracts.cs |
| Luồng dự báo | FloodAI.Business/Forecasting/DirectFlowForecastService.cs, GlofasDataProvider.cs, FlowRiskEngine.cs, FlowForecastSnapshotStore.cs, ForecastTrendAnalyzer.cs, ForecastPrefetchService.cs |
| Khảo sát và kiểm thử | inference/discover_glofas.py, FloodAI.Tests/DirectFlowForecastTests.cs, FloodAI.Tests/multi_basin_smoke.py |
| Bàn giao | .gitignore, docs/openapi.v1.json, docs/frontend-handoff.md, docs/multi-basin gồm README, danh sách ứng viên, hồ sơ khảo sát, chuỗi baseline và bằng chứng API thật |
