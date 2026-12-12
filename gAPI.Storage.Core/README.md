<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.Storage.Core

Shared abstractions, contracts, DTOs, and bus interfaces for gAPI file storage.

`gAPI.Storage.Core` provides the core contracts used by both `gAPI.Storage.Server` and `gAPI.Storage.Client`, including `IStorageFile`, `IReadonlyStorageFile`, and `IStorageServiceBus`.

## 📦 Features

- **Common Contracts**: Clean interfaces and DTOs for file storage operations (Save, Append, Delete, Exists, Download).
- **Service Bus Contracts**: `IStorageServiceBus` marked with `[GenerateBus]` for distributed storage communication via `gAPI.AutoBus`.
- **Zero Third-party Dependencies**: Depends only on `gAPI.Core`.

## 🛠 Part of the gAPI Ecosystem

`gAPI.Storage.Core` is part of the `gAPI` storage framework.
