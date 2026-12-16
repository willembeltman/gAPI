<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.Core.ServiceBus.Fabric

High-performance internal Fabric transport implementation for `gAPI.AutoBus`.

`gAPI.Core.ServiceBus.Fabric` connects `gAPI.AutoBus` to the ultra-fast gAPI Fabric infrastructure, providing multiplexed socket communication, zero-overhead binary message passing, and streaming between local or clustered microservices.

## 📦 Features

- **Ultra-fast Fabric Transport**: Direct socket and stream routing with minimal latency and high throughput.
- **gAPI.AutoBus Integration**: Automatically detected by `gAPI.AutoBus` for service-to-service communication.
- **Bi-directional Streaming**: Native support for `IAsyncEnumerable<T>` streaming between microservices.

## 🚀 Getting Started

Reference this package alongside `gAPI.AutoBus`:

```shell
dotnet add package gAPI.AutoBus
dotnet add package gAPI.Core.ServiceBus.Fabric
```

Register AutoBus in your host:

```csharp
builder.Services.AddAutoBus(builder.Configuration);
```

## Connection and request lifetime

See [Fabric internals](../gAPI.Core.Server/Fabric/README.md) for buffer ownership, timeout behavior and reconnects.

## 🛠 Part of the gAPI Ecosystem

`gAPI.Core.ServiceBus.Fabric` is part of the `gAPI` distributed application framework.
