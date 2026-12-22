# Fabric service-bus latency on one Windows host (gAPI #61)

21 December 2026 · WJPC2, Intel Core i9-9900K (16 logical processors), .NET
11.0.1, Release. Source base: `b5cb0fd`. The client, WSS test API, Fabric and
echo worker ran as separate processes on the same host, with disposable
in-memory accounts. The timer starts after registration, authentication,
one warm-up probe per socket and a 3 s idle hold. Each client has at most one
request in flight. All runs target a 30 s send window; throughput uses the
actual elapsed time including timer/scheduling drift and draining in-flight
calls. Direct and Fabric use the same timed echo payload sizes. Percentiles
cover successful calls.

## Baseline and controlled changes

| Clients | Route/variant | Successful/s | p50 ms | p95 ms | p99 ms | Errors | Reconnects | Final online |
| ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | Direct | 14,893.5 | 6.3 | 9.9 | 14.2 | 0 | 0 | 100 |
| 100 | Fabric baseline | 762.5 | 127.8 | 169.7 | 191.1 | 0 | 0 | 100 |
| 100 | Fabric, TCP_NODELAY only | 533.7 | 180.2 | 225.5 | 430.8 | 0 | 0 | 100 |
| 100 | Fabric, buffered writes | 3,333.2 | 20.4 | 46.2 | 64.5 | 0 | 0 | 100 |
| 500 | Direct | 14,267.8 | 35.8 | 43.2 | 46.9 | 0 | 0 | 500 |
| 500 | Fabric baseline | 912.2 | 541.0 | 636.8 | 738.8 | 0 | 0 | 500 |
| 500 | Fabric, TCP_NODELAY only | 543.2 | 916.2 | 1,067.4 | 1,109.8 | 0 | 0 | 500 |
| 500 | Fabric, buffered writes | 4,271.2 | 106.4 | 122.0 | 137.4 | 0 | 0 | 500 |
| 1,000 | Direct | 11,826.9 | 85.2 | 107.3 | 117.7 | 0 | 0 | 1,000 |
| 1,000 | Fabric baseline | 860.1 | 1,108.0 | 1,381.6 | 1,566.0 | 0 | 0 | 1,000 |
| 1,000 | Fabric, buffered writes | 4,594.5 | 214.6 | 241.8 | 256.7 | 0 | 0 | 1,000 |

An earlier 1,000-client direct attempt had 110 cancelled requests (p95
4,325.1 ms); it is not the successful paired run in the table. The timing
comparison now runs both routes if warming them succeeds, even when the first
route reports request failures.

## What was slow

The baseline mean Fabric bus round trip **outside** the worker handler was
129.6 ms at 100 clients, 541.7 ms at 500 and 1,132.0 ms at 1,000. The worker
handler averaged at most 0.001 ms in those rounds. Other mean latency outside
the server handler (WebSocket, dispatch and response overhead) was 1.3, 2.9
and 6.7 ms respectively. The server handler outside the bus was at most
0.003 ms. This puts the bottleneck in the bus path rather than the work the
echo does.

Both bus send loops originally wrote each frame field through a
`BinaryWriter` directly to a network stream. A small message therefore
generated many small synchronous writes. Turning off Nagle with
`TCP_NODELAY` at both bus ends, without changing how frames were written,
made throughput worse. A bounded 16 KiB write buffer at both ends, keeping
the normal socket setting and existing flush at each frame boundary, cut
the measured bus round-trip time and raised throughput by over 4× at
all three loads (5.34× at 1,000). That isolates the cost of the fragmented writes as a
major contributor under this workload; it does not allocate the improvement
between system calls, packet handling, queueing or scheduler effects.

The fix does not batch distinct requests, change the wire format or delay
acknowledging a queued write beyond its frame flush. `TCP_NODELAY` is not
changed. The separate server→WebSocket-client Fabric hub path was unchanged in the bus experiment above.
The timing split uses only local elapsed intervals; the outgoing and
returning bus legs are not individually timed. These are localhost results,
not a LAN/Kubernetes capacity estimate. Host CPU was not captured in these
runs.

## Separate server-to-client push

The API invokes each registered client's hub over the WebSocket Fabric path.
The client echoes one validated item and closes the stream. The API measures
the full round trip; this is not a one-way push or the example's Ping/Pong.
Transport and service-bus measurements are separate. One call at a time per
client; registration, subscription and warm-up are outside the measured round.

| Clients | Successful/s | p50 ms | p95 ms | p99 ms | Errors | Reconnects | Final online |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 4 | 81.3 | 47.6 | 77.4 | 93.9 | 0 | 0 | 4 |
| 100 | 430.5 | 203.4 | 404.6 | 532.6 | 0 | 0 | 100 |
| 500 | 289.1 | 1,783.9 | 2,431.8 | 2,455.5 | 0 | 0 | 500 |

A second controlled comparison at 100 clients applied the same per-frame
buffering only to the WebSocket Fabric sender/host path. No socket setting
changed. The result was **1,756.3/s** over 30.08 s, p50 **48.5 ms**, p95
**99.7 ms**, p99 **115.2 ms**, 0 failures/reconnects, and 100/100 online.
That is 4.08× the unbuffered push rate. The measured improvement is for this
acknowledged one-item stream workload; no one-way or broadcast claims. The
500-client push result above is the unbuffered baseline, not a post-fix run.

## Regression validation

The combined Release build passed. Eleven targeted integration tests passed:
queued-write cancellation and disconnect, missing AutoBus receivers, Fabric
restart/stream recovery, and WebSocket authentication, reconnect and
cancellation. Load-test probes were verified with local Aspire stacks only.
