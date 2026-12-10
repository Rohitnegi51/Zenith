using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;

// Replays many requests against a running gateway, with duplicates on purpose,
// like the same shipment email being forwarded to several inboxes.
//
// Usage: dotnet run -- <gateway-url> <api-key> <route> [total=1000] [distinct=300] [parallel=20]
// Example: dotnet run -- http://localhost:5080 gw_abc123 extract 1000 300 20

if (args.Length < 3)
{
    Console.WriteLine("Usage: dotnet run -- <gateway-url> <api-key> <route> [total=1000] [distinct=300] [parallel=20]");
    return;
}

var gatewayUrl = args[0];
var apiKey = args[1];
var route = args[2];
var total = args.Length > 3 ? int.Parse(args[3]) : 1000;
var distinct = args.Length > 4 ? int.Parse(args[4]) : 300;
var parallel = args.Length > 5 ? int.Parse(args[5]) : 20;

var cities = new[] { "Dallas", "Chicago", "Atlanta", "Denver", "Phoenix", "Memphis", "Laredo", "Columbus" };
var emails = Enumerable.Range(0, distinct)
    .Select(i => $"Shipment #{i}: pick up in {cities[i % cities.Length]}, deliver to {cities[(i * 3 + 1) % cities.Length]}, {(i % 40 + 1) * 1000} lbs. Extract pickup, delivery and weight as JSON.")
    .ToArray();

using var http = new HttpClient { BaseAddress = new Uri(gatewayUrl), Timeout = TimeSpan.FromMinutes(5) };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

var outcomes = new ConcurrentDictionary<string, int>();
var random = new Random(42); // fixed seed: the same "random" order every run
var picks = Enumerable.Range(0, total).Select(_ => emails[random.Next(emails.Length)]).ToArray();
var started = DateTime.UtcNow;

// At most `parallel` requests in flight: repeats arrive together (coalesced) and later (cached).
await Parallel.ForEachAsync(picks, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (email, ct) =>
{
    var response = await http.PostAsJsonAsync("/v1/chat/completions", new
    {
        model = route,
        messages = new[] { new { role = "user", content = email } },
        temperature = 0, // only temperature 0 is cached and coalesced
        max_tokens = 100
    }, ct);

    var outcome = response.Headers.TryGetValues("X-Gateway-Outcome", out var values) ? values.First() : "?";
    outcomes.AddOrUpdate($"{(int)response.StatusCode} {outcome}", 1, (_, n) => n + 1); // start at 1, or add 1
});

Console.WriteLine($"Sent {total} requests ({distinct} different emails) in {(DateTime.UtcNow - started).TotalSeconds:F1} s");
foreach (var (key, count) in outcomes.OrderByDescending(x => x.Value))
{
    Console.WriteLine($"  {key,-22} {count,5}");
}
Console.WriteLine("Now open GET /admin/report for cost, savings and plan usage.");
