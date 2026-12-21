# Round two: Fabric read-ahead and WebSocket buffer footprint

This branch is based on PR #66, commit `11c1886`. The original PR already
buffers the writes belonging to each Fabric frame. This experiment does not
change field order, routing, message size limits, or when those writes are
flushed. All load figures are one-host WJPC2 results, not a capacity guarantee.

## Fabric read-ahead A/B

On the service bus, a separate 16 KiB read buffer sits between the TCP stream and BinaryReader.
The write side keeps its independent buffer. On the host the existing byte
counter wraps the reader buffer, so it counts bytes actually consumed by
the parser, not bytes the buffer has already read for the next frame.

| Route | Clients | Variant | Successful/s | p50 ms | p95 ms | p99 ms | Errors |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |
| Server-initiated push | 100 | PR #66 baseline | 1,806.0 | 48.0 | 95.8 | 117.5 | 0 |
| Server-initiated push | 100 | Buffered read trial | 2,024.4 | 36.5 | 71.7 | 444.9 | 0 |
| Server-initiated push | 100 | Buffered read repeat | 1,575.5 | 60.2 | 120.5 | 143.9 | 0 |
| Service bus | 500 | PR #66 fresh baseline, noisy | 1,182.8 | 116.1 | 1,359.4 | 1,506.8 | 2 |
| Service bus | 500 | PR #66 earlier baseline (30-second window) | 4,271.2 | 106.4 | 122.0 | 137.4 | 0 |
| Service bus | 500 | Buffered read trial | 7,019.4 | 55.7 | 76.3 | 92.2 | 0 |

All sockets remained open; no reconnections. The fresh A/B used 20-second
target windows; the bus rounds took about 25 seconds including outstanding
calls and scheduler drift. The fresh baseline's timeouts make it unsuitable
as a headline ratio. Relative to the earlier clean PR #66 result, the bus
round-trip outside the worker fell from 105.3 to 32.3 ms on average, with
load changing from ~4.27k to ~7.02k requests/s. The WSS Fabric read change was discarded: the first push trial had worse p99 and its throughput improvement did not repeat. The previously accepted WSS write buffering from PR #66 is unchanged.

## Adaptive WebSocket frame buffers

PR #66 allocated 512 KiB for sending and another 512 KiB for receiving on
each side of every WebSocket with the default configuration. Each I/O loop
now lazily keeps up to 4 KiB for normal frames. Larger frames borrow storage
from the shared pool, bounded by the existing MaxPackageSize; the borrowed
storage is released after the send completes or the receive is decoded.
The limit still applies to the whole message, including fragmented messages.
The sender sizes each frame before serialization, without retrying unrelated
serializer failures or changing the wire format.

On fresh WJPC2 processes with 500 authenticated idle clients, three samples
during matched 18-second holds:

| Combined client + WSS server | PR #66 | Adaptive buffers |
| --- | ---: | ---: |
| Private Bytes | 1,253.6–1,261.5 MiB | 256.5–263.6 MiB |
| Working set (RSS) | ~419–427 MiB | ~419–427 MiB |

Private Bytes fell by about 998 MiB (79%); the resident working set did not
materially change in this short scenario. No errors or reconnects in either
run; all 500 remained connected. The idle test is not a network or server
capacity claim. The focused tests cover an authenticated 128 KiB RPC,
fragmentation at the exact limit, oversize rejection, cancellation and
reconnection.

## Final combined branch

The retained service-bus read buffer and adaptive WebSocket buffers together
completed 175,480 calls over 23.76 s with 500 clients (20 s target traffic
window). **7,384.1 successful calls/s**, p50 **55.8 ms**, p95 **77.4 ms**,
p99 **96.1 ms**, zero failures, zero reconnects, and 500/500 sockets still
connected. Mean bus round trip outside the worker was **31.5 ms**.
The experimental WebSocket Fabric read-ahead is not included.

The combined Release build and all 16 selected regression cases passed.
