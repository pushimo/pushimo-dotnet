using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Pushimo.Tests;

public sealed class ClientTests
{
    private const string Key = "pak_live_0123456789abcdefghijABCDEFGHIJ01";
    private const string Accepted = "{\"data\":{\"id\":\"ntf_1\",\"source_id\":\"src_1\",\"status\":\"queued\",\"deduplicated\":false,\"devices\":1}}";

    /// <summary>A real HTTP server on 127.0.0.1 that answers with a scripted handler.</summary>
    private sealed class LocalServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public List<(string Method, string Path, string Body, string? IdempotencyKey)> Requests { get; } = new();
        public Uri BaseUrl { get; }

        public LocalServer(Func<HttpListenerContext, int, Task> handler)
        {
            var port = FreePort();
            BaseUrl = new Uri($"http://127.0.0.1:{port}/v1/");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                var n = 0;
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _listener.GetContextAsync(); } catch (HttpListenerException) { return; } catch (ObjectDisposedException) { return; }
                    using var reader = new System.IO.StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    lock (Requests)
                    {
                        Requests.Add((ctx.Request.HttpMethod, ctx.Request.Url!.AbsolutePath, reader.ReadToEnd(), ctx.Request.Headers["Idempotency-Key"]));
                    }
                    var attempt = Interlocked.Increment(ref n);
                    _ = Task.Run(async () =>
                    {
                        try { await handler(ctx, attempt); ctx.Response.Close(); } catch (HttpListenerException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
                    });
                }
            });
        }

        public static async Task Json(HttpListenerContext ctx, int status, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
        }

        public void Dispose() => _listener.Close();
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private static PushimoClient Client(Uri baseUrl, int maxRetries = 0, TimeSpan? timeout = null) => new(new PushimoClientOptions
    {
        ApiKey = Key,
        Source = "Tests",
        BaseUrl = baseUrl,
        MaxRetries = maxRetries,
        Timeout = timeout ?? TimeSpan.FromSeconds(5),
    });

    [Fact]
    public void ReadsKeyFromEnvironment()
    {
        Environment.SetEnvironmentVariable("PUSHIMO_API_KEY", Key);
        try
        {
            using var client = new PushimoClient();
            Assert.DoesNotContain(Key, client.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PUSHIMO_API_KEY", null);
        }
    }

    [Fact]
    public void ToStringAndExceptionsNeverContainKey()
    {
        using var client = new PushimoClient(Key);
        Assert.DoesNotContain("pak_live_", client.ToString(), StringComparison.Ordinal);
        var e = Assert.Throws<PushimoConfigurationException>(() => new PushimoClient("PUSHIMO-ABCD-EFGH"));
        Assert.Equal("unsupported_credential", e.Code);
        Assert.DoesNotContain("ABCD", e.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendsUtf8JsonAndNewIdempotencyKeyPerSend()
    {
        using var server = new LocalServer((ctx, _) => LocalServer.Json(ctx, 202, Accepted));
        using var client = Client(server.BaseUrl);
        var first = await client.SendAsync(new Notification { Title = "Commande reçue €", Message = "Ünïcødé 🚀 <b>" });
        await client.SendAsync(new Notification { Title = "Second" });

        Assert.Equal("ntf_1", first.Id);
        Assert.Equal("POST", server.Requests[0].Method);
        Assert.Equal("/v1/push", server.Requests[0].Path);
        using var doc = JsonDocument.Parse(server.Requests[0].Body);
        Assert.Equal("Commande reçue €", doc.RootElement.GetProperty("title").GetString());
        Assert.Equal("Ünïcødé 🚀 <b>", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("Tests", doc.RootElement.GetProperty("source").GetString());
        Assert.NotEqual(server.Requests[0].IdempotencyKey, server.Requests[1].IdempotencyKey);
        Assert.True(Guid.TryParse(server.Requests[1].IdempotencyKey, out _));
    }

    [Fact]
    public async Task TimeoutIsRetriedWithSameKeyThenFails()
    {
        using var server = new LocalServer((_, _) => Task.Delay(TimeSpan.FromSeconds(3)));
        using var client = Client(server.BaseUrl, maxRetries: 1, timeout: TimeSpan.FromMilliseconds(200));
        client.Delay = (_, _) => Task.CompletedTask;
        var e = await Assert.ThrowsAsync<PushimoTimeoutException>(() => client.SendAsync(new Notification { Title = "Hi" }));
        Assert.IsAssignableFrom<PushimoConnectionException>(e);
        Assert.Equal("timeout", e.Code);
        await Task.Delay(100);
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(server.Requests[0].IdempotencyKey, server.Requests[1].IdempotencyKey);
    }

    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        using var server = new LocalServer((ctx, _) =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.RedirectLocation = "http://127.0.0.1:1/elsewhere";
            return Task.CompletedTask;
        });
        using var client = Client(server.BaseUrl);
        var e = await Assert.ThrowsAsync<PushimoException>(() => client.SendAsync(new Notification { Title = "Hi" }));
        Assert.Equal(302, e.HttpStatus);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ConnectionRefusedIsConnectionError()
    {
        using var client = Client(new Uri($"http://127.0.0.1:{FreePort()}/v1/"));
        var e = await Assert.ThrowsAsync<PushimoConnectionException>(() => client.GetAccountAsync());
        Assert.Equal("connection_error", e.Code);
    }

    [Fact]
    public async Task CallerCancellationIsNotRetriedOrWrapped()
    {
        using var server = new LocalServer((_, _) => Task.Delay(TimeSpan.FromSeconds(3)));
        using var client = Client(server.BaseUrl, maxRetries: 2);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(new Notification { Title = "Hi" }, null, cts.Token));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ErrorEnvelopeIsMapped()
    {
        using var server = new LocalServer((ctx, _) =>
        {
            ctx.Response.Headers["X-Request-Id"] = "req_9";
            return LocalServer.Json(ctx, 422, "{\"error\":{\"code\":\"unprocessable\",\"message\":\"Bad source\",\"details\":{\"field\":\"source\"}},\"meta\":{\"request_id\":\"req_9\"}}");
        });
        using var client = Client(server.BaseUrl, maxRetries: 2);
        var e = await Assert.ThrowsAsync<PushimoValidationException>(() => client.SendAsync(new Notification { Title = "Hi" }));
        Assert.Equal("source", e.Field);
        Assert.Equal("req_9", e.RequestId);
        Assert.Equal("Bad source", e.Message);
        Assert.Single(server.Requests);
    }

    [Fact]
    public void LocalValidationRejectsBadInput()
    {
        using var client = new PushimoClient(Key);
        var e = Assert.Throws<PushimoValidationException>(() => PushimoClient.BuildSendBody(new Notification { Title = "Hi", ImageUrl = "http://x.test/a.png" }, "S"));
        Assert.Equal("image_url", e.Field);
        Assert.Throws<PushimoValidationException>(() => PushimoClient.BuildSendBody(new Notification { Title = "Hi" }, null));
        Assert.Throws<PushimoValidationException>(() => PushimoClient.BuildSendBody(new Notification { Title = "Hi", Devices = Enumerable.Repeat("dev_x", 1).ToList() }, "S"));
    }
}
