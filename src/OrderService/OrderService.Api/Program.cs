using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Cosmos;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OrderService.Api.Infrastructure.Caching;
using OrderService.Api.Infrastructure.CosmosDb;
using OrderService.Api.Infrastructure.Resilience;
using OrderService.Api.Infrastructure.ServiceBus;
using OrderService.Api.Services;
using Serilog;
using Serilog.Events;
using StackExchange.Redis;
using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Service", "OrderService")
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{TraceId}] {Service} - {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: "logs/orderservice-.log",
        rollingInterval: RollingInterval.Day,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{TraceId}] {Service} - {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

builder.Host.UseSerilog();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "OrderService API", Version = "v1" });
});

builder.Services.AddSingleton<ActivitySource>(new ActivitySource("OrderService"));

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("OrderService"))
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("OrderService")
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddConsoleExporter();
    });

var cosmosDbConnectionString = builder.Configuration["CosmosDb:ConnectionString"] 
    ?? throw new InvalidOperationException("CosmosDb:ConnectionString is required");
builder.Services.AddSingleton<CosmosClient>(new CosmosClient(cosmosDbConnectionString));

var redisConnectionString = builder.Configuration["Redis:ConnectionString"] 
    ?? throw new InvalidOperationException("Redis:ConnectionString is required");
builder.Services.AddSingleton<IConnectionMultiplexer>(ConnectionMultiplexer.Connect(redisConnectionString));
builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = redisConnectionString;
    options.InstanceName = "OrderService:";
});

var serviceBusConnectionString = builder.Configuration["ServiceBus:ConnectionString"] 
    ?? throw new InvalidOperationException("ServiceBus:ConnectionString is required");
builder.Services.AddSingleton<ServiceBusClient>(new ServiceBusClient(serviceBusConnectionString));

builder.Services.AddSingleton<IPollyPolicies, PollyPolicies>();
builder.Services.AddScoped<IOrderCosmosDbContext, OrderCosmosDbContext>();
builder.Services.AddScoped<IRedisCacheService, RedisCacheService>();
builder.Services.AddSingleton<IServiceBusPublisher, ServiceBusPublisher>();
builder.Services.AddScoped<ISagaOrchestrator, SagaOrchestrator>();
builder.Services.AddScoped<IOrderService, OrderServiceImpl>();

builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy())
    .AddRedis(redisConnectionString, name: "redis")
    .AddCosmosDb(cosmosDbConnectionString, name: "cosmosdb");

builder.Services.AddControllers();
builder.Services.AddHttpClient();

var app = builder.Build();

app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
        diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
        diagnosticContext.Set("TraceId", Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier);
    };
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();
app.MapHealthChecks("/health");

app.MapGet("/ready", () => Results.Ok(new { Status = "Ready", Timestamp = DateTime.UtcNow }));

Log.Information("OrderService starting on port 8080");

app.Run("http://0.0.0.0:8080");