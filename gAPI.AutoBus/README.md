<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.AutoBus

Automatic message bus and event distribution source generator for gAPI applications.

## Introduction

`gAPI.AutoBus` provides automated infrastructure generation for distributed message routing and event handling in gAPI solutions.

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
