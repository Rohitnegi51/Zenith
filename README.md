# LLM Gateway

An OpenAI-compatible gateway in .NET 10 and PostgreSQL that sits between apps and LLM providers. Apps call a route name (for example `extract`); the gateway picks the plan, and every attempt is written to a ledger.

It does: API-key auth, retries with backoff, a response cache, request coalescing, per-customer budgets (atomic SQL), per-plan token-bucket rate limits, circuit breakers with fallback, and billing-aware spillover across pay-per-token, monthly-allowance and reserved-capacity plans. `GET /admin/report` and `GET /v1/usage` turn the ledger into cost, savings and plan usage.

## Measured result

Replayed 1,000 requests (300 distinct shipment emails, 20 in flight) through the gateway against a fake provider:
70.8% answered without a provider call (681 cache hits + 27 coalesced), ₹28.22 shadow cost saved,
37,437 tokens not sent, 0 budget overspends.

These come from the fake provider in this repo and example shadow prices (₹300 / ₹1,500 per 1M input / output tokens), not a paid API.

## Run it

```powershell
docker compose up -d
dotnet run --project tools/LlmGateway.FakeProvider
dotnet run --project src/LlmGateway.Api
dotnet run --project tools/LlmGateway.LoadTest -- http://localhost:5080 <api-key> extract 1000 300 20
```

Tests: `dotnet test` (needs Docker for Testcontainers).
