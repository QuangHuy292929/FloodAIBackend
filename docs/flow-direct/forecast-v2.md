# Forecast API và Flow Risk Engine v2

Endpoint giữ GET /api/v1/flow-forecasts/{stationCode}. Các trường source, flowRiskReference và predictions giữ vai trò của bản trước. Mã BELOW_P90 trong predictions tiếp tục dùng cho client cũ. Frontend mới dùng dailyForecasts với NORMAL_FLOW cho cùng trường hợp. source vẫn là chuỗi; sourceDetails cung cấp tên nhà cung cấp và mô hình. Các mốc thời gian, phiên bản, sản phẩm và nguồn dữ liệu dùng chung các trường gốc.

## Nguồn ngưỡng

Đã tính lại từ data/historical_daily.csv trong gói ML với bộ lọc 1997–2012, đủ 5.844 ngày cho mỗi điểm. Đây là phân vị thực nghiệm cả năm, nội suy tuyến tính trên lưu lượng ngày Open-Meteo consolidated_v4. Giữ các hằng số đã đóng băng từ registry v1. Trường flowRiskReference gồm giai đoạn, mã băm CSV, sản phẩm, phiên bản, phương pháp và ô lưới.

| Điểm | Ô lưới | P90 | P95 | P99 |
|---|---|---:|---:|---:|
| Nông Sơn | glofas_v4:15.725:108.025 | 516,61 | 875,697 | 2.217,9787 |
| Thành Mỹ | glofas_v4:15.725:107.775 | 206,346 | 337,84 | 880,3342 |

Từ P90 là ELEVATED_FLOW, từ P95 là HIGH_FLOW, từ P99 là EXTREME_FLOW_SIGNAL. So sánh bao gồm trường hợp bằng ngưỡng. Ngưỡng thiếu chỉ cho phép báo mức cao nhất có bằng chứng từ các ngưỡng còn lại. Nếu thiếu cơ sở phân loại hoặc tham chiếu sai mô hình, sai ô hay sai thứ tự, kết quả là UNKNOWN. Tỷ số Q/P95 để null nếu P95 thiếu hoặc bằng 0. P90/P95/P99 phản ánh phân phối của mô hình trên ô lưới. Chỉ số này chưa được xác minh như ngưỡng cảnh báo lũ tại trạm.

## DTO cho Expo

- dailyForecasts gồm ngày GMT, lưu lượng m³/s, ensemble, mã và nhãn tiếng Việt của tín hiệu, ngưỡng, tỷ số Q/P95, thay đổi theo ngày và revision nếu có. changeFromPreviousDay lấy Q hôm nay trừ Q hôm qua. changeToNextDay lấy Q ngày sau trừ Q hôm nay. Phần trăm chia cho Q tại đầu bước và để null khi Q đầu bước bằng 0. Ngày đầu hay cuối không có bước liền kề tương ứng.
- summary gồm cửa sổ dự báo, ngày và giá trị đỉnh, tín hiệu cao nhất, xu hướng chung, số ngày và chuỗi ngày liên tiếp dài nhất từ P95 trở lên. thresholdExceedances có ngày đầu, tổng ngày và chuỗi dài nhất riêng cho P90/P95/P99. Nếu nhiều ngày cùng đỉnh, chọn ngày sớm nhất. Tóm tắt tiếng Việt dùng ngày đỉnh và ngưỡng của chính phản hồi.
- ensemble giữ nguyên mean, median, P25 và P75. Cặp P25M3s và P75M3s là hai đầu khoảng tứ phân vị, với interquartileWidthM3s bằng P75 trừ P25. Giá trị dischargeM3s vẫn lấy river_discharge. Kiểm tra thứ tự P25 ≤ median ≤ P75 ở các trường có dữ liệu. Khoảng này mô tả độ phân tán tổ hợp và không dùng để suy ra xác suất vượt ngưỡng.
- dataQuality tách status, freshnessStatus và gridVerificationStatus. Khi dùng bản cũ, nhìn isStale, fallbackSnapshotFetchedAt và fallbackSource. API giữ fetchedAt gốc. Metadata giờ chạy thuộc mô hình toàn cầu. issuedAt của chuỗi vẫn null.
- isOfficialFloodWarning và isOfficialWarning luôn false. waterLevelM và officialAlertLevel luôn null trong luồng này.

## Quy tắc xu hướng và snapshot

Mỗi bước giữa hai ngày liên tiếp chỉ tính là tăng hoặc giảm nếu độ lớn thay đổi vượt max(10 m³/s, 5% Q ngày trước). RISING hoặc FALLING cần ít nhất hai bước cùng chiều và tối thiểu 67% tổng số bước theo chiều đó. Chuỗi ít nhất ba ngày mà mọi bước đều trong dung sai là STABLE. Các trường hợp biến động còn lại trả FLUCTUATING. Dữ liệu quá ngắn, có khoảng trống hoặc không hợp lệ trả UNKNOWN. Cùng quy tắc được dùng cho đoạn từ đỉnh trở về sau trước khi sinh câu tóm tắt xu hướng giảm.

Revision tìm snapshot cũ tương thích gần nhất có cùng ngày mục tiêu, trong tối đa bảy ngày trước ngày lấy hiện tại. Ứng dụng phân biệt cùng giờ khởi tạo cấp mô hình, giờ khởi tạo mới hơn, cũ hơn hoặc chưa xác định thông qua providerRunRelation. Các trạng thái này chỉ dựa trên metadata toàn mô hình. Backend kiểm tra mã băm, dữ liệu gốc và tính đầy đủ khi đọc snapshot. Thiếu ngày trùng hoặc khác ô, phiên bản, nguồn, sản phẩm hay đơn vị thì bỏ qua. Khi không có đối chứng hợp lệ, revision là null.

## Độ mới và vận hành

- VALID có đủ tám ngày lưu lượng, ensemble và metadata hợp lệ. PARTIAL vẫn đủ tám ngày lưu lượng và có thể thiếu thành phần ensemble hoặc metadata. Lệch ô hoặc thiếu chuỗi lưu lượng dẫn đến fallback phù hợp hoặc HTTP 503. Phản hồi 503 bổ sung dataQuality với UNVERIFIED_GRID hoặc UNAVAILABLE.
- Backend phục vụ cache 15 phút. Khi nguồn lỗi, có thể dùng snapshot đã xác minh trong cùng ngày UTC, tối đa 6 giờ. Nhánh fallback trả STALE, giữ mốc lấy cũ và đánh dấu SAVED_GLOFAS_SNAPSHOT. Nếu quá giới hạn, trả 503. Metadata mới nhận nhưng đã quá 48 giờ hoặc có giờ khởi tạo lùi so với snapshot tương thích cũng được đánh dấu STALE. Thiếu metadata thì độ mới ở trạng thái UNKNOWN.
- Có thể cấu hình dưới FlowForecast. Các khóa là StableAbsoluteM3s, StableRelativeFraction, MinimumDirectionalShare, FreshFor, MaxFallbackAge, RetryAfterFailure và MaxProviderUpdateAge. Các giá trị thời lượng dùng TimeSpan, ví dụ 00:15:00. Snapshot chỉ ghi sau khi kiểm tra chuỗi mới, giữ định dạng lưu cũ.
- Ngày GMT và day offset phục vụ biểu đồ theo ngày lấy. Chúng không xác định thời điểm lũ đến trạm. Chưa có kiểm chứng độc lập về chất lượng dự báo vận hành tại hai trạm.

[Response Nông Sơn](v2-evidence/nong_son.json) · [Response Thành Mỹ](v2-evidence/thanh_my.json) · [Biên bản HTTP](v2-evidence/result.json) · [OpenAPI](../openapi.v1.json)

