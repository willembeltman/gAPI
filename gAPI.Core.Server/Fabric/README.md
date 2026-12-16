# Fabric connection and request lifetime

The service contract and generated client do not need to implement reconnects.
The transport owns the socket, but a failed invocation belongs to its caller.

| Boundary | Responsibility |
| --- | --- |
| `BusFabricClient.Connection.cs` | Starts/stops the socket loops; reconnects and restores service subscriptions. |
| `BusFabricClient` | Tracks each invocation and its deadline. Failure completes the old call; there is no automatic replay. |
| `BusFabricClientSender` | Enqueues control frames, or borrows a payload until its write and flush finish. |
| `BusSendQueueItem` | Atomically picks writing or skipping. A cancelled queued payload is not read. A write in progress must finish or fail before the caller can return its buffer. |

A caller cancellation or request timeout ends that request and sends a best-effort
cancellation on the original connection. A socket disconnect ends all requests
on that connection; reconnect only restores subscriptions. If the caller wants
to resume a stream, it opens a new one and decides what can safely be retried.
For writes, do not assume a lost acknowledgement means no data was written.

Tests: `FabricStreamRecoveryTests` in `gAPI.Test.Integration` starts the local
Aspire examples. It verifies that a request timeout does not drop the connection,
and that a new stream can start after repeated Fabric restarts.

## Other transports

| Transport | When the caller's payload can be released |
| --- | --- |
| Fabric TCP, used for client routing | After the frame write and flush succeed or fail. |
| AutoWSS client | After serialization into its private send buffer; this does not acknowledge delivery. |
| AutoWSS server | After the current socket send completes or fails. |
| AutoAPI/SSE | After its awaited HTTP operation; multipart content is disposed with that operation. |

The Fabric routing sender and both AutoWSS senders share the same queued-write
guard. Cancellation before writing skips the frame; cancellation during writing
does not release the payload early. A broken connection ends its pending sends.
Neither the shared guard nor reconnect retries an application request.

SSE's CancellationToken belongs to one open HTTP subscription and is not an
authentication credential. A reconnect opens a fresh HTTP request through the
same authenticated client; callbacks from the old attempt keep their old token.