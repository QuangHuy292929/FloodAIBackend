namespace FloodAI.DataAccess.Entities;

public sealed class ForecastRegistryDocument
{
    public required string Key { get; set; }
    public required string Document { get; set; }
    public DateTimeOffset PublishedAt { get; set; }
}
