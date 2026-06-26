using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Cosmos;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using InventoryService.Api.Infrastructure.Caching;
using InventoryService.Api.Infrastructure.CosmosDb;
using InventoryService.Api.Infrastructure.Resilience;
using InventoryService.Api.Infrastructure.ServiceBus;
using InventoryService.Api.Services;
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
    .Enrich.WithProperty("Service", "InventoryService")
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{TraceId}] {Service} - {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: "logs/inventoryservice-.log",
        rollingInterval: RollingInterval.Day,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{TraceId}] {Service} - {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

builder.Host.UseSerilog();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "InventoryService API", Version = "v1" });
});

builder.Services.AddSingleton<ActivitySource>(new ActivitySource("InventoryService"));

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("InventoryService"))
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("InventoryService")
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
    options.InstanceName = "InventoryService:";
});

var serviceBusConnectionString = builder.Configuration["ServiceBus:ConnectionString"] 
    ?? throw new InvalidOperationException("ServiceBus:ConnectionString is required");
builder.Services.AddSingleton<ServiceBusClient>(new ServiceBusClient(serviceBusConnectionString));

builder.Services.AddSingleton<IPollyPolicies, PollyPolicies>();
builder.Services.AddSingleton<IBulkheadService, BulkheadService>();
builder.Services.AddScoped<IInventoryCosmosDbContext, InventoryCosmosDbContext>();
builder.Services.AddScoped<IRedisCacheService, RedisCacheService>();
builder.Services.AddScoped<IInventoryService, InventoryServiceImpl>();

builder.Services.AddSingleton<IServiceBusPublisher, ServiceBusPublisher>();
builder.Services.AddHostedService<ServiceBusConsumerHostedService>();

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

Log.Information("InventoryService starting on port 8081");

app.Run("http://0.0.0.0:8081");

public class ServiceBusConsumerHostedService : BackgroundService
{
    private readonly IServiceBusConsumer _consumer;
    private readonly ILogger<ServiceBusConsumerHostedService> _logger;

    public ServiceBusConsumerHostedService(
        IServiceBusConsumer consumer,
        ILogger<ServiceBusConsumerHostedService> logger)
    {
        _consumer = consumer;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Service Bus Consumer Hosted Service is starting");
        
        try
        {
            await _consumer.StartProcessingAsync(stoppingToken);
            _logger.LogInformation("Service Bus Consumer started successfully");
            
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Service Bus Consumer Hosted Service is stopping");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in Service Bus Consumer Hosted Service");
            throw;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Service Bus Consumer Hosted Service is stopping");
        await _consumer.StopProcessingAsync();
        await base.StopAsync(cancellationToken);
    }
}