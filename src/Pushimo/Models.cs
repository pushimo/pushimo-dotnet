using System;
using System.Collections.Generic;

namespace Pushimo
{
    /// <summary>Notification priority. <see cref="High"/> uses a heads-up alert and its own sound; <see cref="Low"/> is quiet.</summary>
    public enum Priority
    {
        /// <summary>Delivered quietly.</summary>
        Low,
        /// <summary>The default.</summary>
        Normal,
        /// <summary>Heads-up alert with its own sound.</summary>
        High,
    }

    /// <summary>Input of <see cref="PushimoClient.SendAsync"/>. Null properties are not sent.</summary>
    public sealed class Notification
    {
        /// <summary>Required here or as <see cref="PushimoClientOptions.Source"/>. 1–100 characters. Groups notifications in the app.</summary>
        public string? Source { get; set; }

        /// <summary>Required. 1–250 characters, one line.</summary>
        public string Title { get; set; } = "";

        /// <summary>Up to 4,000 characters. Line breaks are kept.</summary>
        public string? Message { get; set; }

        /// <summary>Defaults to normal.</summary>
        public Priority? Priority { get; set; }

        /// <summary><c>http://</c> or <c>https://</c>, opened when the notification is tapped.</summary>
        public string? Url { get; set; }

        /// <summary><c>https://</c> only.</summary>
        public string? ImageUrl { get; set; }

        /// <summary>Up to 20 keys of 1–40 characters, values up to 500 characters.</summary>
        public IDictionary<string, string>? Metadata { get; set; }

        /// <summary>The same key within 24 hours returns the original result and sends nothing new. Up to 128 characters.</summary>
        public string? DedupeKey { get; set; }

        /// <summary>Up to 20 phone ids (<c>dev_…</c>). Only these phones receive the notification.</summary>
        public IList<string>? Devices { get; set; }
    }

    /// <summary>Per-call options of <see cref="PushimoClient.SendAsync"/>.</summary>
    public sealed class SendOptions
    {
        /// <summary>Your own Idempotency-Key. By default a new GUID is used per send and reused on its retries.</summary>
        public string? IdempotencyKey { get; set; }
    }

    /// <summary>Monthly quota. <see cref="Remaining"/> can be 0 during a paid plan's grace while sends are still accepted.</summary>
    public sealed record Quota(int Limit, int Remaining, DateTimeOffset? Reset);

    /// <summary>Rate-limit window. <see cref="Reset"/> is a Unix timestamp in seconds.</summary>
    public sealed record RateLimit(int Limit, int Remaining, long Reset);

    /// <summary>The notification was accepted and queued. It does not mean a phone received it.</summary>
    public sealed record SendResult
    {
        /// <summary>Notification id (<c>ntf_…</c>).</summary>
        public string Id { get; init; } = "";
        /// <summary>Source id (<c>src_…</c>).</summary>
        public string SourceId { get; init; } = "";
        /// <summary>Always <c>queued</c>.</summary>
        public string Status { get; init; } = "queued";
        /// <summary>True when the dedupe key matched an earlier send: nothing new was sent or counted.</summary>
        public bool Deduplicated { get; init; }
        /// <summary>Phones the notification was queued for (can be 0).</summary>
        public int? Devices { get; init; }
        /// <summary>Quota headers, when present.</summary>
        public Quota? Quota { get; init; }
        /// <summary>Rate-limit headers, when present.</summary>
        public RateLimit? RateLimit { get; init; }
        /// <summary>Request id, to give to support.</summary>
        public string? RequestId { get; init; }
    }

    /// <summary>Plan period, limits and usage of the API product.</summary>
    public record Entitlements
    {
        /// <summary>e.g. <c>api_free</c>, <c>api_pro</c>.</summary>
        public string Plan { get; init; } = "";
        /// <summary><c>active</c>, <c>grace</c>, <c>canceled</c> or <c>expired</c>.</summary>
        public string Status { get; init; } = "";
        /// <summary>Start of the current period.</summary>
        public DateTimeOffset? PeriodStart { get; init; }
        /// <summary>End of the current period (the quota resets then).</summary>
        public DateTimeOffset? PeriodEnd { get; init; }
        /// <summary>True when the subscription ends at the period end.</summary>
        public bool CancelAtPeriodEnd { get; init; }
        /// <summary>Monthly notification limit.</summary>
        public int? NotificationLimit { get; init; }
        /// <summary>Sends allowed per minute and key.</summary>
        public int? SendRatePerMinute { get; init; }
        /// <summary>Notifications used in the current period.</summary>
        public int? NotificationsUsed { get; init; }
    }

    /// <summary>Result of <see cref="PushimoClient.GetUsageAsync"/>.</summary>
    public sealed record Usage : Entitlements
    {
        /// <summary>Request id, to give to support.</summary>
        public string? RequestId { get; init; }
    }

    /// <summary>A phone linked to the account.</summary>
    public sealed record Device
    {
        /// <summary>Usable in <see cref="Notification.Devices"/>.</summary>
        public string Id { get; init; } = "";
        /// <summary>Display name.</summary>
        public string Name { get; init; } = "";
        /// <summary><c>android</c> or <c>ios</c>.</summary>
        public string Platform { get; init; } = "";
        /// <summary>Device model, when known.</summary>
        public string? Model { get; init; }
        /// <summary>True when a send reaches this phone right now. There is no online status.</summary>
        public bool PushEnabled { get; init; }
    }

    /// <summary>Plan of the account's API product.</summary>
    public sealed record Plan(string Key, string Name, bool Paid);

    /// <summary>Result of <see cref="PushimoClient.GetAccountAsync"/>.</summary>
    public sealed record Account
    {
        /// <summary>Account id (<c>acc_…</c>).</summary>
        public string Id { get; init; } = "";
        /// <summary>Account name.</summary>
        public string Name { get; init; } = "";
        /// <summary>Account e-mail.</summary>
        public string Email { get; init; } = "";
        /// <summary>API plan.</summary>
        public Plan Plan { get; init; } = new Plan("", "", false);
        /// <summary>Period, limits and usage.</summary>
        public Entitlements Entitlements { get; init; } = new Entitlements();
        /// <summary>Phones the plan allows.</summary>
        public int? DeviceLimit { get; init; }
        /// <summary>Phones linked.</summary>
        public int? DevicesUsed { get; init; }
        /// <summary>Up to 50 phones, most recently seen first.</summary>
        public IReadOnlyList<Device> Devices { get; init; } = Array.Empty<Device>();
        /// <summary>Days of history kept in the app.</summary>
        public int? HistoryDays { get; init; }
        /// <summary>Where to upgrade.</summary>
        public string? UpgradeUrl { get; init; }
        /// <summary>Request id, to give to support.</summary>
        public string? RequestId { get; init; }
    }
}
