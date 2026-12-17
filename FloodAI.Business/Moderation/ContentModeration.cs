using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace FloodAI.Business.Moderation;

/// <summary>Gợi ý của mô hình AI cho người kiểm duyệt. Không thay thế quyết định của người.</summary>
/// <summary>Dấu hiệu "cần kiểm chứng" (tin đồn) từ văn phong. Không phải kiểm tra sự thật.</summary>
public sealed record ContentVerification(double Score, string Level, IReadOnlyList<string> Signals, double? StyleScore);

public sealed record ContentAssessment(string Suggestion, IReadOnlyDictionary<string, double> Scores,
    IReadOnlyList<string> Reasons, string ModelVersion, ContentVerification? Verification = null)
{
    public const string LikelyOk = "LIKELY_OK";
    public const string Review = "REVIEW";
    public const string ReviewHigh = "REVIEW_HIGH";

    /// <summary>Thứ tự ưu tiên khi sắp hàng chờ: REVIEW_HIGH trước, rồi REVIEW, rồi LIKELY_OK.</summary>
    public int Priority => Suggestion switch { ReviewHigh => 0, Review => 1, _ => 2 };
}

public interface IContentModerationClient
{
    /// <summary>Trả null khi dịch vụ AI không bật, không phản hồi kịp hoặc trả dữ liệu lỗi: hàng chờ vẫn dùng được.</summary>
    Task<ContentAssessment?> AssessAsync(string? text, CancellationToken cancellationToken);
}

public sealed class DisabledContentModerationClient : IContentModerationClient
{
    public Task<ContentAssessment?> AssessAsync(string? text, CancellationToken cancellationToken) =>
        Task.FromResult<ContentAssessment?>(null);
}

public sealed class ContentModerationClient(HttpClient http, ILogger<ContentModerationClient> logger) : IContentModerationClient
{
    private const int MaxChars = 10000;

    public async Task<ContentAssessment?> AssessAsync(string? text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length > MaxChars) text = text[..MaxChars];
        try
        {
            using var response = await http.PostAsJsonAsync("moderate", new { text }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Dịch vụ kiểm duyệt AI trả {Status}.", (int)response.StatusCode);
                return null;
            }
            var result = await response.Content.ReadFromJsonAsync<ContentAssessmentDto>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web), cancellationToken);
            if (result?.Suggestion is not (ContentAssessment.LikelyOk or ContentAssessment.Review or ContentAssessment.ReviewHigh)
                || result.Scores is null) return null;
            var verification = result.Verification is { Level: VerificationPolicy.Low or VerificationPolicy.Medium or VerificationPolicy.High } v
                ? new ContentVerification(v.Score, v.Level, v.Signals ?? [], v.StyleScore) : null;
            return new(result.Suggestion, result.Scores, result.Reasons ?? [], result.ModelVersion ?? "unknown", verification);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            logger.LogWarning(error, "Không gọi được dịch vụ kiểm duyệt AI.");
            return null;
        }
    }

    private sealed record VerificationDto(double Score, string? Level, List<string>? Signals,
        [property: JsonPropertyName("style_score")] double? StyleScore);

    private sealed record ContentAssessmentDto(string? Suggestion, Dictionary<string, double>? Scores,
        List<string>? Reasons, [property: JsonPropertyName("model_version")] string? ModelVersion, VerificationDto? Verification);
}
