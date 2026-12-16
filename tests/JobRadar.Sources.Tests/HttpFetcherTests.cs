using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class HttpFetcherTests
{
    private const string Jobs = "https://api.example.com/v1/boards/acme/jobs";
    private static readonly DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    // A made-up ATS on example.com.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "example-ats", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com", "cdn.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 1000, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs", "headers": { "Accept": "application/json" } },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "fields": { "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" }, "listingUrl": { "path": "$.url" } },
          "health": { "expectNonEmpty": true }
        }
        """;

    [Fact]
    public async Task OkKeepsBodyAndValidators()
    {
        var stub = new StubHandler().On(Jobs, _ => Response(200, "hello", r =>
        {
            r.Headers.ETag = new("\"v1\"");
            r.Content.Headers.LastModified = _now;
            r.Headers.Add("Link", "<https://api.example.com/next>; rel=\"next\"");
        }));

        var result = await Fetch(stub);

        Assert.Equal((FetchOutcome.Ok, 200, Jobs, "hello"), (result.Outcome, result.StatusCode, result.FinalUrl?.AbsoluteUri, Encoding.UTF8.GetString(result.Body!)));
        Assert.Equal(("text/plain; charset=utf-8", "\"v1\"", "Wed, 16 Dec 2026 12:00:00 GMT"), (result.ContentType, result.ETag, result.LastModified));
        Assert.Equal("<https://api.example.com/next>; rel=\"next\"", result.Link);
        Assert.Equal(["application/json", RequestBuilder.UserAgent], stub.Requests[0].Request.Headers.NonValidated.Select(h => h.Value.ToString()));
    }

    [Theory]
    [InlineData(204, FetchOutcome.Ok)]
    [InlineData(304, FetchOutcome.NotModified)]
    [InlineData(404, FetchOutcome.NotFound)]
    [InlineData(410, FetchOutcome.NotFound)]
    [InlineData(401, FetchOutcome.Blocked)]
    [InlineData(403, FetchOutcome.Blocked)]
    [InlineData(429, FetchOutcome.Blocked)]
    [InlineData(999, FetchOutcome.Blocked)]
    [InlineData(400, FetchOutcome.ClientError)]
    [InlineData(418, FetchOutcome.ClientError)]
    [InlineData(500, FetchOutcome.ServerError)]
    [InlineData(503, FetchOutcome.ServerError)]
    [InlineData(302, FetchOutcome.Redirect)]
    [InlineData(300, FetchOutcome.Redirect)]
    public async Task StatusCodesAreClassified(int status, FetchOutcome outcome)
    {
        var result = await Fetch(new StubHandler().On(Jobs, _ => Response(status, "x")));

        Assert.Equal((outcome, status), (result.Outcome, result.StatusCode));
        Assert.Equal(outcome == FetchOutcome.Ok, result.Body is not null);
    }

    [Fact]
    public void PublicConstructorKeepsDefaultCertificateValidation()
    {
        using var fetcher = new HttpFetcher();
        var handler = Assert.IsType<SocketsHttpHandler>(fetcher.Handler);

        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.Equal((false, false, false), (handler.AllowAutoRedirect, handler.UseCookies, handler.UseProxy));
        Assert.Equal(DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli, handler.AutomaticDecompression);
    }

    [Fact]
    public async Task BuildErrorsAndNetworkErrorsAreClassified()
    {
        using var fetcher = new HttpFetcher(new StubHandler());
        Assert.Equal(FetchOutcome.BuildError, (await fetcher.SendAsync(Compile(), new(null, "bad"), null, Token)).Outcome);

        var failing = new StubHandler().On(Jobs, (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("refused")));
        Assert.Equal(FetchOutcome.NetworkError, (await Fetch(failing)).Outcome);
    }

    [Fact]
    public async Task ContentLengthOverTheLimitIsNotRead()
    {
        var body = new WatchedStream(new byte[2000]);
        var result = await Fetch(new StubHandler().On(Jobs, _ =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentLength = 2000;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        Assert.Equal(FetchOutcome.TooLarge, result.Outcome);
        Assert.Null(result.Body);
        Assert.False(body.WasRead);
    }

    [Fact]
    public async Task ChunkedBodyOverTheLimitIsCut()
    {
        var result = await Fetch(new StubHandler().On(Jobs, _ =>
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new WatchedStream(new byte[1001])) };
        }));

        Assert.Equal(FetchOutcome.TooLarge, result.Outcome);
    }

    [Fact]
    public async Task SlowServerTimesOutButCallerCancellationThrows()
    {
        var slow = new StubHandler().On(Jobs, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Response(200, "late");
        });
        Assert.Equal(FetchOutcome.Timeout, (await Fetch(slow, d => d["limits"]!["timeoutSeconds"] = 1)).Outcome);

        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        caller.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetch(slow, token: caller.Token));
    }

    [Fact]
    public async Task SameHostRedirectsAreFollowed()
    {
        var stub = new StubHandler()
            .On(Jobs, _ => Redirect(302, "/v2/jobs"))
            .On("https://api.example.com/v2/jobs", _ => Redirect(301, "https://cdn.example.com/jobs.json"))
            .On("https://cdn.example.com/jobs.json", _ => Response(200, "moved"));

        var result = await Fetch(stub);

        Assert.Equal((FetchOutcome.Ok, "https://cdn.example.com/jobs.json"), (result.Outcome, result.FinalUrl?.AbsoluteUri));
        Assert.All(stub.Requests, r => Assert.Equal(RequestBuilder.UserAgent, r.Request.Headers.NonValidated["User-Agent"].ToString()));
    }

    [Theory]
    [InlineData("https://evil.example.net/jobs", "evil.example.net")]
    [InlineData("http://api.example.com/jobs", "api.example.com")]
    [InlineData("https://user@api.example.com/jobs", "api.example.com")]
    public async Task OffHostRedirectsStop(string location, string host)
    {
        var result = await Fetch(new StubHandler().On(Jobs, _ => Redirect(302, location)));

        Assert.Equal((FetchOutcome.OffHostRedirect, 302, host), (result.Outcome, result.StatusCode, result.RedirectHost));
    }

    [Fact]
    public async Task SixRedirectsAreTooMany()
    {
        var stub = new StubHandler().On(Jobs, _ => Redirect(302, "/r1"));
        for (var i = 1; i <= 5; i++)
        {
            var next = $"/r{i + 1}";
            stub.On($"https://api.example.com/r{i}", _ => Redirect(307, next));
        }

        var result = await Fetch(stub);

        Assert.Equal(FetchOutcome.TooManyRedirects, result.Outcome);
        Assert.Equal(6, stub.Requests.Count);
    }

    [Theory]
    [InlineData(303, "GET", null)]
    [InlineData(302, "GET", null)]
    [InlineData(307, "POST", "{\"q\":1}")]
    [InlineData(308, "POST", "{\"q\":1}")]
    public async Task RedirectsAfterPostChangeOrKeepTheMethod(int status, string method, string? body)
    {
        var stub = new StubHandler()
            .On(Jobs, _ => Redirect(status, "/next"))
            .On("https://api.example.com/next", _ => Response(200, "ok"));

        await Fetch(stub, d =>
        {
            d["list"]!["request"]!["method"] = "POST";
            d["list"]!["request"]!["body"] = JsonNode.Parse("{\"q\":1}");
        });

        Assert.Equal(("POST", "{\"q\":1}"), (stub.Requests[0].Method.Method, stub.Requests[0].Body));
        Assert.Equal((method, body), (stub.Requests[1].Method.Method, stub.Requests[1].Body));
        Assert.NotSame(stub.Requests[0].Request, stub.Requests[1].Request);
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData("date+90", 90)]
    [InlineData("date-90", 0)]
    [InlineData("100000", 86_400)]
    public async Task RetryAfterIsReadAndClamped(string header, int seconds)
    {
        var value = header.StartsWith("date", StringComparison.Ordinal)
            ? _now.AddSeconds(int.Parse(header[4..], System.Globalization.CultureInfo.InvariantCulture)).ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            : header;

        var result = await Fetch(new StubHandler().On(Jobs, _ => Response(429, "", r => r.Headers.TryAddWithoutValidation("Retry-After", value))));

        Assert.Equal(TimeSpan.FromSeconds(seconds), result.RetryAfter);
    }

    [Fact]
    public async Task ConditionalHeadersAreSentAnd304IsNotModified()
    {
        var stub = new StubHandler().On(Jobs, r =>
            r.Headers.NonValidated["If-None-Match"].ToString() == "\"v1\"" && r.Headers.NonValidated["If-Modified-Since"].ToString() == "Wed, 16 Dec 2026 12:00:00 GMT"
                ? Response(304, "")
                : Response(200, "full"));

        var result = await Fetch(stub, conditional: new("\"v1\"", "Wed, 16 Dec 2026 12:00:00 GMT"));

        Assert.Equal((FetchOutcome.NotModified, null), (result.Outcome, result.Body));
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task CompressedBodiesAreDecoded(string encoding)
    {
        var text = string.Concat(Enumerable.Repeat("compressed job data ", 20));
        using var packed = new MemoryStream();
        await using (Stream zip = encoding == "gzip" ? new GZipStream(packed, CompressionLevel.Optimal, true) : new BrotliStream(packed, CompressionLevel.Optimal, true))
        {
            zip.Write(Encoding.UTF8.GetBytes(text));
        }

        var result = await FetchOverTls(packed.ToArray(), encoding);

        Assert.Equal((FetchOutcome.Ok, text), (result.Outcome, Encoding.UTF8.GetString(result.Body!)));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The real SocketsHttpHandler against a loopback TLS server, so decompression is the handler's own.
    private static async Task<FetchResponse> FetchOverTls(byte[] compressed, string encoding)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=api.example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Token);
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, Token);
            var seen = new StringBuilder();
            var buffer = new byte[4096];
            while (!seen.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && await tls.ReadAsync(buffer, Token) is > 0 and var n)
            {
                seen.Append(Encoding.ASCII.GetString(buffer, 0, n));
            }

            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Encoding: {encoding}\r\nContent-Length: {compressed.Length}\r\nConnection: close\r\n\r\n"), Token);
            await tls.WriteAsync(compressed, Token);
        }, Token);

        var handler = HttpFetcher.CreateHandler(null);
        handler.ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(listener.LocalEndpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == certificate.GetCertHashString();
        using var fetcher = new HttpFetcher(handler);
        var definition = Compile();
        var result = await fetcher.SendAsync(definition, RequestBuilder.Build(definition, definition.Definition.List!.Request!, new(Board: "acme")), null, Token);
        await server;
        return result;
    }

    private static async Task<FetchResponse> Fetch(StubHandler stub, Action<JsonNode>? tweak = null, ConditionalHeaders? conditional = null, CancellationToken? token = null)
    {
        var definition = Compile(tweak);
        using var fetcher = new HttpFetcher(stub, new FakeTime(_now));
        var built = RequestBuilder.Build(definition, definition.Definition.List!.Request!, new(Board: "acme"));
        return await fetcher.SendAsync(definition, built, conditional, token ?? Token);
    }

    private static HttpResponseMessage Response(int status, string body, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
        configure?.Invoke(response);
        return response;
    }

    private static HttpResponseMessage Redirect(int status, string location)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    private static CompiledDefinition Compile(Action<JsonNode>? tweak = null)
    {
        var node = JsonNode.Parse(Definition)!;
        tweak?.Invoke(node);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(node.ToJsonString()));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        return CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition."));
    }

    /// <summary>A non-seekable body that remembers whether anyone read it.</summary>
    private sealed class WatchedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool WasRead { get; private set; }

        public override bool CanSeek => false;

        public override int Read(byte[] buffer, int offset, int count)
        {
            WasRead = true;
            return base.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
