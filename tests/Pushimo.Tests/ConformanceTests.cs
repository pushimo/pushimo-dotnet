using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Pushimo.Tests;

/// <summary>Runs the shared fixtures (spec/fixtures/cases.json, CONFORMANCE.md) through a mock handler.</summary>
public class ConformanceTests
{
    private static readonly JsonObject Fixtures = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "cases.json")))!.AsObject();
    private static readonly Regex Uuid4 = new("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$");

    public static IEnumerable<object[]> Cases() =>
        Fixtures["cases"]!.AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    internal sealed class MockHandler : HttpMessageHandler
    {
        private readonly Queue<JsonObject> _responses;
        public List<(HttpRequestMessage Request, string? Body)> Calls { get; } = new();

        public MockHandler(IEnumerable<JsonObject> responses) => _responses = new Queue<JsonObject>(responses);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            var next = _responses.Dequeue();
            var transport = next["transport"]?.GetValue<string>();
            if (transport == "network_error")
            {
                throw new HttpRequestException("simulated");
            }
            if (transport == "timeout")
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            var raw = next["raw_body"]?.GetValue<string>() ?? next["body"]!.ToJsonString();
            var response = new HttpResponseMessage((HttpStatusCode)next["status"]!.GetValue<int>()) { Content = new StringContent(raw, Encoding.UTF8) };
            response.Content.Headers.ContentType = null;
            foreach (var h in next["headers"]?.AsObject() ?? new JsonObject())
            {
                var v = h.Value!.GetValue<string>();
                if (!response.Headers.TryAddWithoutValidation(h.Key, v))
                {
                    response.Content.Headers.TryAddWithoutValidation(h.Key, v);
                }
            }
            return response;
        }
    }

    private static string? Iso(DateTimeOffset? t) => t?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static JsonObject? QuotaNode(Quota? q) =>
        q is null ? null : new JsonObject { ["limit"] = q.Limit, ["remaining"] = q.Remaining, ["reset"] = Iso(q.Reset) };

    private static JsonObject Ent(Entitlements e) => new()
    {
        ["plan"] = e.Plan,
        ["status"] = e.Status,
        ["period_start"] = Iso(e.PeriodStart),
        ["period_end"] = Iso(e.PeriodEnd),
        ["cancel_at_period_end"] = e.CancelAtPeriodEnd,
        ["limits"] = new JsonObject { ["notifications"] = e.NotificationLimit, ["send_rate_per_minute"] = e.SendRatePerMinute },
        ["usage"] = new JsonObject { ["notifications"] = e.NotificationsUsed },
    };

    private static JsonObject? Canonical(object? r) => r switch
    {
        SendResult s => new JsonObject
        {
            ["id"] = s.Id,
            ["source_id"] = s.SourceId,
            ["status"] = s.Status,
            ["deduplicated"] = s.Deduplicated,
            ["devices"] = s.Devices,
            ["quota"] = QuotaNode(s.Quota),
            ["rate_limit"] = s.RateLimit is null ? null : new JsonObject { ["limit"] = s.RateLimit.Limit, ["remaining"] = s.RateLimit.Remaining, ["reset"] = s.RateLimit.Reset },
            ["request_id"] = s.RequestId,
        },
        Account a => new JsonObject
        {
            ["account"] = new JsonObject { ["id"] = a.Id, ["name"] = a.Name, ["email"] = a.Email },
            ["plan"] = new JsonObject { ["key"] = a.Plan.Key, ["name"] = a.Plan.Name, ["paid"] = a.Plan.Paid },
            ["entitlements"] = Ent(a.Entitlements),
            ["devices"] = new JsonObject
            {
                ["limit"] = a.DeviceLimit,
                ["used"] = a.DevicesUsed,
                ["list"] = new JsonArray(a.Devices.Select(d => (JsonNode)new JsonObject
                {
                    ["id"] = d.Id,
                    ["name"] = d.Name,
                    ["platform"] = d.Platform,
                    ["model"] = d.Model,
                    ["push_enabled"] = d.PushEnabled,
                }).ToArray()),
            },
            ["history_days"] = a.HistoryDays,
            ["upgrade_url"] = a.UpgradeUrl,
            ["request_id"] = a.RequestId,
        },
        Usage u => Ent(u).Also(o => o["request_id"] = u.RequestId),
        _ => null,
    };

    private static void Partial(JsonNode? expected, JsonNode? actual, string path)
    {
        switch (expected)
        {
            case null:
                Assert.True(actual is null, $"{path}: expected null, got {actual?.ToJsonString()}");
                break;
            case JsonObject o:
                Assert.True(actual is JsonObject, $"{path}: expected object, got {actual?.ToJsonString()}");
                foreach (var kv in o)
                {
                    Partial(kv.Value, actual!.AsObject()[kv.Key], $"{path}.{kv.Key}");
                }
                break;
            case JsonArray arr:
                Assert.True(actual is JsonArray a && a.Count == arr.Count, $"{path}: array length");
                for (var i = 0; i < arr.Count; i++)
                {
                    Partial(arr[i], actual!.AsArray()[i], $"{path}[{i}]");
                }
                break;
            default:
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.ToJsonString()), actual is null ? null : JsonNode.Parse(actual.ToJsonString())),
                    $"{path}: expected {expected.ToJsonString()}, got {actual?.ToJsonString() ?? "null"}");
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Case(string name)
    {
        var c = Fixtures["cases"]!.AsArray().First(x => x!["name"]!.GetValue<string>() == name)!.AsObject();
        if (c["dynamic_only"]?.GetValue<bool>() == true)
        {
            return; // input cannot be expressed with C# types
        }
        Environment.SetEnvironmentVariable("PUSHIMO_API_KEY", null);
        var handler = new MockHandler((c["responses"]?.AsArray() ?? new JsonArray()).Select(r => r!.AsObject()));
        var cc = c["client"]?.AsObject() ?? new JsonObject();
        var options = new PushimoClientOptions
        {
            ApiKey = cc.ContainsKey("api_key") ? cc["api_key"]!.GetValue<string>() : Fixtures["api_key"]!.GetValue<string>(),
            Source = cc["source"]?.GetValue<string>(),
            HttpClient = new HttpClient(handler),
            Timeout = TimeSpan.FromMilliseconds(50),
        };
        if (cc["base_url"] is { } b)
        {
            options.BaseUrl = new Uri(b.GetValue<string>());
        }
        if (cc["max_retries"] is { } m)
        {
            options.MaxRetries = m.GetValue<int>();
        }

        var sleeps = new List<double>();
        object? result = null;
        PushimoException? error = null;
        try
        {
            using var client = new PushimoClient(options);
            client.Delay = (d, _) => { sleeps.Add(d.TotalSeconds); return Task.CompletedTask; };
            switch (c["operation"]!.GetValue<string>())
            {
                case "send":
                    var p = c["params"]!.AsObject();
                    var n = new Notification
                    {
                        Source = p["source"]?.GetValue<string>(),
                        Title = p["title"]?.GetValue<string>() ?? "",
                        Message = p["message"]?.GetValue<string>(),
                        Priority = p["priority"]?.GetValue<string>() switch { "low" => Priority.Low, "normal" => Priority.Normal, "high" => Priority.High, _ => null },
                        Url = p["url"]?.GetValue<string>(),
                        ImageUrl = p["image_url"]?.GetValue<string>(),
                        Metadata = p["metadata"]?.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>()),
                        DedupeKey = p["dedupe_key"]?.GetValue<string>(),
                        Devices = p["devices"]?.AsArray().Select(x => x!.GetValue<string>()).ToList(),
                    };
                    var so = c["options"] is { } o ? new SendOptions { IdempotencyKey = o["idempotency_key"]!.GetValue<string>() } : null;
                    result = await client.SendAsync(n, so);
                    break;
                case "account":
                    result = await client.GetAccountAsync();
                    break;
                case "usage":
                    result = await client.GetUsageAsync();
                    break;
            }
        }
        catch (PushimoException e)
        {
            error = e;
        }

        if (c["expect_error"] is JsonObject expectError)
        {
            Assert.NotNull(error);
            var type = error!.GetType().Name;
            type = type == "PushimoException" ? "PushimoError" : type.Replace("Pushimo", "", StringComparison.Ordinal).Replace("Exception", "Error", StringComparison.Ordinal);
            Partial(expectError, new JsonObject
            {
                ["type"] = type,
                ["code"] = error.Code,
                ["http_status"] = error.HttpStatus,
                ["field"] = error.Field,
                ["retry_after"] = error.RetryAfter,
                ["request_id"] = error.RequestId,
                ["message"] = error.Message,
                ["quota"] = QuotaNode(error.Quota),
            }, "error");
        }
        else
        {
            Assert.True(error is null, error?.ToString());
        }
        if (c["expect_result"] is { } expectResult)
        {
            Partial(expectResult, Canonical(result), "result");
        }
        if (c["expect_attempts"] is { } attempts)
        {
            Assert.Equal(attempts.GetValue<int>(), handler.Calls.Count);
        }
        if (c["expect_sleeps"] is JsonArray expectSleeps)
        {
            Assert.Equal(expectSleeps.Select(x => x!.GetValue<double>()).ToList(), sleeps);
        }
        var exp = c["expect_request"]?.AsObject() ?? new JsonObject();
        foreach (var (request, body) in handler.Calls)
        {
            if (exp["method"] is { } method)
            {
                Assert.Equal(method.GetValue<string>(), request.Method.Method);
            }
            if (exp["path"] is { } path)
            {
                Assert.Equal(path.GetValue<string>(), request.RequestUri!.AbsolutePath);
                Assert.StartsWith("https://api.pushimo.com/", request.RequestUri.AbsoluteUri, StringComparison.Ordinal);
            }
            if (exp["url"] is { } url)
            {
                Assert.Equal(url.GetValue<string>(), request.RequestUri!.AbsoluteUri);
            }
            foreach (var h in exp["headers"]?.AsObject() ?? new JsonObject())
            {
                var value = h.Value!.GetValue<string>();
                string? actual = request.Headers.TryGetValues(h.Key, out var v) ? string.Join(",", v)
                    : request.Content?.Headers.TryGetValues(h.Key, out var cv) == true ? string.Join(",", cv!) : null;
                Assert.True(actual is not null, $"header {h.Key}");
                if (value == "{{uuid}}")
                {
                    Assert.Matches(Uuid4, actual!);
                }
                else if (value == "{{client}}")
                {
                    Assert.Matches(new Regex(@"^pushimo-dotnet/\d+\.\d+\.\d+"), actual!);
                }
                else
                {
                    Assert.Equal(value, actual);
                }
            }
            foreach (var h in exp["headers_absent"]?.AsArray() ?? new JsonArray())
            {
                var hn = h!.GetValue<string>();
                Assert.False(request.Headers.TryGetValues(hn, out _) || (request.Content?.Headers.TryGetValues(hn, out _) ?? false), $"header {hn} must be absent");
            }
            if (exp["body"] is { } expectedBody)
            {
                Assert.True(JsonNode.DeepEquals(expectedBody, JsonNode.Parse(body!)), $"body {body}");
            }
        }
        if (c["expect_same_idempotency_key"]?.GetValue<bool>() == true)
        {
            Assert.Single(handler.Calls.Select(x => string.Join(",", x.Request.Headers.GetValues("Idempotency-Key"))).Distinct());
        }
    }
}

internal static class JsonExtensions
{
    public static JsonObject Also(this JsonObject o, Action<JsonObject> f)
    {
        f(o);
        return o;
    }
}
