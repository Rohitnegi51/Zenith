using System.Text.Json.Serialization;
using LlmGateway.Api.Middleware;
using LlmGateway.Application;
using LlmGateway.Infrastructure;
using LlmGateway.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter())); // "PerToken", not 0
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddApplication(builder.Configuration);
builder.Services.AddInfrastructure();

var app = builder.Build();

// Learning-project shortcut: create/upgrade the tables at startup.
if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.MigrateAsync();
}

app.UseMiddleware<JsonExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();
app.Run();

// Public type so tests can start this app with WebApplicationFactory.
public sealed class GatewayApiMarker { }
