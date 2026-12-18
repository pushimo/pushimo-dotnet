# Pushimo .NET SDK

The official C# / .NET library for the [Pushimo](https://pushimo.com) API. Send notifications from
your ASP.NET Core apps, worker services, console tools and scheduled jobs to your own connected phones.

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/pushimo-dotnet-demo-dark.svg">
  <img alt="C# code sends a push through the Pushimo API to your phone" src="assets/pushimo-dotnet-demo-light.svg" width="100%">
</picture>
</p>

```csharp
using var pushimo = new PushimoClient(new PushimoClientOptions { Source = "Shop" }); // reads PUSHIMO_API_KEY
await pushimo.SendAsync(new Notification { Title = "New order", Message = "Order #1042, €84.00" });
```

## Features

- Sends notifications with every field the API supports: source, title, message, priority, tap URL,
  image, metadata, deduplication key and phone targeting.
- Reads the account, plan, usage and phones behind your API key.
- Fully async, with a `CancellationToken` on every call. Nullable annotations throughout.
- Typed exceptions deriving from `PushimoException`.
- Safe automatic retries: one `Idempotency-Key` per send, so a retry never sends twice.
- No dependencies on .NET 8. On .NET Standard 2.0, only `System.Text.Json`.

## Requirements

- .NET 8 or later, or any runtime that supports .NET Standard 2.0 (.NET Framework 4.6.2+, .NET 6).
- A Pushimo account, the Pushimo app on at least one phone, and an API key from the
  [Pushimo dashboard](https://pushimo.com).

## Installation

```sh
dotnet add package Pushimo
```

## Quick start

```sh
export PUSHIMO_API_KEY=pak_live_…
```

```csharp
using Pushimo;

using var pushimo = new PushimoClient(new PushimoClientOptions { Source = "My app" });

var result = await pushimo.SendAsync(new Notification
{
    Title = "Deployment finished",
    Message = "v2.4.1 is live",
});
Console.WriteLine(result.Id); // ntf_…
```

The notification appears on every phone linked to your account.

## Authentication

The SDK authenticates with an **API key** (`pak_live_…`), sent as `Authorization: Bearer`.

- Create, rotate and revoke keys in the pushimo.com dashboard. A rotated key keeps working for 24 hours.
- Pass the key (`new PushimoClient("pak_live_…")` or `ApiKey` in the options), or leave it out and set `PUSHIMO_API_KEY`.
- The key never appears in `ToString()`, the debugger display or exceptions.
- Your **User Key** (`PUSHIMO-…`) only links phones and cannot send. A WordPress **site key**
  (`pwk_live_…`) only works in the Pushimo WordPress plugin. The client refuses both with a
  `PushimoConfigurationException`.

Create one `PushimoClient` and reuse it: it is thread-safe. In ASP.NET Core, register it as a singleton:

```csharp
builder.Services.AddSingleton(_ => new PushimoClient(new PushimoClientOptions
{
    ApiKey = builder.Configuration["Pushimo:ApiKey"],
    Source = "Shop",
}));
```

## Sending notifications

```csharp
var result = await pushimo.SendAsync(new Notification
{
    Source = "Shop",                 // required here or in PushimoClientOptions
    Title = "New order #1042",       // required
    Message = "Maria ordered 3 items\nTotal: €84.00",
    Priority = Priority.High,
    Url = "https://shop.example.com/admin/orders/1042",
    ImageUrl = "https://shop.example.com/img/1042.png",
    Metadata = new Dictionary<string, string> { ["order_id"] = "1042" },
    DedupeKey = "order-1042-created",
    Devices = new[] { "dev_01JD3K8Z9Q4W5E6R7T8Y9V0A1D" },
});

result.Id;            // ntf_…
result.SourceId;      // src_…
result.Status;        // "queued"
result.Deduplicated;  // true when DedupeKey matched an earlier send
result.Devices;       // phones it was queued for
result.Quota;         // Quota?, null when the headers are absent
result.RateLimit;     // RateLimit?
```

A successful send means Pushimo **accepted and queued** the notification. Delivery to the phones
happens right after, asynchronously. The API does not report per-phone delivery.

### Properties

Null properties are not sent.

| Property | Rules |
|---|---|
| `Source` | **Required** (here or in the options). 1–100 characters. Groups notifications in the app; created on first use. Free plan: 100 new source names per month. |
| `Title` | **Required.** 1–250 characters, one line. |
| `Message` | Up to 4,000 characters. Line breaks are kept. |
| `Priority` | `Priority.Low` (quiet), `Priority.Normal` (default), `Priority.High` (heads-up alert with its own sound). |
| `Url` | `http://` or `https://`, up to 2,048 characters. Opened when the notification is tapped. |
| `ImageUrl` | `https://` only, up to 2,048 characters. |
| `Metadata` | Up to 20 keys of 1–40 characters, values up to 500 characters. |
| `DedupeKey` | Up to 128 characters. The same key within 24 hours returns the original result and sends nothing new. |
| `Devices` | Up to 20 phone ids (`dev_…`, from `GetAccountAsync`). Unknown ids are ignored; if none can receive push, every phone receives it. |

Formatting: `message` may use `<b>`/`<strong>`, `<i>`/`<em>`, `<u>`, `<p>`, `<br>` and `<a href="https://…">`
links (http/https only). Every other tag is removed by the API, and links show only their text in the apps.
The API also keeps a plain-text copy for lock screens. Length limits apply after that cleaning, so they are
checked by the API, not locally.

One accepted send counts as one notification against your monthly quota, however many phones
receive it. Rejected and deduplicated sends are not counted.

## Account and usage

```csharp
var account = await pushimo.GetAccountAsync();

account.Name;
account.Plan.Name;                        // "API Free"
account.Entitlements.NotificationsUsed;
account.Entitlements.NotificationLimit;   // null when unlimited

foreach (var device in account.Devices)
{
    Console.WriteLine($"{device.Id} {device.Name} {(device.PushEnabled ? "ready" : "push off")}");
}

var usage = await pushimo.GetUsageAsync();
usage.NotificationsUsed;
usage.PeriodEnd;                          // DateTimeOffset? (UTC)
```

`PushEnabled` tells whether a send would reach that phone now. Pushimo does not report whether a
phone is online.

## Configuration

```csharp
var pushimo = new PushimoClient(new PushimoClientOptions
{
    ApiKey = "pak_live_…",
    Source = "Billing",                     // default source for every send
    Timeout = TimeSpan.FromSeconds(10),     // per attempt (default 10 s)
    MaxRetries = 2,                         // extra attempts after a retryable failure (default 2, 0 disables)
    AppInfo = "billing/3.2",                // appended to the X-Pushimo-Client header
    HttpClient = httpClientFromFactory,     // optional; you own and dispose it
});
```

The `CancellationToken` passed to each call bounds the whole call, retries included. `BaseUrl`
exists for local testing only and must be `https://` (or `http://localhost`).

When you pass your own `HttpClient`, configure its handler with `AllowAutoRedirect = false`. The
client the SDK creates itself never follows redirects.

## Error handling

Every exception derives from `PushimoException`, which carries `Message` (the API's message, safe to
show), `Code`, `HttpStatus`, `Details`, `Field`, `RequestId`, `RetryAfter` and `Quota`.
A cancelled `CancellationToken` throws the usual `OperationCanceledException`.

| Exception | When |
|---|---|
| `PushimoValidationException` | A property is invalid (checked locally, or HTTP 400, 413, 422). `Field` names it. |
| `PushimoAuthenticationException` | 401: the key is missing, malformed or unknown. |
| `PushimoPermissionDeniedException` | 403: key revoked or rotated more than 24 hours ago, account suspended, or wrong key type. |
| `PushimoQuotaExceededException` | 402: monthly quota used up. `Details["resets_at"]` says when it resets. |
| `PushimoRateLimitException` | 429 after the automatic retries. `RetryAfter` is in seconds. |
| `PushimoConflictException` | 409: the same request or `DedupeKey` is still being processed. |
| `PushimoNotFoundException` | 404 or 405, usually a wrong `BaseUrl`. |
| `PushimoServerException` | 5xx, or a response that could not be read. |
| `PushimoConnectionException` | Network failure. `PushimoTimeoutException` derives from it. |
| `PushimoConfigurationException` | Invalid options, missing key, or a User Key or site key. |

```csharp
try
{
    await pushimo.SendAsync(new Notification { Title = "Backup done" });
}
catch (PushimoQuotaExceededException)
{
    // Upgrade, or wait for the reset.
}
catch (PushimoException e)
{
    logger.LogError("Pushimo {Code}: {Message} (request {RequestId})", e.Code, e.Message, e.RequestId);
}
```

See [`examples/Pushimo.Examples`](examples/Pushimo.Examples) for a runnable program.

## Retries and idempotency

- The SDK retries network errors, timeouts, 409, 429, 500, 502, 503 and 504, up to `MaxRetries`
  times, with exponential backoff. It waits `Retry-After` when the API sends it, and stops at once
  when that is more than 60 seconds.
- It never retries 400, 401, 402, 403, 404, 405, 413 or 422.
- Every `SendAsync` carries an `Idempotency-Key`, the same one on each retry, so a retry after a
  timeout does not create a second notification or count twice. Pass
  `new SendOptions { IdempotencyKey = "…" }` to use your own.
- `DedupeKey` is different: it is your business key (for example `order-1042-created`). Any send
  with the same key in the next 24 hours, from any process, returns the original result with
  `Deduplicated = true`.

## Troubleshooting

| Symptom | Check |
|---|---|
| `PushimoConfigurationException` with code `missing_api_key` | Pass the key or set `PUSHIMO_API_KEY` for the process (services often have a different environment). |
| `PushimoAuthenticationException` | Copy the key again from the dashboard. It starts with `pak_live_`. |
| `PushimoPermissionDeniedException` with code `api_key_revoked` | The key was revoked or rotated more than 24 hours ago. Use the new key. |
| `PushimoValidationException` on `source` with code `unprocessable` | The Free plan's 100 new source names per month are used. Use a fixed source name. |
| `result.Devices == 0` | No phone is linked, or none has push enabled. Open the Pushimo app. |

Include `RequestId` when you contact support.

## Compatibility

| SDK | Pushimo API | .NET |
|---|---|---|
| 1.x | v1, API 0.10.0 or later (contract v1.9) | .NET 8+, .NET Standard 2.0 |

The SDK follows [Semantic Versioning](https://semver.org/). New optional API fields arrive in minor
releases. Unknown response fields are ignored, so older SDK versions keep working when the API grows.

## Documentation

- Pushimo docs: https://pushimo.com/docs/
- API base URL: `https://api.pushimo.com/v1/`

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md). Report vulnerabilities privately as described in
[SECURITY.md](SECURITY.md).

## License

MIT. See [LICENSE](LICENSE).
