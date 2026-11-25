// Usage: PUSHIMO_API_KEY=pak_live_… dotnet run --project examples/Pushimo.Examples [send|account]
using System;
using System.Collections.Generic;
using Pushimo;

using var client = new PushimoClient(new PushimoClientOptions { Source = "SDK example" }); // reads PUSHIMO_API_KEY

try
{
    if (args.Length > 0 && args[0] == "account")
    {
        var account = await client.GetAccountAsync();
        Console.WriteLine($"{account.Name} on {account.Plan.Name}: {account.Entitlements.NotificationsUsed}/{account.Entitlements.NotificationLimit?.ToString() ?? "unlimited"} notifications");
        foreach (var device in account.Devices)
        {
            Console.WriteLine($"  {device.Id} {device.Name} ({(device.PushEnabled ? "ready" : "push off")})");
        }
        return 0;
    }

    var result = await client.SendAsync(new Notification
    {
        Title = "Hello from .NET",
        Message = "Sent with the Pushimo .NET SDK",
        Priority = Priority.Normal,
        Metadata = new Dictionary<string, string> { ["example"] = "true" },
    });
    Console.WriteLine($"Accepted and queued: {result.Id} for {result.Devices} phone(s)");
    return 0;
}
catch (PushimoQuotaExceededException e)
{
    Console.Error.WriteLine($"Monthly quota used up: {e.Message}");
}
catch (PushimoException e)
{
    Console.Error.WriteLine($"Pushimo {e.Code}: {e.Message} (request {e.RequestId})");
}
return 1;
