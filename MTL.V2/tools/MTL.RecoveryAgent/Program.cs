using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using MTL.RecoveryAgent;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("Recovery").Get<RecoveryAgentOptions>()
    ?? new RecoveryAgentOptions();
if (string.IsNullOrWhiteSpace(options.SharedSecret) || options.SharedSecret.StartsWith("CHANGE_ME_", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Recovery:SharedSecret must be configured with a strong value.");
}

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<RecoveryCoordinator>();
builder.Services.ConfigureHttpJsonOptions(json =>
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

var recovery = app.MapGroup("/api/recovery");
recovery.AddEndpointFilter(async (context, next) =>
{
    var supplied = context.HttpContext.Request.Headers["X-Recovery-Agent-Key"].ToString();
    var expectedBytes = Encoding.UTF8.GetBytes(options.SharedSecret);
    var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
    if (expectedBytes.Length != suppliedBytes.Length || !CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
    {
        return Results.Unauthorized();
    }

    return await next(context);
});
recovery.MapGet("/status", (RecoveryCoordinator coordinator, CancellationToken cancellationToken) =>
    coordinator.GetStatusAsync(cancellationToken));
recovery.MapPost("/operations", async (
    StartRecoveryRequest request,
    RecoveryCoordinator coordinator,
    CancellationToken cancellationToken) =>
{
    try
    {
        var operation = await coordinator.StartAsync(request, cancellationToken);
        return Results.Accepted(value: operation);
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { message = exception.Message });
    }
});

app.Run();
