using System.Globalization;
using System.Text;
using FloodAI.Business.Weather;

namespace FloodAI.Business.Moderation;

/// <summary>Kết quả đối chiếu khẳng định về mưa trong bài viết với dữ liệu thời tiết hệ thống đang có.
/// Chỉ là gợi ý cho người kiểm duyệt: dữ liệu là mô hình thời tiết theo ô lưới, không phải số đo tại chỗ.</summary>
public sealed record DataCrossCheck(string Status, string Summary, IReadOnlyList<string> Evidence);

public static class ClaimDataCrossCheck
{
    public const string NoClaim = "NO_CHECKABLE_CLAIM";
    public const string Supported = "SUPPORTED_BY_DATA";
    public const string NotSupported = "NOT_SUPPORTED_BY_DATA";
    public const string Inconclusive = "INCONCLUSIVE";

    // Ngưỡng kinh nghiệm (heuristic), chưa hiệu chỉnh với thực tế.
    private const double HeavyDayMm = 30, HeavyHourMm = 10, NoRainDayMm = 5, NoRainNext24Mm = 10, NoRainNowMm = 0.5;

    private static readonly string[] RainClaims = ["mua lon", "mua to", "mua rat to", "mua nhu trut", "mua xoi xa",
        "mua nhu xoi", "mua kinh khung", "mua tam ta", "mua nhu tat", "mua duoi"];
    private static readonly string[] FloodClaims = ["ngap", "nuoc len", "lu lut", "lu len", "nuoc tran"];
    private static readonly string[] Negations = ["khong mua", "het mua", "tanh mua", "mua da tanh", "ngung mua", "tat mua"];

    /// <summary>"nước dâng" và "nước đang (rút)" giống nhau khi bỏ dấu, nên chỉ nhận "nước dâng" khi có dấu;
    /// với bài viết hoàn toàn không dấu thì nhận trừ khi theo sau là "rút".</summary>
    private static bool MentionsRisingWater(string? text, string folded)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Contains("nước dâng", StringComparison.OrdinalIgnoreCase)) return true;
        var hasDiacritics = !string.Equals(text, Fold(text), StringComparison.OrdinalIgnoreCase);
        return !hasDiacritics && folded.Contains("nuoc dang") && !folded.Contains("nuoc dang rut");
    }

    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        return builder.ToString().Replace('đ', 'd').Replace('Đ', 'D').ToLowerInvariant().Normalize(NormalizationForm.FormC);
    }

    public static DataCrossCheck Evaluate(string? text, WeatherForecast? forecast, CurrentWeather? current, DateTimeOffset now)
    {
        var folded = Fold(text);
        var negated = Negations.Any(folded.Contains);
        var rainClaim = !negated && RainClaims.Any(folded.Contains);
        var floodClaim = FloodClaims.Any(folded.Contains) || MentionsRisingWater(text, folded);
        if (!rainClaim && !floodClaim)
            return new(NoClaim, "Bài không có khẳng định về mưa hoặc ngập có thể đối chiếu với dữ liệu.", []);
        if (forecast is null)
            return new(Inconclusive, "Không lấy được dữ liệu thời tiết của khu vực để đối chiếu.", []);

        var today = forecast.Daily.FirstOrDefault()?.PrecipitationMm;
        var next24 = forecast.Hourly.Where(h => h.ValidAt >= now.AddHours(-1) && h.ValidAt < now.AddHours(24))
            .Sum(h => h.PrecipitationMm ?? 0);
        var maxHour = forecast.Hourly.Where(h => h.ValidAt < now.AddHours(24)).Max(h => h.PrecipitationMm) ?? 0;
        var now_mm = current?.PrecipitationMm;
        var evidence = new List<string>
        {
            $"Mưa cả ngày hôm nay (mô hình): {Fmt(today)} mm",
            $"Mưa trong 24 giờ tới (mô hình): {Fmt(next24)} mm",
            $"Mưa lớn nhất trong một giờ: {Fmt(maxHour)} mm",
            $"Mưa hiện tại: {Fmt(now_mm)} mm"
        };
        var heavy = (today ?? 0) >= HeavyDayMm || maxHour >= HeavyHourMm || (now_mm ?? 0) >= HeavyHourMm;
        var dry = today is { } t && t < NoRainDayMm && next24 < NoRainNext24Mm && (now_mm ?? 0) < NoRainNowMm;

        if (rainClaim)
        {
            if (heavy) return new(Supported, "Dữ liệu mưa của khu vực phù hợp với khẳng định mưa lớn.", evidence);
            if (dry) return new(NotSupported,
                "Bài nói mưa lớn nhưng dữ liệu hôm nay và 24 giờ tới của khu vực cho thấy gần như không mưa. " +
                "Chưa kết luận bài sai: dữ liệu là mô hình theo ô lưới và không gồm mưa của các ngày trước.", evidence);
            return new(Inconclusive, "Dữ liệu mưa ở mức vừa, chưa đủ để xác nhận hay phản bác.", evidence);
        }
        // Chỉ nói về ngập: lũ sông có thể do mưa thượng nguồn hoặc mưa những ngày trước nên không bao giờ bị coi là "không khớp".
        return heavy
            ? new(Supported, "Mưa lớn tại khu vực phù hợp với khẳng định ngập.", evidence)
            : new(Inconclusive, "Bài nói về ngập nhưng mưa tại khu vực hôm nay thấp. Ngập có thể do mưa thượng nguồn hoặc " +
                "mưa những ngày trước nên hệ thống không đối chiếu được.", evidence);
    }

    private static string Fmt(double? value) => value is { } v ? v.ToString("0.#", CultureInfo.GetCultureInfo("vi-VN")) : "không có";
}

public static class VerificationPolicy
{
    public const string Low = "LOW", Medium = "MEDIUM", High = "HIGH";

    /// <summary>Gộp mức "cần kiểm chứng" từ văn phong tin đồn với kết quả đối chiếu dữ liệu. NOT_SUPPORTED nâng một mức.</summary>
    public static string Combine(string? rumorLevel, string? dataStatus)
    {
        var level = rumorLevel is Medium or High ? rumorLevel : Low;
        if (dataStatus != ClaimDataCrossCheck.NotSupported) return level;
        return level == Low ? Medium : High;
    }

    public static int Priority(string level) => level switch { High => 0, Medium => 1, _ => 2 };
}
