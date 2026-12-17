using System.Net;
using System.Text;
using FloodAI.Business.Moderation;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloodAI.Tests;

public sealed class ContentModerationClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastBody { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await respond(request);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (ContentModerationClient Client, Handler Handler) Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
    {
        var handler = new Handler(respond);
        var client = new ContentModerationClient(new HttpClient(handler) { BaseAddress = new Uri("http://ai.test/") },
            NullLogger<ContentModerationClient>.Instance);
        return (client, handler);
    }

    [Fact]
    public async Task ParsesAssessmentAndPostsTextToModerate()
    {
        var (client, handler) = Create(_ => Task.FromResult(Json(
            """{"suggestion":"REVIEW_HIGH","scores":{"toxic":0.1,"abusive":0.99,"spam":0.0},"reasons":["ngôn từ xúc phạm"],"model_version":"v1","verification":{"score":0.7,"level":"HIGH","signals":["kêu gọi chia sẻ dây chuyền"],"style_score":0.9}}""")));
        var result = await client.AssessAsync("nội dung thử", default);
        Assert.NotNull(result);
        Assert.Equal(ContentAssessment.ReviewHigh, result.Suggestion);
        Assert.Equal(0.99, result.Scores["abusive"]);
        Assert.Equal(0, result.Priority);
        Assert.Equal("v1", result.ModelVersion);  // python trả model_version (gạch dưới)
        Assert.Equal("HIGH", result.Verification!.Level);
        Assert.Equal(0.9, result.Verification.StyleScore);
        Assert.Single(result.Verification.Signals);
        Assert.Contains("\"text\"", handler.LastBody);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyTextIsNotSentToTheService(string? text)
    {
        var (client, handler) = Create(_ => Task.FromResult(Json("{}")));
        Assert.Null(await client.AssessAsync(text, default));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task LongTextIsTruncatedBeforeSending()
    {
        var (client, handler) = Create(_ => Task.FromResult(Json(
            """{"suggestion":"LIKELY_OK","scores":{"toxic":0,"abusive":0,"spam":0},"reasons":[],"model_version":"v1"}""")));
        await client.AssessAsync(new string('a', 20000), default);
        Assert.True(handler.LastBody!.Length < 10100);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"suggestion":"AUTO_DELETE","scores":{},"reasons":[]}""")]
    [InlineData(HttpStatusCode.OK, """{"suggestion":"REVIEW"}""")]
    public async Task FailuresAndUnknownSuggestionsReturnNullSoTheQueueStillWorks(HttpStatusCode status, string body)
    {
        var (client, _) = Create(_ => Task.FromResult(Json(body, status)));
        Assert.Null(await client.AssessAsync("bài viết", default));
    }

    [Fact]
    public async Task NetworkFailureAndTimeoutReturnNull()
    {
        var (down, _) = Create(_ => throw new HttpRequestException("refused"));
        Assert.Null(await down.AssessAsync("bài viết", default));
        var (slow, _) = Create(_ => throw new TaskCanceledException());
        Assert.Null(await slow.AssessAsync("bài viết", default));
    }

    [Fact]
    public async Task CallerCancellationStillPropagates()
    {
        using var cts = new CancellationTokenSource();
        var (client, _) = Create(_ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.AssessAsync("bài viết", cts.Token));
    }

    [Fact]
    public async Task DisabledClientReturnsNull() =>
        Assert.Null(await new DisabledContentModerationClient().AssessAsync("bài viết", default));
}
