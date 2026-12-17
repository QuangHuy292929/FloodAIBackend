namespace FloodAI.Business.Weather;

internal sealed class HeavyRainScenario
{
    private const string Source = "Dữ liệu mô phỏng";
    private const string DataOrigin = "SIMULATED";
    private const int CurrentIntervalMinutes = 15;
    private const int RainStartHour = 13;
    private const int RainDurationHours = 4;
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromSeconds(OpenMeteoClient.VietnamUtcOffsetSeconds);
    private static readonly TimeOnly RainEnd = new(RainStartHour + RainDurationHours, 0);

    private readonly int[] hourlyRain =
    [
        Random.Shared.Next(20, 36),
        Random.Shared.Next(30, 51),
        Random.Shared.Next(30, 51),
        Random.Shared.Next(20, 36)
    ];

    internal CurrentWeather Current(long areaId, string name, double latitude, double longitude,
        DateTimeOffset fetchedAt)
    {
        var localNow = fetchedAt.ToOffset(VietnamOffset);
        var intervalTicks = TimeSpan.FromMinutes(CurrentIntervalMinutes).Ticks;
        var validAt = new DateTimeOffset(localNow.Ticks - localNow.Ticks % intervalTicks, VietnamOffset);
        // The amount belongs to the interval ending at validAt, including exactly 17:00.
        var precipitation = RainAtHourEnding(validAt.AddTicks(-1).Hour + 1) * CurrentIntervalMinutes / 60d;
        return new CurrentWeather(areaId, name, latitude, longitude, Source, "", DataOrigin,
            OpenMeteoClient.TimeZone, validAt, fetchedAt, CurrentIntervalMinutes * 60,
            25, 26, 85, precipitation, 14, 90, WeatherCode(precipitation), validAt.Hour is >= 6 and < 18);
    }

    internal WeatherForecast Forecast(long areaId, string name, double latitude, double longitude,
        DateTimeOffset fetchedAt)
    {
        var localNow = fetchedAt.ToOffset(VietnamOffset);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var rainDate = TimeOnly.FromDateTime(localNow.DateTime) < RainEnd ? today : today.AddDays(1);
        var start = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), VietnamOffset);

        var daily = new DailyWeatherForecast[7];
        var hourly = new HourlyWeatherForecast[daily.Length * 24];
        for (var dayIndex = 0; dayIndex < daily.Length; dayIndex++)
        {
            var date = today.AddDays(dayIndex);
            var dailyRain = 0d;
            for (var hour = 0; hour < 24; hour++)
            {
                var index = dayIndex * 24 + hour;
                var rain = date == rainDate ? RainAtHourEnding(hour) : 0;
                dailyRain += rain;
                hourly[index] = new HourlyWeatherForecast(start.AddHours(index), 25, 85, rain,
                    rain > 0 ? 95 : 0, 14, WeatherCode(rain));
            }

            daily[dayIndex] = new DailyWeatherForecast(date, 25, 25, dailyRain,
                dailyRain > 0 ? 95 : 0, WeatherCode(dailyRain));
        }

        return new WeatherForecast(areaId, name, latitude, longitude, Source, "", DataOrigin,
            OpenMeteoClient.TimeZone, fetchedAt, hourly, daily);
    }

    private int RainAtHourEnding(int hour)
    {
        var index = hour - RainStartHour - 1;
        return index is >= 0 and < RainDurationHours ? hourlyRain[index] : 0;
    }

    private static int WeatherCode(double precipitation) => precipitation > 0 ? 65 : 0;
}
