<img src="gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI

> Experimental full-stack .NET ecosystem focused on strongly typed APIs, source generation, code generation, automatic UI generation, and real-time communication.

gAPI is a collection of .NET libraries, Roslyn source generators, backend/frontend code generators, and infrastructure tools designed to drastically reduce repetitive application plumbing while keeping full control over the generated and runtime layers.

The project is heavily focused on:

* Strongly typed contracts
* Automatic API generation
* Real-time communication
* Generated CRUD flows
* Generated UI components/pages
* Minimal manual glue code
* Keeping full control when needed

The ecosystem is currently used in working projects and is available as a set of public NuGet packages.

---

# Status

⚠️ **Important:** gAPI is currently in **beta** and is **not production-ready**.

The packages are publicly available on NuGet and have been tested as actual package dependencies in existing applications.

The APIs and generated code may still change, including breaking changes.

The project is primarily focused on experimentation, architecture exploration, and building a cohesive .NET developer ecosystem.

---

# Philosophy

A major design goal of gAPI is:

> Generate as much repetitive infrastructure as possible, while still allowing developers to fully take over any layer manually.

Most parts of the ecosystem are intentionally designed as **drop-in systems**:

* You can use the generated/default implementations
* Or replace them with your own implementations
* You can keep generated source code and modify it manually
* You can use only the parts of the ecosystem that are useful to your application

gAPI tries to avoid trapping developers in a rigid framework.

---

# Ecosystem Overview

## gAPI.Core

The shared core library used throughout the ecosystem.

Contains common:

* Attributes
* Delegates
* Interfaces
* DDD-style key/id classes
* Helpers and utilities
* Communication abstractions
* Serialization-related infrastructure

---

## gAPI.Core.Server

The server-side core package.

Provides shared server-side infrastructure used by the gAPI server components, including:

* Base data contexts
* Middleware
* Mapping helpers
* Account services
* Communication helpers
* Server-side infrastructure abstractions

---

## gAPI.Core.Client

The client-side core package.

Provides shared client-side infrastructure, including:

* Item/list datasource helpers
* Standard client views
* Authentication helpers
* `AuthenticatedHttpClient`
* HTTP client handlers
* Client-side communication infrastructure

---

# Roslyn Source Generators

One of the core ideas behind gAPI is using Roslyn Source Generators to eliminate repetitive application plumbing.

The application developer defines strongly typed interfaces and models, while gAPI generates the infrastructure required to connect those contracts to the application.

---

## gAPI.AutoApi.Server

Generates server-side REST and SSE infrastructure for interfaces marked with:

* `GenerateApi`
* `GenerateMinimalApi`
* `GenerateHub`

The generated server infrastructure provides:

* Automatic endpoint generation
* Automatic routing
* Service implementation wiring
* Strongly typed API contracts
* Authentication integration
* Server-to-client communication through SSE

AutoApi uses the normal .NET JSON serialization infrastructure for API payloads.

---

## gAPI.AutoApi.Client

Generates strongly typed client-side REST and SSE proxies.

The communication model is:

* `GenerateApi` → client to server
* `GenerateHub` → server to client

AutoApi uses:

* REST/JSON for client-to-server communication
* SSE/JSON for server-to-client communication

The generated clients expose the API contracts directly to the application, removing the need to manually maintain HTTP request/response plumbing.

AutoApi is intended for conventional HTTP-based applications where REST and SSE are appropriate.

---

## gAPI.AutoWss.Server

Provides the server-side WebSocket infrastructure for strongly typed full-duplex communication.

AutoWss uses the same contract-oriented programming model as AutoApi:

* `GenerateApi` → client to server
* `GenerateHub` → server to client

Because WebSockets are full-duplex, both communication directions can use the same persistent connection.

The server package handles the generated WebSocket API infrastructure, connection management, authentication integration, and communication with generated client Hubs.

---

## gAPI.AutoWss.Client

Provides the client-side WebSocket implementation.

Generated clients can communicate with the server through a persistent WebSocket connection without manually implementing:

* Message routing
* Serialization
* Request/response correlation
* Hub dispatching
* Connection-level communication plumbing

Client-side Hub implementations can register through:

* `IClientConnection`

AutoWss also supports asynchronous streaming using `IAsyncEnumerable<T>` for both requests and responses, including cancellation and backpressure.

---

## gAPI.AutoBus

Generates strongly typed service-to-service communication from interfaces marked with `[GenerateBus]`. Implement the contract in a hosted service using `IHostedBusService`, and use the generated `IBusContext` and typed clients to call it from another application.

* Fire-and-forget (`void`), awaited `Task`, request/reply (`Task<T>`), and bidirectional asynchronous streams
* `ToAny`, `ToAll` (fire-and-forget), and targeted connections/subscriptions
* Cancellation and timeouts, including per-call overrides
* Binary streams, chunked binary items and form-file arguments
* Optional durable, broker-confirmed delivery for non-streaming `ToAny` methods returning `Task`

Fabric, RabbitMQ, Azure Service Bus and Redis are available as AutoBus transport providers. The generated API contracts and normal registration remain the same for every provider.

```csharp
[GenerateBus]
public interface IJobBus
{
    [IsPersistent]
    Task Submit(string jobId, CancellationToken ct);
}
```

With a persistent call, awaiting the task confirms that the broker has accepted the message durably, not that the service has executed it. The receiver acknowledges successful processing; a failed delivery can be retried, so handlers must tolerate duplicates. An ordinary transient `Task` instead waits for execution. The generator rejects invalid persistent method signatures, and unsupported routes or persistence configurations fail explicitly.

See the [AutoBus documentation](gAPI.AutoBus/README.md) and [independent AutoBus integration tests](Tests/AutoBus/README.md).

---



## gAPI.AutoSerializer

Automatically generates serializers for classes marked with the `GenerateSerializer` attribute.

Can generate:

* Binary serializers
* Span serializers
* Multipart form-data serializers
* Comparers
* Copy/create methods

Supported serialization targets include:

* `BinaryReader` / `BinaryWriter`
* `Span<byte>`
* HTTP multipart content

AutoSerializer is used internally by parts of the gAPI ecosystem where generated high-performance serialization is beneficial.

---

# Authentication

## gAPI.AutoAuth.Client

Provides client-side authentication and session support for gAPI applications.

It integrates with the generated communication clients and provides the client-side authentication infrastructure required by gAPI applications.

---

## gAPI.AutoAuth.Server

Provides server-side authentication and session infrastructure.

Authentication is intentionally kept separate from normal API payload serialization and communication contracts.

AutoApi integrates with the normal ASP.NET Core HTTP authentication model, while AutoWss can associate WebSocket connections with authenticated application sessions.

---

# Automatic UI Generation

## gAPI.AutoComponent

Automatically generates reusable UI components for CRUD-style APIs.

When CRUD methods are marked with special attributes:

* `IsCreate`
* `IsRead`
* `IsUpdate`
* `IsDelete`
* `IsList`

the generator can create components such as:

* Details
* Dropdowns
* Forms
* Editable grids
* Lists
* Selectors
* Tables

The generated components are intended to remove repetitive UI plumbing while remaining customizable.

---

## gAPI.AutoPage

Automatically generates pages from `GenerateApi` interfaces using:

* `IsPage` method attributes

Supports:

* Complex object graphs
* Arrays
* Immutable-style data structures

The goal is to derive application UI from the same strongly typed service model used by the API layer.

---

# Physical Code Generation

Unlike Roslyn source generators, these libraries generate actual source files into the project.

---

## gAPI.CodeGen.Backend

Generates a backend layer based on an Entity Framework `DbContext`.

Can generate:

* DTOs
* CRUD services
* Service interfaces
* State objects
* Mappers
* UseCases

UseCases act as an adapter layer between:

* Entity Framework
* CRUD services

and are intended to centralize:

* Authorization
* Record-level security
* Business access rules

The generated backend can then be used as the service model consumed by the rest of the gAPI ecosystem.

---

## gAPI.CodeGen.Frontend

Generates frontend pages and components physically into the project.

Uses the service model, including `GenerateApi` interfaces, as its source.

Can generate:

* Pages
* CRUD components
* Layout structures

Generated source code can be:

* Kept as-is
* Customized manually
* Replaced with custom implementations
* Combined with the runtime-generated component system

---

# Infrastructure

## Storage

`gAPI.Storage.Server` is an EF Core-backed binary file storage server. Metadata, download tokens and file chunks are stored in the configured database. The host chooses the EF Core provider and applies its schema migrations; the example uses SQLite. Uploads and downloads are streamed in chunks, and writes use database transactions.

`gAPI.Storage.Client` exposes the typed storage client, while `gAPI.Storage.Core` contains shared storage contracts. The former EntityFrameworkDisk-based backend is no longer used; legacy files are not migrated automatically.

See [Storage.Server](gAPI.Storage.Server/README.md).

---

## Selectable realtime backplanes and service buses

gAPI separates two forms of distributed communication:

- **AutoBus**: strongly typed calls between application services.
- **Realtime backplane**: routes AutoWSS and AutoAPI/SSE callbacks to clients connected to other API instances. Client-to-server calls do not require a backplane when running locally.

The selections are independent. There is no requirement to run a Fabric server when choosing a different provider for both layers.

| Provider | AutoBus | WSS / SSE backplane | Persistent AutoBus delivery |
| --- | --- | --- | --- |
| Fabric | Built into Core.Server | Built into Core.Server | SQLite-backed durable queue |
| RabbitMQ | gAPI.Core.ServiceBus.RabbitMQ | gAPI.Core.Backplane.RabbitMQ | Durable queues and publisher confirms |
| Azure Service Bus | gAPI.Core.ServiceBus.AzureServiceBus | gAPI.Core.Backplane.AzureServiceBus | Broker-confirmed messages and receiver acknowledgement |
| Redis | gAPI.Core.ServiceBus.Redis | gAPI.Core.Backplane.Redis | Redis Streams with verified durable AOF settings |

### Configuration

Reference Core.Server and the optional provider package(s) for the transports you want to use. Fabric is available by default without a separate provider package. Keep using the ordinary generated startup calls:

```csharp
builder.Services.AddAutoApiServer(builder.Configuration); // or AddAutoWssServer
builder.Services.AddAutoBus(builder.Configuration);
```

Select the backplane and service bus via their connection strings. For example, Redis for realtime callbacks and RabbitMQ for AutoBus:

```json
{
  "ConnectionStrings": {
    "BackplaneConnection": "Provider=Redis;Cluster=MyApplication;localhost:6379",
    "ServiceBusConnection": "Provider=RabbitMQ;amqp://guest:guest@localhost:5672/"
  }
}
```

The example credentials are for a local development broker only. Use secrets and secure broker connections in deployed environments. All cooperating API processes must use the same unique backplane cluster name and share their normal application authentication/database configuration.

Existing `FabricConnection` and Fabric service-bus connection strings remain supported. An explicit Fabric configuration can use `Provider=Fabric;Server=localhost;Port=30494;` for the realtime backplane, and `Provider=Fabric;Server=localhost;Port=30696;` for AutoBus, according to the host's configured ports. The old `gAPI.Core.ServiceBus.Fabric` provider project has been removed; reference `gAPI.Core.Server` instead.

Realtime messages are transient. Redis backplanes use Pub/Sub, not Streams; if clients are offline they cannot replay missed callbacks. Durable AutoBus calls are a separate operation with explicit persistence guarantees. Azure Service Bus support requires a namespace/tier supporting the needed messaging features and has been tested locally against the official emulator.

See [Core.Server configuration](gAPI.Core.Server/README.md) for all settings and provider-specific requirements.

### gAPI.Fabric.Server

Fabric is gAPI's own self-hosted realtime routing and service-bus server. It can provide both transports from one host, or just the transport your application needs. Its dashboard exposes API connections, throughput and service information. Persistent AutoBus messages are backed by SQLite; use a writable durable volume for that database. Fabric is not required for the alternative broker-backed providers.

See [Fabric.Server usage and persistence](gAPI.Fabric.Server/README.md).

---

# Examples and integration tests

The [Example](Example) directory contains a complete working solution with separate API, WSS, client, shared contracts, microservice, storage and Fabric projects. Start the relevant applications using their normal generated registration.

The [Tests](Tests) directory contains independent server/client executable projects and integration runners:

- [AutoBus](Tests/AutoBus/README.md): 20 common assertions per provider, plus durable delivery, invalid usage and broker/consumer restart checks.
- [AutoAPI](Tests/AutoApiEndpoints/README.md) and [AutoWSS](Tests/AutoWss/README.md): full endpoint suites with and without Fabric and AutoBus.
- [Backplane matrix](Tests/Backplane/README.md): all four providers crossed with AutoAPI/SSE and AutoWSS, using actual separately launched backend and client processes. Covers authentication, targeted callbacks, broadcasts, large and duplex streams, cancellation, isolation and reconnects. Also verifies a mixed Redis realtime/Fabric AutoBus application.

The same MultiProvider AutoBus binaries are tested against all four providers. The integration runners use isolated local brokers and temporary test data rather than production services. Azure tests use the official local emulator. This is functional integration coverage, not a claim of production load or cloud disaster-recovery guarantees.

---



# Communication Models

| Model | Direction | Transport |
| --- | --- | --- |
| AutoAPI | Client to server `[GenerateApi]`, server to client `[GenerateHub]` | HTTP REST / SSE |
| AutoWSS | Bidirectional client/server communication | WebSocket, typed binary protocol |
| AutoBus | Service to service `[GenerateBus]` | Fabric, RabbitMQ, Azure Service Bus or Redis |

All use strongly typed C# contracts and generated implementations. AutoAPI and AutoWSS can route reverse calls through a selectable realtime backplane. AutoBus is independent of the client transport. Streaming, timeouts and cancellation remain part of the shared contract model.

---



# Generated Code

A central principle of gAPI is that generated code should remain understandable and controllable.

Depending on the generator, gAPI can either:

* Generate code at compile time through Roslyn
* Generate physical source files into the project
* Provide runtime infrastructure around generated contracts

The generated code is intended to be ordinary .NET code that can be inspected and, where appropriate, replaced or customized.

---

# Current Weaknesses / TODO

## Generated Components

The generated UI/component system is still incomplete and evolving.

## Documentation

Documentation and examples are still being expanded.

## Breaking Changes

Breaking changes can happen frequently while the architecture is still evolving. See the Issues section of Github for latest state. https://github.com/willembeltman/gAPI/issues

---

# Why Open Source?

The ecosystem has grown large enough to support multiple working applications and experiments.

Open sourcing it allows:

* Transparency
* Collaboration
* Architectural discussion
* Portfolio visibility
* Experimentation with advanced .NET tooling concepts
* Feedback from other .NET developers

The project is intentionally published in an experimental state rather than waiting until every part of the ecosystem is considered finished.

---

# Technologies & Concepts

gAPI heavily experiments with:

* .NET
* C#
* Roslyn Source Generators
* ASP.NET Core
* Minimal APIs
* REST
* SSE
* WebSockets
* Strongly typed API contracts
* Code generation
* Generated serialization
* Immutable-style models
* Automated CRUD/UI generation
* Entity Framework
* File-based persistence
* Full-stack .NET workflows

---

# NuGet packages

These are the package IDs built by this repository. Check the [NuGet packages](https://www.nuget.org/packages?q=gAPI) for released versions; newly added source projects become available when the corresponding beta is published. Use matching gAPI package versions across your solution.

| Area | Packages |
| --- | --- |
| Core | `gAPI.Core`, `gAPI.Core.Client`, `gAPI.Core.Server` |
| AutoAPI | `gAPI.AutoApi.Client`, `gAPI.AutoApi.Server` |
| AutoWSS | `gAPI.AutoWss.Client`, `gAPI.AutoWss.Server` |
| AutoAuth | `gAPI.AutoAuth.Client`, `gAPI.AutoAuth.Server` |
| AutoBus | `gAPI.AutoBus`, `gAPI.Core.ServiceBus.RabbitMQ`, `gAPI.Core.ServiceBus.AzureServiceBus`, `gAPI.Core.ServiceBus.Redis` |
| Realtime backplanes | `gAPI.Core.Backplane.RabbitMQ`, `gAPI.Core.Backplane.AzureServiceBus`, `gAPI.Core.Backplane.Redis` |
| Serialization and UI | `gAPI.AutoSerializer`, `gAPI.AutoComponents`, `gAPI.AutoPages` |
| Physical code generation | `gAPI.CodeGen.Backend`, `gAPI.CodeGen.Frontend` |
| Storage | `gAPI.Storage.Core`, `gAPI.Storage.Client`, `gAPI.Storage.Server` |
| Self-hosted Fabric | `gAPI.Fabric.Server` |
| Solution templates | `gAPI.Templates` |

Fabric client and AutoBus provider support is included in Core.Server. Existing released versions of the former Fabric provider package remain available for older applications. For the new architecture, remove that provider reference and use the corresponding Core.Server release.

The [publish.ps1](publish.ps1) script packs the projects containing a PackageId and publishes a release when explicitly requested.

---



# Example Project

A working example using gAPI can be found here:

### 🌐 LanCloud

https://github.com/willembeltman/LanCloud

Within LanCloud, `gAPI.AutoWss` and `gAPI.AutoAuth` are used for typed realtime calls to multiple console clients.

- **What it does**: It acts as a local API storage server for your network. You can connect your local file explorer to it using `FTP` (currently a bit buggy) or `WebDAV`.
- **How it works**: When you launch a `LanCloud Host` console application on machines across your network, they establish a connection to the central API via `gAPI.AutoWss`. The host application then automatically *answers* the API whenever your file explorer triggers a new request, making the host's local storage seamlessly appear as part of the shared network pool.
- **The gAPI advantage**: Thanks to the strict server-to-client contract rules of `gAPI.AutoWss` combined with native support for `IAsyncEnumerable` (enabling 1-to-many streaming across multiple clients), this approach supports concurrent responses. For example, when executing a `ListDirectories` task, a single method call fetches the folder structures from all connected hosts simultaneously:

```
var allHostDirectories = clientContext.HostHub.ToAll.GetDirectories(path, ct)
```

- Project status: This version is fully functional but currently on pause, as it was built to support a different application that takes priority right now. There are some temporary design choices in place, for example, if multiple hosts hold different versions of the same file in their root directory, the system defaults to picking the newest version. While this might not remain the permanent default behavior, it works perfectly for now.

### 📱 UwvLlm
https://github.com/willembeltman/UwvLlm

This project serves as a fast-paced, 24-hour Proof of Concept (PoC) showcasing gAPI integrated into a .NET MAUI application (native XAML, not Blazor).

- **The challenge**: gAPI was originally engineered with `Blazor WebAssembly` and `Blazor MAUI` targets in mind, meaning standard `XAML-based MAUI apps` are not supported out of the box.
- **The showcase**: This repository acts as an excellent case study on how you can still successfully adopt the core architecture of gAPI and enjoy its main advantages in a standard mobile/desktop framework. While features like `gAPI.CodeGen.Frontend`, `gAPI.AutoComponent`, and `gAPI.AutoPages` cannot be used here, this project still heavily utilizes `gAPI.AutoApi` and `gAPI.CodeGen.Backend`. This architectural split allowed me to let gAPI handle the backend, leaving me to focus entirely on setting up a clean MVVM frontend.
- **Current status**: The updated project uses AutoAPI, AutoAuth and RabbitMQ AutoBus, exchanging mail-processing messages with an LLM proxy. It demonstrates how ordinary API traffic, realtime callbacks and inter-service communication can be used together. The integration flow has been tested locally with a simulated LLM.

---

# Repository

The complete source code is available on GitHub:

https://github.com/willembeltman/gAPI

---

# Final Note

gAPI is still evolving rapidly.

Some parts are already stable enough to be used in working applications.
Other parts are experimental and may change substantially.

The main goal is to explore how far strongly typed contracts, source generation, physical code generation, and generated application infrastructure can go in a modern .NET application.

The project is now public, the packages are on NuGet, and the next step is to make the ecosystem easier for other developers to explore and use.

## Create a new gAPI solution

Install the .NET template once (after the template package is published):

```powershell
dotnet new install gAPI.Templates@0.1.2-beta
dotnet new gapi -n MyApp --protocol api --bus Fabric --backplane Fabric
```

In Visual Studio, select **Create a new project**, search for **gAPI solution**, select the template and configure its options. If the template is not yet installed, install the package using the command above. Restart Visual Studio if the template list has not refreshed.

- `--protocol api|wss`: AutoAPI with SSE or AutoWSS.
- `--bus None|Fabric|RabbitMQ|Redis|AzureServiceBus`: independent AutoBus provider.
- `--backplane None|Fabric|RabbitMQ|Redis|AzureServiceBus`: independent realtime backplane.
- `--wasm true|false` and `--maui true|false`: choose either, both, or neither frontend. MAUI needs the matching workload.
- `--auth true|false`: whether the sample Weather API requires authentication.
- `--aspire true|false`: optional development AppHost (provisions PostgreSQL); tests include a separate Aspire test host.
- `--deployment None|Docker|Kubernetes`: no deployment files, Dockerfiles and image build script, or Docker plus Kubernetes manifests.

The generated solution uses the familiar Apis, App, Shared, Microservice, Generators and Test solution folders. It includes a working Weather API, optional private bus contract and microservice, a Storage API, a PostgreSQL-backed ApplicationDbContext with User and WeatherStation examples, actual backend and frontend CRUD generator projects, and local and Aspire-based tests. The generated README explains how to run the generators, configure database secrets and optionally deploy to Kubernetes.

The [standalone Fabric Blazor dashboard](gAPI.Fabric.BlazorDashboard/) is also available as source; it is not distributed as a separate NuGet package.

See [template source](gAPI.Templates/) for the template package.
