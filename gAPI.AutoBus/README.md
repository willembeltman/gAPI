<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.AutoBus

Automatic message bus and event distribution source generator for gAPI applications.

## Introduction

`gAPI.AutoBus` provides automated infrastructure generation for distributed message routing and event handling in gAPI solutions.

## Providers and startup

Reference `gAPI.Core.Server` and the AutoBus generator. Fabric is built in; remove the former `gAPI.Core.ServiceBus.Fabric` project reference when upgrading to the new Core.Server. For external transports, reference `gAPI.Core.ServiceBus.RabbitMQ`, `gAPI.Core.ServiceBus.AzureServiceBus` or `gAPI.Core.ServiceBus.Redis`. The usual startup code is unchanged:

```csharp
builder.Services.AddAutoBus(builder.Configuration);
```

Select the provider by prefixing the native connection string:

```json
{
  "ConnectionStrings": {
    "ServiceBusConnection": "Provider=Redis;localhost:6379,allowAdmin=true"
  }
}
```

All four provider choices can be referenced in one host. The generated startup registers only the selected connection. Fabric is the default. For backwards compatibility, a project referencing only RabbitMQ or only Azure Service Bus externally also recognizes a native AMQP URI or Azure Endpoint connection string without the prefix. Redis uses an explicit selector. The independent WSS/SSE backplane is configured using `BackplaneConnection` instead.

## Persistent delivery

Mark an eligible interface method with `[IsPersistent]`:

```csharp
[GenerateBus]
public interface IJobBus
{
    [IsPersistent]
    Task Submit(string jobId, CancellationToken ct);
}
```

Persistent delivery is only allowed for a non-streaming `Task` invocation via `ToAny()`, without out-of-band binary/stream/form-file arguments. Awaiting means the broker has accepted the message durably; it does not wait for handler completion. The handler is acknowledged after successful processing. Transient delivery keeps its normal execution semantics. A call can override the attribute with the optional `deliveryMode` parameter, in the same manner as a timeout override. Invalid static signatures produce GAPIBUS001; runtime combinations or unsupported broker configurations throw explicitly.

Fabric uses SQLite durable storage; RabbitMQ uses durable queues and publisher confirms; Azure Service Bus accepts messages on its broker; Redis uses Streams and requires a verified durable AOF configuration. At-least-once delivery can repeat a call after failure, so make persistent handlers idempotent. See the [provider and integration test instructions](../Tests/AutoBus/README.md).



## Binary streams

A bus method can take a top-level `Stream` argument and return `Task<Stream>`.
Use asynchronous reads and dispose a returned stream with `await using`. The
caller owns any input stream; the worker should return its output open so the
generated handler can read and dispose it. To consume a response from one
worker, target a single subscription or use `ToAny()`.

The generated bus client starts a streaming response on the first read.
It uses bounded blocks rather than buffering the whole stream.
`MaxPackageSize` (512 KiB) caps packets, and `BinaryStreamChunkBytes`
(511 KiB) caps blocks while reserving room for framing. `MaxBinaryItemBytes`
(64 MiB) limits each reconstructed array or enumerable item, not the stream total.
Top-level non-null `byte[]`, `ReadOnlyMemory<byte>` and binary enumerable items
use a versioned chunk format; upgrade receivers before calling those methods
with a new client. Existing clients can still use the original method format.
Direct `IFormFile` and nullable `IFormFile?` parameters of Task-returning or
async-enumerable methods also use bounded chunks, preserving file metadata.
The same item limit applies to file content. New clients use an independently
versioned form-file route; updated receivers still understand the older formats.
Fire-and-forget methods and binary fields inside DTOs are not chunked. The usual bus timeout and cancellation
apply during transfer. With AutoAPI, an endpoint can return the bus stream
directly; the input side channel stays open until the returned stream is closed.
