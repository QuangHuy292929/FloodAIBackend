using System.Text;
using FloodAI.Business.Forecasting;
using FloodAI.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Api.Commands;

internal static class PublishForecastRegistryCommand
{
    public const string Name = "--publish-forecast-registry";
    public const string RegistryKey = "public";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine($"Usage: {Name} <registry.json>");
            return 2;
        }

        var document = await File.ReadAllTextAsync(args[0]);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
        var registry = ForecastLocationRegistry.Load(stream);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FloodAiDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO forecast_registry_documents (registry_key, document)
            VALUES ({RegistryKey}, CAST({document} AS jsonb))
            ON CONFLICT (registry_key) DO UPDATE
            SET document = EXCLUDED.document, published_at = CURRENT_TIMESTAMP
            WHERE forecast_registry_documents.document IS DISTINCT FROM EXCLUDED.document
            """);
        Console.WriteLine($"Validated and published {registry.Basins.Count} basins and {registry.Locations.Count} forecast locations.");
        return 0;
    }

    public static ForecastLocationRegistry Load(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FloodAiDbContext>();
        var document = db.ForecastRegistryDocuments.AsNoTracking().SingleOrDefault(item => item.Key == RegistryKey)
            ?? throw new InvalidOperationException("The public forecast registry is missing. Migrate and publish it before enabling database registry mode.");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.Document));
        return ForecastLocationRegistry.Load(stream);
    }
}
