using System.Collections.Concurrent;
using System.Text.Json.Nodes;

// A pretend LLM provider that speaks the OpenAI chat format and fails ON PURPOSE when told to.
// Many independent fakes live side by side: /p/main/..., /p/backup/... each have their own state.
//
//   POST /p/{name}/v1/chat/completions   the "LLM"
//   POST /p/{name}/control               { "mode": "ok", "delayMs": 0, "script": ["429", "429", "ok"] }
//   GET  /p/{name}/control               { "calls": 3, "mode": "ok", ... }
//
// Modes / script steps:
//   ok             200 with an answer and usage
//   429            429 with "retry-after: 0"  (normal rate limit: retry)
//   429-spend-cap  429 with NO retry-after    (spend cap: don't retry)
//   529            529 overloaded             (retry)
//   500            500 server error           (retry)
// The script runs first, one step per call; after it, every call uses "mode".

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var fakes = new ConcurrentDictionary<string, FakeState>();

app.MapPost("/p/{name}/v1/chat/completions", async (string name, HttpContext http, JsonObject body) =>
{
    var fake = fakes.GetOrAdd(name, _ => new FakeState());
    var callNo = Interlocked.Increment(ref fake.Calls);

    if (fake.DelayMs > 0)
    {
        await Task.Delay(fake.DelayMs); // pretend the model is thinking
    }

    switch (fake.NextStep())
    {
        case "429":
            http.Response.Headers["retry-after"] = "0";
            return Results.Json(Error("Rate limit reached. Slow down."), statusCode: 429);
        case "429-spend-cap":
            return Results.Json(Error("Spend cap reached for this month."), statusCode: 429);
        case "529":
            return Results.Json(Error("Overloaded."), statusCode: 529);
        case "500":
            return Results.Json(Error("Internal server error."), statusCode: 500);
        default:
            return Results.Json(Answer(body, callNo));
    }
});

app.MapPost("/p/{name}/control", (string name, ControlRequest control) =>
{
    var fake = fakes.GetOrAdd(name, _ => new FakeState());
    fake.Apply(control);
    return Results.Ok(fake.Snapshot());
});

app.MapGet("/p/{name}/control", (string name) => Results.Ok(fakes.GetOrAdd(name, _ => new FakeState()).Snapshot()));

app.Run();

static object Error(string message) => new { error = new { message, type = "fake_error" } };

// A valid OpenAI-format answer. Token counts: about 4 characters per token, like real English.
static object Answer(JsonObject body, int callNo)
{
    var messages = body["messages"]?.AsArray() ?? new JsonArray();
    var lastUser = messages.LastOrDefault()?["content"]?.GetValue<string>() ?? "";
    var promptTokens = messages.Sum(m => (m?["content"]?.GetValue<string>()?.Length ?? 0) / 4 + 3) + 3;
    var maxTokens = body["max_tokens"]?.GetValue<int>() ?? 256;
    var completionTokens = Math.Min(maxTokens, 20);
    var preview = lastUser.Length > 60 ? lastUser[..60] : lastUser;

    return new
    {
        id = $"fake-{Guid.NewGuid():N}",
        @object = "chat.completion",
        created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        model = body["model"]?.GetValue<string>() ?? "fake",
        choices = new[]
        {
            new { index = 0, message = new { role = "assistant", content = $"Fake answer #{callNo} to: {preview}" }, finish_reason = "stop" }
        },
        usage = new { prompt_tokens = promptTokens, completion_tokens = completionTokens, total_tokens = promptTokens + completionTokens }
    };
}

/// <summary>One fake provider's settings and call counter.</summary>
sealed class FakeState
{
    private readonly object _lock = new();
    private string _mode = "ok";
    private Queue<string> _script = new();

    public int Calls;
    public int DelayMs;

    public string NextStep()
    {
        lock (_lock) return _script.Count > 0 ? _script.Dequeue() : _mode;
    }

    public void Apply(ControlRequest control)
    {
        lock (_lock)
        {
            if (control.Mode is not null) _mode = control.Mode;
            if (control.DelayMs is not null) DelayMs = control.DelayMs.Value;
            if (control.Script is not null) _script = new Queue<string>(control.Script);
            if (control.ResetCalls == true) Calls = 0;
        }
    }

    public object Snapshot()
    {
        lock (_lock) return new { calls = Calls, mode = _mode, delayMs = DelayMs, scriptLeft = _script.ToArray() };
    }
}

sealed record ControlRequest(string? Mode, int? DelayMs, List<string>? Script, bool? ResetCalls);

/// <summary>Marker type so tests can start this app with WebApplicationFactory.</summary>
public sealed class FakeProviderMarker { }