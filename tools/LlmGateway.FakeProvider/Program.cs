using System.Collections.Concurrent;
using System.Text.Json.Nodes;

// A pretend LLM provider that speaks the OpenAI and Anthropic formats and fails ON PURPOSE when told to.
// Many independent fakes live side by side: /p/main/..., /p/backup/... each have their own state.
//
//   POST /p/{name}/v1/chat/completions   the "LLM", OpenAI format
//   POST /p/{name}/v1/messages           the same "LLM", Anthropic format (strict, like the real one)
//   POST /p/{name}/control               { "mode": "ok", "delayMs": 0, "script": ["429", "429", "ok"] }
//   GET  /p/{name}/control               { "calls": 3, "mode": "ok", ... }
//
// Modes / script steps:
//   ok             200 with an answer and usage
//   429            429 with "retry-after: 0"  (normal rate limit: retry)
//   429-spend-cap  429 with NO retry-after    (spend cap: don't retry)
//   529            529 overloaded             (retry)
//   500            500 server error           (retry)
//   unreadable     200 whose body is not an answer
// The script runs first, one step per call; after it, every call uses "mode".

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var fakes = new ConcurrentDictionary<string, FakeState>();

app.MapPost("/p/{name}/v1/chat/completions", (string name, HttpContext http, JsonObject body)
    => HandleAsync(name, http, body, anthropic: false));

// Rejects what the real Anthropic API rejects, so a translation mistake in the gateway fails the tests.
app.MapPost("/p/{name}/v1/messages", async (string name, HttpContext http, JsonObject body) =>
{
    if (!http.Request.Headers.ContainsKey("x-api-key"))
        return Results.Json(AnthropicError("authentication_error", "x-api-key header is required"), statusCode: 401);
    if (!http.Request.Headers.ContainsKey("anthropic-version"))
        return Results.Json(AnthropicError("invalid_request_error", "anthropic-version header is required"), statusCode: 400);
    if (body["max_tokens"] is null)
        return Results.Json(AnthropicError("invalid_request_error", "max_tokens: Field required"), statusCode: 400);
    if (body["temperature"] is not null)
        return Results.Json(AnthropicError("invalid_request_error", "temperature: not supported in this API version"), statusCode: 400);

    return await HandleAsync(name, http, body, anthropic: true);
});

app.MapPost("/p/{name}/control", (string name, ControlRequest control) =>
{
    var fake = fakes.GetOrAdd(name, _ => new FakeState());
    fake.Apply(control);
    return Results.Ok(fake.Snapshot());
});

app.MapGet("/p/{name}/control", (string name) => Results.Ok(fakes.GetOrAdd(name, _ => new FakeState()).Snapshot()));

app.Run();

// Counts the call, then answers as the script or mode says, in the endpoint's format.
async Task<IResult> HandleAsync(string name, HttpContext http, JsonObject body, bool anthropic)
{
    var fake = fakes.GetOrAdd(name, _ => new FakeState());
    var callNo = Interlocked.Increment(ref fake.Calls);

    if (fake.DelayMs > 0)
    {
        await Task.Delay(fake.DelayMs); // pretend the model is thinking
    }

    object Fail(string type, string message) => anthropic ? AnthropicError(type, message) : Error(message);

    switch (fake.NextStep())
    {
        case "429":
            http.Response.Headers["retry-after"] = "0";
            return Results.Json(Fail("rate_limit_error", "Rate limit reached. Slow down."), statusCode: 429);
        case "429-spend-cap":
            return Results.Json(Fail("rate_limit_error", "Spend cap reached for this month."), statusCode: 429);
        case "529":
            return Results.Json(Fail("overloaded_error", "Overloaded."), statusCode: 529);
        case "500":
            return Results.Json(Fail("api_error", "Internal server error."), statusCode: 500);
        case "unreadable":
            return Results.Json(new { unexpected = "not an answer" });
        default:
            return Results.Json(anthropic ? AnthropicAnswer(body, callNo) : Answer(body, callNo));
    }
}

static object Error(string message) => new { error = new { message, type = "fake_error" } };

static object AnthropicError(string type, string message) => new { type = "error", error = new { type, message } };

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

// A valid Anthropic-format answer with the same token total Answer() gives for the same text.
static object AnthropicAnswer(JsonObject body, int callNo)
{
    var messages = body["messages"]?.AsArray() ?? new JsonArray();
    var system = body["system"]?.GetValue<string>();
    var lastUser = messages.LastOrDefault()?["content"]?.GetValue<string>() ?? "";
    var promptTokens = messages.Sum(m => (m?["content"]?.GetValue<string>()?.Length ?? 0) / 4 + 3) + 3
        + (system is null ? 0 : system.Length / 4 + 3);
    var cached = promptTokens / 2; // pretend half the prompt was read from Anthropic's cache
    var outputTokens = Math.Min(body["max_tokens"]!.GetValue<int>(), 20);
    var preview = lastUser.Length > 60 ? lastUser[..60] : lastUser;

    return new
    {
        id = $"msg_fake{Guid.NewGuid():N}",
        type = "message",
        role = "assistant",
        model = body["model"]?.GetValue<string>() ?? "fake",
        content = new[] { new { type = "text", text = $"Fake answer #{callNo} to: {preview}" } },
        stop_reason = "end_turn",
        usage = new { input_tokens = promptTokens - cached, cache_creation_input_tokens = 0, cache_read_input_tokens = cached, output_tokens = outputTokens }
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