# Microservice Architecture Specification

## Project Overview

**Project Name:** MicroserviceDotnet10Azure  
**Project Type:** Distributed Microservices Architecture with .NET 10 and C#  
**Core Functionality:** Two independently deployable microservices (OrderService and InventoryService) communicating via Azure Service Bus, with comprehensive resilience patterns, caching, and cloud-native observability.  
**Target Users:** Enterprise developers building cloud-native, resilient microservices on Azure

---

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                           Kubernetes Cluster                                 │
│  ┌─────────────────────┐         ┌─────────────────────┐                   │
│  │   OrderService      │         │   InventoryService  │                   │
│  │   (Deployment)      │         │   (Deployment)      │                   │
│  │   - Saga Pattern    │         │   - Bulkhead Pattern │                   │
│  │   - Order Commands  │         │   - Inventory Mgmt   │                   │
│  └─────────┬───────────┘         └──────────┬──────────┘                   │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────────────────────────────────────────────────┐         │
│  │                    Azure Service Bus                             │         │
│  │  - Topic: orders/order-created                                   │         │
│  │  - Topic: inventory/inventory-reserved                           │         │
│  │  - Queue: order-processing                                       │         │
│  └─────────────────────────────────────────────────────────────────┘         │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────┐         ┌─────────────────────┐                   │
│  │   Redis Cache       │         │   Redis Cache       │                   │
│  │   (Distributed)     │         │   (Distributed)     │                   │
│  └─────────────────────┘         └─────────────────────┘                   │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────────────────────────────────────────────────┐         │
│  │                      Azure Cosmos DB                             │         │
│  │  - Container: Orders                                            │         │
│  │  - Container: Inventory                                         │         │
│  │  - Container: SagaState                                         │         │
│  └─────────────────────────────────────────────────────────────────┘         │
└─────────────────────────────────────────────────────────────────────────────┘
```

---

## Functionality Specification

### 1. OrderService Microservice

**Port:** 8080  
**Base Path:** `/api/orders`

#### Endpoints:
- `POST /api/orders` - Create a new order (initiates Saga)
- `GET /api/orders/{id}` - Get order by ID
- `GET /api/orders` - List all orders with pagination
- `PUT /api/orders/{id}/cancel` - Cancel an order

#### Features:
- **Saga Pattern Implementation:**
  - Orchestration-based saga with compensating transactions
  - Steps: CreateOrder → ReserveInventory → ConfirmOrder
  - Compensation: CancelReservation → RollbackOrder
  - State persistence in Cosmos DB (SagaState container)
  
- **Concurrency Handling:**
  - Optimistic concurrency with ETag support in Cosmos DB
  - SemaphoreSlim for in-memory request throttling
  - ConcurrentDictionary for thread-safe state management
  
- **Failure Handling:**
  - Polly retry policies with exponential backoff
  - Circuit breaker pattern (5 failures = open circuit)
  - Bulkhead isolation (max 10 concurrent calls)
  - Timeout policies (30 seconds max)

- **Caching:**
  - Redis distributed caching for order lookups
  - Cache-aside pattern with 5-minute TTL
  - Cache invalidation on updates

#### Data Model:
```csharp
public class Order
{
    public string Id { get; set; }
    public string CustomerId { get; set; }
    public List<OrderItem> Items { get; set; }
    public OrderStatus Status { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string ETag { get; set; }
}

public class SagaState
{
    public string Id { get; set; }
    public string OrderId { get; set; }
    public SagaStatus Status { get; set; }
    public int CurrentStep { get; set; }
    public List<SagaStep> CompletedSteps { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
```

---

### 2. InventoryService Microservice

**Port:** 8081  
**Base Path:** `/api/inventory`

#### Endpoints:
- `POST /api/inventory/reserve` - Reserve inventory
- `POST /api/inventory/release` - Release reserved inventory
- `GET /api/inventory/{productId}` - Get inventory by product ID
- `GET /api/inventory` - List all inventory with pagination
- `PUT /api/inventory/{productId}/adjust` - Adjust inventory quantity

#### Features:
- **Bulkhead Pattern Implementation:**
  - Separate thread pool for each operation type
  - ReserveOperations: Max 5 concurrent
  - ReleaseOperations: Max 10 concurrent
  - QueryOperations: Max 20 concurrent
  
- **Concurrency Handling:**
  - Semaphore-based concurrency limiting
  - ReaderWriterLockSlim for high-performance reads
  - Interlocked operations for atomic counters
  
- **Failure Handling:**
  - Polly bulkhead isolation policies
  - Retry with jitter for transient failures
  - Timeout policies per operation type
  
- **Caching:**
  - Redis caching with product-level TTL
  - Cache stampede prevention with locking

#### Data Model:
```csharp
public class Inventory
{
    public string Id { get; set; }
    public string ProductId { get; set; }
    public string ProductName { get; set; }
    public int AvailableQuantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int TotalQuantity { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string ETag { get; set; }
}
```

---

### 3. Azure Service Bus Communication

#### Topics and Queues:
- **Topic:** `orders/order-events` - Order lifecycle events
- **Topic:** `inventory/inventory-events` - Inventory events
- **Queue:** `order-processing` - Dead-letter queue for failed messages

#### Message Schemas:
```csharp
public class OrderCreatedMessage
{
    public string OrderId { get; set; }
    public string CustomerId { get; set; }
    public List<OrderItemMessage> Items { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTime Timestamp { get; set; }
    public string CorrelationId { get; set; }
}

public class InventoryReservedMessage
{
    public string OrderId { get; set; }
    public string ReservationId { get; set; }
    public bool Success { get; set; }
    public string Reason { get; set; }
    public DateTime Timestamp { get; set; }
}

public class InventoryReleasedMessage
{
    public string OrderId { get; set; }
    public string ReservationId { get; set; }
    public DateTime Timestamp { get; set; }
}
```

---

### 4. Resilience & Fault Tolerance

#### Polly Policies:
```csharp
// Retry Policy - Exponential backoff
RetryPolicy: 3 retries, 2s base delay, exponential backoff

// Circuit Breaker
CircuitBreaker: 5 failures threshold, 30s break duration

// Bulkhead Isolation
Bulkhead: Max 10 parallel actions

// Timeout
Timeout: 30 seconds per operation

// Fallback
Fallback: Return cached data or default response
```

#### Health Checks:
- Azure Service Bus connectivity
- Redis cache availability
- Cosmos DB connection
- Custom business health indicators

---

### 5. Observability

#### Logging (Serilog):
- Structured logging with correlation IDs
- Log levels: Verbose, Debug, Information, Warning, Error, Fatal
- Sinks: Console, File, Application Insights

#### Metrics (OpenTelemetry):
- Request duration histograms
- Request count by endpoint
- Active saga count
- Cache hit/miss ratio
- Service bus message throughput

#### Distributed Tracing:
- W3C Trace Context propagation
- Activity spans for each operation
- Correlation between services

---

### 6. Data Storage

#### Azure Cosmos DB:
- **Database:** `MicroserviceDb`
- **Containers:**
  - `Orders` - Partition key: CustomerId
  - `Inventory` - Partition key: ProductId
  - `SagaState` - Partition key: OrderId

#### Consistency:
- Eventually consistent reads for queries
- Strong consistency for saga state updates
- Optimistic concurrency with ETag

---

## Technical Stack

| Component | Technology | Version |
|-----------|------------|---------|
| Runtime | .NET | 10.0 |
| Language | C# | 13.0 |
| Web Framework | ASP.NET Core Minimal API | 10.0 |
| Service Bus | Azure.Messaging.ServiceBus | 7.x |
| Cache | StackExchange.Redis | 2.x |
| Database | Microsoft.Azure.Cosmos | 3.x |
| Resilience | Polly | 8.x |
| Logging | Serilog | 4.x |
| Metrics | OpenTelemetry | 1.x |
| Container | Docker | Latest |
| Orchestration | Kubernetes | 1.28+ |

---

## Project Structure

```
/workspace/project/microservice-dotnet10-azure/
├── src/
│   ├── OrderService/
│   │   ├── OrderService.Api/
│   │   │   ├── Controllers/
│   │   │   │   └── OrdersController.cs
│   │   │   ├── Models/
│   │   │   │   ├── Order.cs
│   │   │   │   ├── OrderItem.cs
│   │   │   │   └── SagaState.cs
│   │   │   ├── Messages/
│   │   │   │   └── OrderMessages.cs
│   │   │   ├── Services/
│   │   │   │   ├── IOrderService.cs
│   │   │   │   ├── OrderService.cs
│   │   │   │   ├── ISagaOrchestrator.cs
│   │   │   │   └── SagaOrchestrator.cs
│   │   │   ├── Infrastructure/
│   │   │   │   ├── CosmosDb/
│   │   │   │   │   └── OrderCosmosDbContext.cs
│   │   │   │   ├── ServiceBus/
│   │   │   │   │   └── ServiceBusPublisher.cs
│   │   │   │   ├── Caching/
│   │   │   │   │   └── RedisCacheService.cs
│   │   │   │   └── Resilience/
│   │   │   │       └── PollyPolicies.cs
│   │   │   ├── Program.cs
│   │   │   └── OrderService.Api.csproj
│   │   └── OrderService.sln
│   │
│   └── InventoryService/
│       ├── InventoryService.Api/
│       │   ├── Controllers/
│       │   │   └── InventoryController.cs
│       │   ├── Models/
│       │   │   │   └── Inventory.cs
│       │   ├── Messages/
│       │   │   └── InventoryMessages.cs
│       │   ├── Services/
│       │   │   ├── IInventoryService.cs
│       │   │   ├── InventoryService.cs
│       │   │   └── BulkheadService.cs
│       │   ├── Infrastructure/
│       │   │   ├── CosmosDb/
│       │   │   │   └── InventoryCosmosDbContext.cs
│       │   │   ├── ServiceBus/
│       │   │   │   └── ServiceBusConsumer.cs
│       │   │   ├── Caching/
│       │   │   │   └── RedisCacheService.cs
│       │   │   └── Resilience/
│       │   │       └── PollyPolicies.cs
│       │   ├── Program.cs
│       │   └── InventoryService.Api.csproj
│       └── InventoryService.sln
│
├── deployment/
│   ├── docker/
│   │   ├── OrderService/
│   │   │   └── Dockerfile
│   │   └── InventoryService/
│   │       └── Dockerfile
│   └── kubernetes/
│       ├── order-service/
│       │   ├── deployment.yaml
│       │   ├── service.yaml
│       │   └── configmap.yaml
│       └── inventory-service/
│           ├── deployment.yaml
│           ├── service.yaml
│           └── configmap.yaml
│
├── tests/
│   ├── OrderService.Tests/
│   │   ├── OrderServiceTests.cs
│   │   ├── SagaOrchestratorTests.cs
│   │   └── OrderService.Tests.csproj
│   └── InventoryService.Tests/
│       ├── InventoryServiceTests.cs
│       ├── BulkheadServiceTests.cs
│       └── InventoryService.Tests.csproj
│
├── SPEC.md
├── README.md
└── microservices-dotnet10-azure.sln
```

---

## Acceptance Criteria

### Functional Requirements:
- [ ] OrderService creates orders and initiates saga orchestration
- [ ] Saga pattern correctly handles order creation with compensation
- [ ] InventoryService processes inventory reservations with bulkhead isolation
- [ ] Services communicate via Azure Service Bus topics
- [ ] Redis caching reduces database load and improves latency
- [ ] Circuit breaker prevents cascading failures
- [ ] Bulkhead isolation limits resource consumption per operation type

### Non-Functional Requirements:
- [ ] Thread-safe operations with proper concurrency handling
- [ ] Structured logging with correlation IDs across all operations
- [ ] Health check endpoints report service status
- [ ] Docker containers build and run successfully
- [ ] Kubernetes manifests deploy services correctly
- [ ] All operations complete within 30-second timeout

### Testing:
- [ ] Unit tests cover core business logic
- [ ] Saga orchestrator tests verify state transitions
- [ ] Bulkhead tests verify concurrency limits

---

## Configuration

### Environment Variables:
```bash
# Cosmos DB
COSMOS_DB_CONNECTION_STRING=<connection-string>
COSMOS_DB_DATABASE=MicroserviceDb

# Redis
REDIS_CONNECTION_STRING=<connection-string>

# Azure Service Bus
SERVICE_BUS_CONNECTION_STRING=<connection-string>

# Application
ASPNETCORE_ENVIRONMENT=Development
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317
```

---

## Deployment

### Docker Build:
```bash
# OrderService
docker build -t orderservice:1.0 -f deployment/docker/OrderService/Dockerfile .
docker run -p 8080:8080 orderservice:1.0

# InventoryService
docker build -t inventoryservice:1.0 -f deployment/docker/InventoryService/Dockerfile .
docker run -p 8081:8081 inventoryservice:1.0
```

### Kubernetes Deploy:
```bash
kubectl apply -f deployment/kubernetes/order-service/
kubectl apply -f deployment/kubernetes/inventory-service/
```

---

## Version History

| Version | Date | Author | Description |
|---------|------|--------|-------------|
| 1.0 | 2026-01-26 | OpenHands | Initial architecture specification |