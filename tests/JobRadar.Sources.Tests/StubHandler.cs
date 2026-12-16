namespace JobRadar.Sources.Tests;

/// <summary>Serves canned responses per exact URL and throws on any request it wasn't given.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);

    public List<(HttpMethod Method, string Url, string? Body, HttpRequestMessage Request)> Requests { get; } = [];

    public StubHandler On(string url, Func<HttpRequestMessage, HttpResponseMessage> respond) => On(url, (r, _) => Task.FromResult(respond(r)));

    public StubHandler On(string url, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _routes.Add(url, respond);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri?.AbsoluteUri ?? "";
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, url, body, request));
        return _routes.TryGetValue(url, out var respond)
            ? await respond(request, cancellationToken)
            : throw new InvalidOperationException($"Unexpected request: {request.Method} {url}");
    }
}

/// <summary>A clock fixed at one instant.</summary>
internal sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
