using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FloodAI.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiBasinForecastRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "forecast_registry_documents",
                columns: table => new
                {
                    registry_key = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    document = table.Column<string>(type: "jsonb", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_forecast_registry_documents", x => x.registry_key);
                    table.CheckConstraint("ck_forecast_registry_documents_key", "registry_key = 'public'");
                });

            migrationBuilder.CreateTable(
                name: "user_forecast_follows",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    target_type = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: false),
                    target_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_forecast_follows", x => new { x.user_id, x.target_type, x.target_code });
                    table.CheckConstraint("ck_user_forecast_follows_code", "target_code ~ '^[a-z0-9]+(_[a-z0-9]+)*$'");
                    table.CheckConstraint("ck_user_forecast_follows_type", "target_type IN ('BASIN', 'FORECAST_LOCATION')");
                    table.ForeignKey(
                        name: "FK_user_forecast_follows_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("ALTER TABLE forecast_registry_documents ENABLE ROW LEVEL SECURITY;");
            migrationBuilder.Sql("ALTER TABLE user_forecast_follows ENABLE ROW LEVEL SECURITY;");
            // Freeze the verified seed so future registry edits cannot change this migration.
            migrationBuilder.Sql("""
            INSERT INTO forecast_registry_documents (registry_key, document)
            VALUES ('public', $flood_registry$
            {"basins":[{"code":"vu_gia_thu_bon","name":"Vu Gia – Thu Bồn","description":"Lưu vực Vu Gia – Thu Bồn","countryCode":"VN","branches":[{"code":"thu_bon","name":"Thu Bồn"},{"code":"vu_gia","name":"Vu Gia"}],"status":"ACTIVE"},{"code":"song_hong","name":"Sông Hồng","description":"Lưu vực liên quốc gia, điểm dự báo đặt tại Việt Nam","countryCode":"VN","branches":[{"code":"song_hong","name":"Sông Hồng"}],"status":"ACTIVE"},{"code":"song_ba","name":"Sông Ba","description":"Lưu vực sông Ba","countryCode":"VN","branches":[{"code":"song_ba","name":"Sông Ba"}],"status":"ACTIVE"},{"code":"song_huong","name":"Sông Hương","description":"Lưu vực sông Hương","countryCode":"VN","branches":[{"code":"song_huong","name":"Sông Hương"}],"status":"CANDIDATE"},{"code":"dong_nai","name":"Đồng Nai","description":"Lưu vực sông Đồng Nai","countryCode":"VN","branches":[{"code":"dong_nai","name":"Đồng Nai"}],"status":"CANDIDATE"}],"locations":[{"code":"nong_son","name":"Nông Sơn","basinCode":"vu_gia_thu_bon","riverBranchCode":"thu_bon","referenceStationName":"Nông Sơn","requestedLatitude":15.7025,"requestedLongitude":108.03417,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"ACTIVE","gridVerificationStatus":"VERIFIED","verificationEvidence":["https://vjs.ac.vn/jse/article/download/16980/385020/411447","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":{"id":"glofas_v4:15.725:108.025","latitude":15.725,"longitude":108.025,"upstreamAreaKm2":3296.57666015625},"reference":{"forecastModelVersion":"glofas_v4","historyProduct":"consolidated_v4","gridId":"glofas_v4:15.725:108.025","startDate":"1997-01-01","endDate":"2012-12-31","method":"EMPIRICAL_DAILY_QUANTILE_LINEAR","historySha256":"dbf30e88ca0d6683984fc4cfb4f2a0b58cbc74aca630a04b665168f1a33e05c3","sampleCount":5844,"verifiedAt":"2026-11-29T10:47:07.949354+07:00","p90M3s":516.61,"p95M3s":875.6969999999989,"p99M3s":2217.9786999999865}},{"code":"thanh_my","name":"Thành Mỹ","basinCode":"vu_gia_thu_bon","riverBranchCode":"vu_gia","referenceStationName":"Thành Mỹ","requestedLatitude":15.766666666666667,"requestedLongitude":107.83333333333333,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"ACTIVE","gridVerificationStatus":"VERIFIED","verificationEvidence":["https://vjs.ac.vn/jse/article/download/16980/385020/411447","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":{"id":"glofas_v4:15.725:107.775","latitude":15.725,"longitude":107.775,"upstreamAreaKm2":1960.136962890625},"reference":{"forecastModelVersion":"glofas_v4","historyProduct":"consolidated_v4","gridId":"glofas_v4:15.725:107.775","startDate":"1997-01-01","endDate":"2012-12-31","method":"EMPIRICAL_DAILY_QUANTILE_LINEAR","historySha256":"dbf30e88ca0d6683984fc4cfb4f2a0b58cbc74aca630a04b665168f1a33e05c3","sampleCount":5844,"verifiedAt":"2026-11-29T10:47:07.994304+07:00","p90M3s":206.34599999999992,"p95M3s":337.84,"p99M3s":880.3341999999989}},{"code":"son_tay","name":"Sơn Tây · đoạn sông mô hình","basinCode":"song_hong","riverBranchCode":"song_hong","referenceStationName":"Sơn Tây","requestedLatitude":21.153991,"requestedLongitude":105.511923,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"ACTIVE","gridVerificationStatus":"VERIFIED","verificationEvidence":["https://vjs.ac.vn/jse/article/download/16980/385020/411447","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":{"id":"glofas_v4:21.175:105.525","latitude":21.175,"longitude":105.525,"upstreamAreaKm2":136317.234375},"reference":{"forecastModelVersion":"glofas_v4","historyProduct":"consolidated_v4","gridId":"glofas_v4:21.175:105.525","startDate":"1997-01-01","endDate":"2012-12-31","method":"EMPIRICAL_DAILY_QUANTILE_LINEAR","historySha256":"6465b5c3069cb639de1df9ea36a738d89431100b6ce4e435615a0b37e0adcd75","p90M3s":7815.28,"p95M3s":9884.53,"p99M3s":15119.64169999999,"sampleCount":5844,"verifiedAt":"2026-11-29T10:45:25+07:00"}},{"code":"ta_lai","name":"Tà Lài · đoạn sông mô hình","basinCode":"dong_nai","riverBranchCode":"dong_nai","referenceStationName":"Tà Lài","requestedLatitude":11.376967,"requestedLongitude":107.361247,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"PENDING_VERIFICATION","gridVerificationStatus":"UNVERIFIED","verificationEvidence":["https://vjs.ac.vn/jse/article/download/16980/385020/411447","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":null,"reference":null},{"code":"cung_son","name":"Củng Sơn · đoạn sông mô hình","basinCode":"song_ba","riverBranchCode":"song_ba","referenceStationName":"Củng Sơn","requestedLatitude":13.04301,"requestedLongitude":108.999982,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"ACTIVE","gridVerificationStatus":"VERIFIED","verificationEvidence":["https://vjs.ac.vn/jse/article/download/16980/385020/411447","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":{"id":"glofas_v4:13.025:108.975","latitude":13.025,"longitude":108.975,"upstreamAreaKm2":12426.8642578125},"reference":{"forecastModelVersion":"glofas_v4","historyProduct":"consolidated_v4","gridId":"glofas_v4:13.025:108.975","startDate":"1997-01-01","endDate":"2012-12-31","method":"EMPIRICAL_DAILY_QUANTILE_LINEAR","historySha256":"6d150d1648ecc6811171a2ed612e0ff9f24aa9de20d3ad96775273d88b7f6fbc","p90M3s":523.81,"p95M3s":761.08,"p99M3s":1573.4924999999978,"sampleCount":5844,"verifiedAt":"2026-11-29T10:45:29+07:00"}},{"code":"kim_long","name":"Kim Long · đoạn sông mô hình","basinCode":"song_huong","riverBranchCode":"song_huong","referenceStationName":"Kim Long","requestedLatitude":16.456,"requestedLongitude":107.563,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"PENDING_VERIFICATION","gridVerificationStatus":"UNVERIFIED","verificationEvidence":["https://openjicareport.jica.go.jp/pdf/1000051593.pdf","https://data.jrc.ec.europa.eu/dataset/68050d73-9c06-499c-a441-dc5053cb0c86"],"grid":null,"reference":null},{"code":"phu_lam","name":"Phú Lâm · ứng viên","basinCode":"song_ba","riverBranchCode":"song_ba","referenceStationName":"Phú Lâm","requestedLatitude":null,"requestedLongitude":null,"provider":"OPEN_METEO_GLOFAS","modelVersion":"glofas_v4","status":"DRAFT","gridVerificationStatus":"UNVERIFIED","verificationEvidence":["https://openjicareport.jica.go.jp/pdf/11740644_15.pdf"],"grid":null,"reference":null}],"areaAssociations":[{"areaCode":"ha_noi","basinCode":"song_hong","associationType":"REFERENCE_STATION_IN_AREA","mappingSource":"https://datafiles.hanoi.gov.vn/gov-hni/6244/VanBan/2026/5/13/QD-2493-2026.pdf","verificationStatus":"VERIFIED"},{"areaCode":"dak_lak","basinCode":"song_ba","associationType":"REFERENCE_STATION_IN_AREA","mappingSource":"https://vpubnd.daklak.gov.vn/CMS/Content/VanBan/2026/4.2026/1123_QD-UBND%20BC.pdf","verificationStatus":"VERIFIED"},{"areaCode":"dong_nai","basinCode":"dong_nai","associationType":"REFERENCE_STATION_IN_AREA","mappingSource":"https://sdttg.dongnai.gov.vn/vi/news/cong-tac-tuyen-truyen/kiem-tra-ket-qua-thuc-hien-quan-ly-nha-nuoc-ve-cong-tac-dan-toc-va-ton-giao-tin-nguong-nam-2025-tai-xa-ta-lai-183.html","verificationStatus":"VERIFIED"},{"areaCode":"hue","basinCode":"song_huong","associationType":"REFERENCE_STATION_IN_AREA","mappingSource":"https://openjicareport.jica.go.jp/pdf/1000051593.pdf","verificationStatus":"VERIFIED"},{"areaCode":"da_nang","basinCode":"vu_gia_thu_bon","associationType":"REFERENCE_STATION_IN_AREA","verificationStatus":"VERIFIED","mappingSource":"https://nongson.danang.gov.vn/chi-tiet-tin/group/134/nid/4684/chu-dong-truoc-mua-mua-bao"}]}
            $flood_registry$::jsonb);
            """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "forecast_registry_documents");

            migrationBuilder.DropTable(
                name: "user_forecast_follows");
        }
    }
}
