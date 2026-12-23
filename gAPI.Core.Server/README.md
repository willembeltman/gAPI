<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.Core.Server

Server-side infrastructure, services, authentication, storage, WebSocket, SSE, and Fabric components used by the gAPI ecosystem.

`gAPI.Core.Server` provides the server-side building blocks required to run gAPI applications. It builds on `gAPI.Core` and contains the runtime infrastructure that is specific to ASP.NET Core and server-side execution.

## 🔧 What’s inside

### Authentication

Server-side authentication and session infrastructure, including:

- Authentication middleware and handlers
- Account services
- Authentication state management
- User and token management
- Authentication security
- Authentication headers
- Database-backed and no-database authentication
- Authentication state mapping


#### AutoAuth lookup caching

AutoAuth reuses the database IDs connecting a user, IP, session, token and route for five minutes in a bounded, per-server cache. Every request is still recorded individually; the analytics schema and request counts are unchanged. Cache misses for the same key are serialized. User records and IP lockout information are always read from the database, and custom authorization checks and state mapping still execute normally.

Token lookup caching is optional: set `AuthenticationTokenCacheSeconds` (0 by default, maximum 30) in server configuration or pass `authenticationTokenCacheSeconds` to `AddAutoAuthServer`. When enabled, a token deleted directly in the database may remain usable for at most the configured interval on each server. Token expiration and rotation thresholds are still checked, invalid credentials are not cached, and user lockout remains live. Leave it at zero if token revocation must be immediate across servers.

### Fabric

Server-side components for communication between gAPI hosts and clients.

This includes:

- Fabric client communication
- Message conversion
- Client-to-host and host-to-client messaging
- Server-side request routing infrastructure

### Wss

WebSocket server infrastructure used by generated gAPI services and hubs.

This includes:

- Server WebSocket connections
- Connection senders
- Service subscriptions
- Server-side streaming communication

### Sse

Server-Sent Events infrastructure for maintaining server-side service subscriptions and communication.

### Storage

A common server-side storage abstraction with multiple implementations.

Supported implementations include:

- Mock / in-memory storage
- Azure Blob Storage
- gAPI StorageServer

The storage layer provides a common interface for storing, reading, updating, deleting, and streaming files without coupling applications to a specific storage provider.

### Entity Framework

Server-side persistence and authentication infrastructure based on Entity Framework Core.

This includes the authentication database model and entities used for:

- Users
- Sessions
- Tokens
- IP addresses
- Routes
- Authentication relationships

### Collections & caching

Server-side collections and caches used to manage:

- Server connections
- Service subscriptions
- Sessions
- Streaming state

### Configuration & extensions

Server configuration types and ASP.NET Core integration extensions for configuring and registering gAPI server functionality.

## 🧠 Purpose

`gAPI.Core.Server` is the server-side foundation of the gAPI ecosystem.

It contains functionality that requires ASP.NET Core, Entity Framework Core, server-side networking, or server-side infrastructure and therefore does not belong in the platform-independent `gAPI.Core` package.

The architecture is split into two layers:

- `gAPI.Core` provides shared contracts, attributes, DTOs, identifiers, serializers, and common helpers
- `gAPI.Core.Server` provides the server-side runtime and infrastructure built on top of those shared contracts

This separation keeps the common gAPI contracts lightweight while allowing server applications to opt into the infrastructure they require.

## 📦 Part of the gAPI ecosystem

`gAPI.Core.Server` is used by the server-side components of gAPI, including generated APIs, hubs, WebSocket communication, authentication, storage, and server-side service infrastructure.

It depends on `gAPI.Core` for the shared contracts and types used throughout the ecosystem.

## 🚀 Status

`gAPI.Core.Server` is part of the ongoing development of the gAPI framework.

The API and internal contracts may still change while the framework is under active development.

— Willem-Jan Beltman
## Realtime backplanes (AutoWSS and AutoAPI SSE)

Without a backplane connection string, local mode requires no broker. Fabric is the default backplane provider when a connection is configured. The existing `ConnectionStrings:FabricConnection` continues to use a Fabric server. For other backplanes, reference the appropriate provider project/package:

- `gAPI.Core.Backplane.Redis`
- `gAPI.Core.Backplane.RabbitMQ`
- `gAPI.Core.Backplane.AzureServiceBus`

Keep the normal `AddAutoWssServer(builder.Configuration)` or `AddAutoApiServer(builder.Configuration)` call. For example, with the Redis provider referenced:

```json
{
  "ConnectionStrings": {
    "BackplaneConnection": "Provider=Redis;Cluster=MyApplication-Development;localhost:6379"
  }
}
```

The provider names are `Fabric`, `Redis`, `RabbitMQ`, and `AzureServiceBus`. Fabric is the default when no provider is specified. Put the optional Provider and Cluster prefixes before the native connection string; alternatively set BackplaneProvider and BackplaneClusterName in configuration. For Fabric, use its Server/Port connection string; do not configure both legacy FabricConnection and BackplaneConnection. As an alternative to configuration-based registration, the provider has an AddRedisBackplane, AddRabbitMQBackplane or AddAzureServiceBusBackplane extension. Do not mix explicit and generated registration.

Every API instance in the same application uses the same cluster name and a private, authenticated broker; isolate different applications using namespaces and broker permissions, and keep credentials in secrets. WSS/SSE endpoint clients require no broker or extra package. The broker-backed implementations do not require a separate Fabric process. Existing AutoBus selection and ServiceBusConnection are independent.

Realtime traffic is transient, without durable replay: a lost connection may lose in-flight messages, which are failed or timed out rather than re-executed. Each API publishes its active subscriptions and a membership lease. New peers synchronize the subscription index. Calls route to matching members, including local ones, and the originating server collects the responses; streaming payloads are fragmented below the Azure Standard message limit. The short-lived authentication handshake stays with the backend that created it; other nodes can claim it once. Hosts must share the application's normal authentication/database setup. This does not replicate Fabric's diagnostics dashboard or implement cross-broker federation.

For integration coverage, use the separate AutoAPI and AutoWSS test projects under Tests, starting distinct server and client processes and actual brokers.

### Independent AutoBus provider selection

Fabric AutoBus support is also built into `gAPI.Core.Server`; the former `gAPI.Core.ServiceBus.Fabric` project is no longer needed. External AutoBus providers are available in the separate `gAPI.Core.ServiceBus.RabbitMQ`, `gAPI.Core.ServiceBus.AzureServiceBus`, and `gAPI.Core.ServiceBus.Redis` projects. The usual `AddAutoBus(builder.Configuration)` call chooses the referenced provider from `ConnectionStrings:ServiceBusConnection`, independently of the realtime backplane.

For example, the same server can use Redis for WSS/SSE callbacks and Fabric for AutoBus:

```json
{
  "ConnectionStrings": {
    "BackplaneConnection": "Provider=Redis;Cluster=MyApplication;localhost:6379",
    "ServiceBusConnection": "Provider=Fabric;Server=localhost;Port=30696;"
  }
}
```

Only reference external providers you intend to use. Fabric is available without an extra provider reference; existing Fabric connection strings still work. Legacy RabbitMQ and Azure Service Bus connection strings with the corresponding provider referenced are recognized for compatibility. Redis AutoBus persistence uses Redis Streams only with a verified durable broker configuration; unsupported settings fail explicitly. See the Redis provider README.
