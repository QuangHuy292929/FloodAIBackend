# GloFAS Direct cho Nông Sơn và Thành Mỹ

Xem [Forecast API v2](forecast-v2.md) để tích hợp các trường xu hướng, revision và chất lượng dữ liệu mới.

> **Engine LISFLOOD (tuỳ chọn):** đặt `FlowForecast:Engine=LISFLOOD` và `FlowForecast:LisfloodBaseUrl` để dùng LISFLOOD cục bộ với forcing dự báo mưa thay Open-Meteo. Hợp đồng API không đổi. Xem `../ml/lisflood_glofas/README.md`.

FloodAI cung cấp dự báo ngày từ Open-Meteo cho hai ô lưới đại diện ở Vu Gia–Thu Bồn. Mỗi giá trị là lưu lượng của đoạn sông trên lưới GloFAS. Tín hiệu dòng chảy cao dựa trên phân vị lịch sử của đúng ô lưới. Chưa có phép chuyển đổi Q–H đã xác minh hoặc đánh giá kỹ năng vận hành độc lập.

## API dành cho ứng dụng

| Endpoint | Điểm tham chiếu | Ô lưới GloFAS v4 | Diện tích góp nước lưới / tham chiếu |
|---|---|---|---:|
| GET /api/v1/flow-forecasts/nong_son | Nông Sơn · Thu Bồn | 15,725°N · 108,025°E | 3.296,6 / 3.155 km² |
| GET /api/v1/flow-forecasts/thanh_my | Thành Mỹ · Vu Gia | 15,725°N · 107,775°E | 1.960,1 / 1.850 km² |

Hai ô dùng lại kết quả kiểm tra hướng dòng và diện tích góp nước từ dữ liệu JRC đã đóng băng. Luồng Direct yêu cầu đúng tọa độ và kiểm tra vị trí trả về trong dung sai 0,002°. Điểm Thành Mỹ dùng ô đã qua kiểm tra thủy văn, vì ô gần tọa độ trạm hơn có lưu lượng sai quy mô. [Bản đồ tĩnh GloFAS v4](https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86)

Endpoint công khai, dùng station code cố định và hoạt động độc lập với danh mục PostgreSQL. Hợp đồng camelCase được sinh vào OpenAPI của backend. Một phản hồi 200 có các trường sau.

| Trường | Nội dung |
|---|---|
| stationCode, stationName, basinCode, riverBranchCode, grid | Điểm tham chiếu, lưu vực, nhánh sông và định danh ô. |
| forecastMode, dataOrigin | DIRECT và MODEL_FORECAST. |
| source, sourceProduct, sourceUrl, modelVersion | OPEN_METEO_GLOFAS, forecast_v4, tài liệu nguồn và glofas_v4. Open-Meteo không kèm bản v4.x cụ thể của từng chuỗi. |
| fetchedAt, snapshotId | Giờ UTC hoàn tất nhận dữ liệu và mã bản lưu tương ứng. |
| providerUpdate | Trạng thái metadata toàn mô hình cùng thời điểm khởi tạo, sửa dữ liệu và cập nhật nếu đọc được. Luồng đọc metadata trước và sau tải để phát hiện thay đổi. |
| issuedAt | null. Giờ chạy ở metadata cấp mô hình chưa gắn trực tiếp với chuỗi trả về. |
| dischargeUnit, dayBasis | m3/s, GMT_PROVIDER_DAILY_LABEL. |
| predictions | Tám ngày liên tiếp D0–D7. Mỗi phần tử có targetDateUtc, daysFromRetrievalDateUtc, dischargeM3s, flowSignal và ensemble nếu nguồn có. Day offset tính từ ngày UTC tải về. |
| flowRiskReference | Phiên bản, ô lưới, nguồn lịch sử, giai đoạn, cách tính, mã băm chuỗi huấn luyện gốc và giá trị P90/P95/P99. |
| waterLevelM, officialAlertLevel | null. |
| limitations | Mã giới hạn để ứng dụng hiển thị cùng kết quả. |

Ngày trong targetDateUtc là nhãn ngày GMT của sản phẩm. Ứng dụng có thể hiển thị fetchedAt theo giờ Việt Nam. D0–D7 không đại diện cho lead tính từ giờ chạy. **Luồng không phát thông báo công khai hay ánh xạ tín hiệu thành báo động I/II/III.** [Open-Meteo Flood API](https://open-meteo.com/en/docs/flood-api) · [Giờ cập nhật mô hình](https://open-meteo.com/en/docs/model-updates)

## Flow Risk Engine

Ngưỡng là phân vị thực nghiệm nội suy tuyến tính trên lưu lượng ngày của Open-Meteo consolidated_v4 giai đoạn 1997–2012. Phiên bản lớn v4 và ô lưới phải khớp với Direct. Ngưỡng đã cố định từ bộ lịch sử nghiên cứu v1 và được kiểm tra lại từ CSV gốc. Hai sản phẩm reanalysis và forecast có thể khác phân phối. Các ngưỡng biểu thị tín hiệu thống kê trên ô lưới.

| Điểm | P90 m³/s | P95 m³/s | P99 m³/s |
|---|---:|---:|---:|
| Nông Sơn | 516,61 | 875,697 | 2.217,9787 |
| Thành Mỹ | 206,346 | 337,84 | 880,3342 |

Tại hoặc trên P99 trả EXTREME_FLOW_SIGNAL, từ P95 trả HIGH_FLOW, từ P90 trả ELEVATED_FLOW. Giá trị thấp hơn P90 trả BELOW_P90. Luồng từ chối giá trị âm, vô hạn, null ở cột lưu lượng chính, sai đơn vị, sai ô hoặc sai dãy ngày. Kiểm tra thứ tự P25 ≤ median ≤ P75 khi có các thống kê tương ứng. Không đặt trần tùy ý cho lưu lượng cực trị hợp lệ về định dạng.

## Độ phủ Consolidated v4

Ngày 29/11/2026, truy vấn Open-Meteo tại hai ô cho giai đoạn 20/05/2025–31/08/2026 chỉ có 12 giá trị hữu hạn ở mỗi ô, kết thúc **31/05/2025**. Ngày 01/06/2025 trả null. Người duy trì Open-Meteo xác nhận vào tháng 8/2025 rằng kho của họ đã được cập nhật đến tháng 5/2025. Chưa có thông tin công khai xác nhận lý do lần nhập sau dừng ở đâu hoặc ngày cập nhật tiếp theo. [Thảo luận của Open-Meteo](https://github.com/open-meteo/open-meteo/discussions/1454) · [Kết quả truy vấn và điều kiện EWDS](evidence/coverage-audit.json)

Copernicus mô tả Consolidated được sản xuất từ ERA5 đã chốt và cập nhật theo tháng với độ trễ thường khoảng **2–3 tháng**. Intermediate chạy từ ERA5T theo ngày. Khi lọc riêng các điều kiện công khai của EWDS theo **version_4_0 → consolidated → time_mean → average_river_discharge_in_the_last_24_hours**, danh mục có tháng **06/2025, 12/2025 và 06/2026**. Đây là phạm vi yêu cầu tải mà danh mục công bố. Chưa tải GRIB cho từng ngày và hai ô qua EWDS vì việc tải cần tài khoản và chấp thuận giấy phép. Kết quả đủ để phân biệt mốc của kho Open-Meteo với độ trễ thường lệ của toàn sản phẩm. Phiên bản lịch sử v5 phát hành riêng và không được trộn vào ngưỡng v4. [Danh mục EWDS](https://ewds.climate.copernicus.eu/datasets/cems-glofas-historical?tab=overview) · [Điều kiện yêu cầu dữ liệu](https://ewds.climate.copernicus.eu/api/catalogue/v1/collections/cems-glofas-historical/constraints.json) · [Tài liệu phương pháp độ trễ](https://doi.org/10.5194/essd-12-2043-2020) · [Thay đổi API và phiên bản](https://confluence.ecmwf.int/spaces/CEMS/pages/699325478/Changes%2Bto%2Bthe%2BEWDS%2BAPI%2BRequest%2Bto%2Bdownload%2BGloFAS%2BHistorical)

## Vận hành và lưu snapshot

- Chạy backend theo README. FlowForecast__SnapshotRoot có thể trỏ vào thư mục lưu trữ bền vững có quyền ghi của tiến trình. Mặc định lưu trong App_Data/flow-forecast-snapshots, tương đối với thư mục nội dung backend. Khi chạy container, gắn volume vào đường dẫn đã cấu hình.
- Mỗi lần nhận và kiểm tra thành công một chuỗi mới, backend lưu một tệp JSON bất biến theo mã trạm, ngày UTC và mã snapshot rồi trả kết quả. Tệp chứa DTO, URL truy vấn, metadata trước/sau và phản hồi gốc ở Base64 kèm SHA-256. Tên snapshot mới có mã ngẫu nhiên. Cơ chế đổi tên trong cùng thư mục giữ tệp JSON hoàn chỉnh. Trục trặc ghi đĩa trả 503 để những bản đã phục vụ đều có bản lưu.
- Cache 15 phút theo trạm và ngày UTC. Nhiều yêu cầu đồng thời dùng chung lần tải. Cache hit giữ fetchedAt và snapshotId của lần lấy. Khi nguồn lỗi, backend có thể dùng snapshot cùng ngày UTC với nhãn STALE. Khi thiếu snapshot hợp lệ, backend trả 503. Chi tiết và thời hạn có trong hợp đồng Forecast API v2. Station code lạ trả 404 và giới hạn tốc độ HTTP trả 429. Luồng phục vụ theo yêu cầu, nên việc thu thập theo lịch cần một trình gọi định kỳ ở môi trường triển khai.
- Duy trì chuỗi snapshot để đánh giá sau này. Dùng ngày mục tiêu, thời gian tải và metadata phiên bản; khi so theo lead thực, cần phiên chạy gắn đúng với từng chuỗi. Dùng số liệu quan trắc có provenance và metadata nếu đánh giá theo trạm.

## Research Mode

CLI chỉ đọc bundle v2 hoặc v3 và trả kết quả replay cục bộ. V2 dùng cấu hình đã chọn trên validation. V3 trả hai dự báo Q cùng điểm classifier nghiên cứu. Endpoint Direct không gọi Python và không chuyển sang XGBoost khi nguồn lỗi.

```
python -B inference/vgtb_research.py --version v2 --station nong_son --issue-date 2024-11-05 --horizon 1
python -B inference/vgtb_research.py --version v3 --station thanh_my --issue-date 2025-02-20 --horizon 3
```

Dùng môi trường Python đã cài requirements của bộ ML. Nếu thư mục ML nằm ngoài bố cục FloodAI chuẩn, thêm --ml-root. Mã, dữ liệu, artifact và báo cáo v1/v2/v3 được giữ nguyên.

## Kiểm thử tích hợp

```
dotnet test FloodAI.slnx
dotnet build FloodAI.Api/FloodAI.Api.csproj
python -B FloodAI.Tests/direct_live_smoke.py --dll FloodAI.Api/bin/Debug/net10.0/FloodAI.Api.dll --output ./.direct-smoke
```

Smoke test chạy host cục bộ, gọi Open-Meteo thật, kiểm tra OpenAPI, HTTP 404, hai chuỗi D0–D7, dữ liệu theo tọa độ đã đăng ký, SHA-256 của phản hồi gốc và cache. Kết quả ghi trong [biên bản chạy thực tế](evidence/result.json) và các snapshot được trỏ từ biên bản.


Bản kiểm tra ngày 29/11/2026 đạt 21 test .NET. Hai endpoint thật trả HTTP 200 và tám mốc 29/11–06/12 theo UTC. Lượt kiểm tra riêng khi nguồn mất kết nối trả 503 ProblemDetails và không tạo snapshot. Hai phép replay v2/v3 tải artifact thật. Kiểm tra lại 115 tệp ML theo SHA-256 sau khi hoàn thành.
