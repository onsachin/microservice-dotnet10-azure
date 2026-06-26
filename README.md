# Microservices with .NET 10 and Azure

A comprehensive microservices architecture demonstrating enterprise-grade patterns including Saga orchestration, Bulkhead isolation, distributed caching, and cloud-native deployment.

## Architecture

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                           Kubernetes Cluster                                 │
│  ┌─────────────────────┐         ┌─────────────────────┐                   │
│  │   OrderService      │         │   InventoryService  │                   │
│  │   (Port 8080)       │         │   (Port 8081)       │                   │
│  │   - Saga Pattern    │         │   - Bulkhead Pattern │                   │
│  │   - Order Commands  │         │   - Inventory Mgmt   │                   │
│  └─────────┬───────────┘         └──────────┬──────────┘                   │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────────────────────────────────────────────────┐         │
│  │                    Azure Service Bus                             │         │
│  │  - Topics: orders/order-events, inventory/inventory-events      │         │
│  └─────────────────────────────────────────────────────────────────┘         │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────┐         ┌─────────────────────┐                   │
│  │   Redis Cache       │         │   Redis Cache       │                   │
│  └─────────────────────┘         └─────────────────────┘                   │
│            │                                 │                               │
│            ▼                                 ▼                               │
│  ┌─────────────────────────────────────────────────────────────────┐         │
│  │                      Azure Cosmos DB                              │         │
│  │  - Orders, Inventory, SagaState containers                       │         │
│  └─────────────────────────────────────────────────────────────────┘         │
└─────────────────────────────────────────────────────────────────────────────┘
```

## Features

### OrderService (Port 8080)

- **Saga Pattern**: Orchestration-based saga with compensating transactions
- **Endpoints**:
  - `POST /api/orders` - Create a new order (initiates Saga)
  - `GET /api/orders/{id}` - Get order by ID
  - `GET /api/orders` - List all orders with pagination
  - `PUT /api/orders/{id}/cancel` - Cancel an order

### InventoryService (Port 8081)

- **Bulkhead Pattern**: Separate thread pools for different operation types
  - ReserveOperations: Max 5 concurrent
  - ReleaseOperations: Max 10 concurrent
  - QueryOperations: Max 20 concurrent

- **Endpoints**:
  - `POST /api/inventory` - Create inventory
  - `POST /api/inventory/reserve` - Reserve inventory
  - `POST /api/inventory/release` - Release reserved inventory
  - `GET /api/inventory/{productId}` - Get inventory by product ID
  - `GET /api/inventory` - List all inventory
  - `PUT /api/inventory/{productId}/adjust` - Adjust inventory quantity
  - `GET /api/inventory/bulkhead-status` - Get current bulkhead status

## Resilience Patterns

### Polly Integration
- **Retry Policy**: 3 retries with exponential backoff
- **Circuit Breaker**: 5 failures threshold, 30s break duration
- **Bulkhead Isolation**: Max 10 parallel actions
- **Timeout**: 30 seconds per operation

### Health Checks
- Redis connectivity
- Cosmos DB connection
- Azure Service Bus connectivity

## Observability

### Logging (Serilog)
- Structured logging with correlation IDs
- Console and file sinks
- Request/response logging middleware

### Distributed Tracing (OpenTelemetry)
- W3C Trace Context propagation
- Activity spans for each operation
- Console exporter for development

## Project Structure

```
/workspace/project/microservice-dotnet10-azure/
├── src/
│   ├── OrderService/
│   │   └── OrderService.Api/
│   │       ├── Controllers/
│   │       ├── Models/
│   │       ├── Messages/
│   │       ├── Services/
│   │       ├── Infrastructure/
│   │       └── Program.cs
│   └── InventoryService/
│       └── InventoryService.Api/
│           ├── Controllers/
│           ├── Models/
│           ├── Messages/
│           ├── Services/
│           ├── Infrastructure/
│           └── Program.cs
├── deployment/
│   ├── docker/
│   │   ├── OrderService/Dockerfile
│   │   └── InventoryService/Dockerfile
│   └── kubernetes/
│       ├── namespace.yaml
│       ├── secrets.yaml
│       ├── order-service/
│       └── inventory-service/
├── tests/
│   ├── OrderService.Tests/
│   └── InventoryService.Tests/
├── SPEC.md
├── README.md
└── microservices-dotnet10-azure.sln
```

## Prerequisites

- .NET 10.0 SDK
- Docker (for containerization)
- Kubernetes cluster (for deployment)
- Azure Cosmos DB account
- Azure Redis Cache
- Azure Service Bus namespace

## Configuration

### Environment Variables

```bash
# Cosmos DB
CosmosDb__ConnectionString=<connection-string>
CosmosDb__Database=MicroserviceDb

# Redis
Redis__ConnectionString=<connection-string>

# Azure Service Bus
ServiceBus__ConnectionString=<connection-string>
ServiceBus__OrderTopic=orders/order-events
ServiceBus__InventoryTopic=inventory/inventory-events

# Application
ASPNETCORE_ENVIRONMENT=Production
```

## Running Locally

### Build the Solution

```bash
cd /workspace/project/microservice-dotnet10-azure
dotnet restore
dotnet build
```

### Run OrderService

```bash
cd src/OrderService/OrderService.Api
dotnet run
```

### Run InventoryService

```bash
cd src/InventoryService/InventoryService.Api
dotnet run
```

### Run Tests

```bash
dotnet test
```

## Docker Deployment

### Build Images

```bash
# OrderService
docker build -t orderservice:1.0 -f deployment/docker/OrderService/Dockerfile .

# InventoryService
docker build -t inventoryservice:1.0 -f deployment/docker/InventoryService/Dockerfile .
```

### Run Containers

```bash
# OrderService
docker run -p 8080:8080 \
  -e CosmosDb__ConnectionString="<connection-string>" \
  -e Redis__ConnectionString="<connection-string>" \
  -e ServiceBus__ConnectionString="<connection-string>" \
  orderservice:1.0

# InventoryService
docker run -p 8081:8081 \
  -e CosmosDb__ConnectionString="<connection-string>" \
  -e Redis__ConnectionString="<connection-string>" \
  -e ServiceBus__ConnectionString="<connection-string>" \
  inventoryservice:1.0
```

## Kubernetes Deployment

### Create Namespace

```bash
kubectl apply -f deployment/kubernetes/namespace.yaml
```

### Apply Secrets

```bash
# Edit secrets.yaml with your Azure credentials
kubectl apply -f deployment/kubernetes/secrets.yaml
```

### Deploy Services

```bash
# OrderService
kubectl apply -f deployment/kubernetes/order-service/

# InventoryService
kubectl apply -f deployment/kubernetes/inventory-service/
```

### Verify Deployment

```bash
kubectl get pods -n microservices
kubectl get services -n microservices
```

## API Examples

### Create an Order

```bash
curl -X POST http://localhost:8080/api/orders \
  -H "Content-Type: application/json" \
  -d '{
    "customerId": "customer-123",
    "items": [
      {
        "productId": "product-1",
        "productName": "Laptop",
        "quantity": 1,
        "unitPrice": 999.99
      }
    ]
  }'
```

### Reserve Inventory

```bash
curl -X POST http://localhost:8081/api/inventory/reserve \
  -H "Content-Type: application/json" \
  -d '{
    "orderId": "order-123",
    "productId": "product-1",
    "quantity": 5
  }'
```

### Check Bulkhead Status

```bash
curl http://localhost:8081/api/inventory/bulkhead-status
```

### Health Check

```bash
curl http://localhost:8080/health
curl http://localhost:8081/health
```

## Development

### Running with Hot Reload

```bash
dotnet watch run --project src/OrderService/OrderService.Api
dotnet watch run --project src/InventoryService/InventoryService.Api
```

### Adding a New Dependency

```bash
dotnet add <project>/<project>.csproj package <package-name>
```

## License

MIT License
