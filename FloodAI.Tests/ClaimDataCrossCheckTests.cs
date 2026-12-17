using FloodAI.Business.Moderation;
using FloodAI.Business.Weather;
using Xunit;

namespace FloodAI.Tests;

public sealed class ClaimDataCrossCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.FromHours(7));

    private static WeatherForecast Forecast(double dayMm, double hourMm = 0)
    {
        var hours = Enumerable.Range(0, 48).Select(i => new HourlyWeatherForecast(
            new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(7)).AddHours(i), 25, 80, hourMm, 50, 10, 0)).ToList();
        var days = new[] { new DailyWeatherForecast(new DateOnly(2026, 12, 18), 22, 28, dayMm, 40, 0) };
        return new(1, "Đà Nẵng", 16, 108, "Open-Meteo", "x", "WEATHER_PROVIDER", "Asia/Bangkok", Now, hours, days);
    }

    private static CurrentWeather Current(double mm) =>
        new(1, "Đà Nẵng", 16, 108, "Open-Meteo", "x", "WEATHER_PROVIDER", "Asia/Bangkok", Now, Now, 900,
            25, 27, 80, mm, 10, 90, 0, true);

    [Theory]
    [InlineData("Hôm nay trời nắng đẹp, mọi người đi chơi nhé")]
    [InlineData("Cần tìm người thân mất liên lạc")]
    [InlineData("Mưa đã tạnh, nước đang rút dần")]
    [InlineData("Hết mưa rồi, trời quang")]
    public void PostsWithoutACheckableClaimAreNotChecked(string text) =>
        Assert.Equal(ClaimDataCrossCheck.NoClaim, ClaimDataCrossCheck.Evaluate(text, Forecast(0), Current(0), Now).Status);

    [Fact]
    public void HeavyRainClaimIsSupportedWhenTheDayTotalIsHigh() =>
        Assert.Equal(ClaimDataCrossCheck.Supported,
            ClaimDataCrossCheck.Evaluate("Mưa rất to từ sáng đến giờ", Forecast(60), Current(3), Now).Status);

    [Fact]
    public void HeavyRainClaimIsSupportedByAnIntenseHour() =>
        Assert.Equal(ClaimDataCrossCheck.Supported,
            ClaimDataCrossCheck.Evaluate("Mưa lớn quá", Forecast(12, hourMm: 12), Current(0), Now).Status);

    [Fact]
    public void HeavyRainClaimIsNotSupportedWhenEverythingIsDry()
    {
        var result = ClaimDataCrossCheck.Evaluate("MƯA LỚN KINH KHỦNG ở Đà Nẵng, nước dâng cao!", Forecast(0.5, 0.05), Current(0), Now);
        Assert.Equal(ClaimDataCrossCheck.NotSupported, result.Status);
        Assert.Contains("Chưa kết luận bài sai", result.Summary);
        Assert.Equal(4, result.Evidence.Count);
    }

    [Fact]
    public void ModerateRainIsInconclusive() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive,
            ClaimDataCrossCheck.Evaluate("Mưa to lắm", Forecast(15, 3), Current(1), Now).Status);

    [Fact]
    public void FloodOnlyClaimIsNeverContradictedBecauseRiverFloodsCanComeFromUpstreamRain()
    {
        var result = ClaimDataCrossCheck.Evaluate("Ngập sâu ở khu vực bờ sông", Forecast(0, 0), Current(0), Now);
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, result.Status);
        Assert.Contains("thượng nguồn", result.Summary);
    }

    [Fact]
    public void FloodClaimIsSupportedByHeavyLocalRain() =>
        Assert.Equal(ClaimDataCrossCheck.Supported,
            ClaimDataCrossCheck.Evaluate("Nước lên nhanh quá", Forecast(80), Current(5), Now).Status);

    [Fact]
    public void MissingWeatherDataIsInconclusiveNotAVerdict() =>
        Assert.Equal(ClaimDataCrossCheck.Inconclusive, ClaimDataCrossCheck.Evaluate("Mưa lớn", null, null, Now).Status);

    [Theory]
    [InlineData("Nước dâng cao quá, sắp tràn vào nhà", true)]
    [InlineData("nuoc dang len cao qua", true)]
    [InlineData("nuoc dang rut roi, may qua", false)]
    [InlineData("Nước đang rút dần, mọi người dọn dẹp", false)]
    public void RisingWaterIsNotConfusedWithWaterReceding(string text, bool isClaim) =>
        Assert.Equal(isClaim, ClaimDataCrossCheck.Evaluate(text, Forecast(0), Current(0), Now).Status != ClaimDataCrossCheck.NoClaim);

    [Fact]
    public void FoldRemovesDiacriticsIncludingD() => Assert.Equal("mua lon da nang", ClaimDataCrossCheck.Fold("Mưa Lớn Đà Nẵng"));

    [Theory]
    [InlineData("LOW", ClaimDataCrossCheck.NotSupported, "MEDIUM")]
    [InlineData("MEDIUM", ClaimDataCrossCheck.NotSupported, "HIGH")]
    [InlineData("HIGH", ClaimDataCrossCheck.NotSupported, "HIGH")]
    [InlineData("LOW", ClaimDataCrossCheck.Supported, "LOW")]
    [InlineData("HIGH", ClaimDataCrossCheck.Inconclusive, "HIGH")]
    [InlineData(null, ClaimDataCrossCheck.NoClaim, "LOW")]
    [InlineData("garbage", ClaimDataCrossCheck.NotSupported, "MEDIUM")]
    public void PolicyCombinesRumorLevelWithDataCheck(string? rumor, string status, string expected) =>
        Assert.Equal(expected, VerificationPolicy.Combine(rumor, status));
}
