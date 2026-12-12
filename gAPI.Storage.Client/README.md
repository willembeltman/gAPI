<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.Storage.Client

Client library for connecting to a gAPI Storage Server instance or Azure Blob Storage.
This package uses the shared `gAPI.Storage.Core` contracts to provide seamless communication and file transfer between your application and remote storage.

## How it works

- Exposes the `IStorageService` interface and `StorageService` implementation for interacting with remote storage.
- Handles authentication and file transfer logic.
- Supports multiple providers: Mock, Azure Blob Storage, and gAPI StorageServer.

## Quick registration

```csharp
builder.Services.AddScoped<IStorageService, StorageService>();
```

## Configuration

Link your application configuration so the storage service can read connection details:

```json
{
  "ConnectionStrings": {
    "StorageConnection": "Provider=Mock;BaseUrl=https://some.url/;LatencyMs=10"
  }
}
```

ConnectionString can be:
- `Provider=Mock;BaseUrl=<...>;LatencyMs=<...>` for local development with mock data.
- `Provider=Azure;ContainerName=<...>;UseDevelopmentStorage=true` for azure local development with Azurite.
- `Provider=Azure;ContainerName=<...>;DefaultEndpointsProtocol=https;AccountName=<...>;AccountKey=<...>;EndpointSuffix=core.windows.net` for Azure Blob Storage.
- `Provider=StorageServer;Server=<...>;Username=<...>;Password=<...>` for the gAPI storage server.

## Features

- Simple API for uploading, downloading, and managing files stored on a remote gAPI storage server or Azure Blob Storage.
- Built on `gAPI.Storage.Core` for consistent data contracts.
- Works seamlessly with entities implementing `IStorageFile`.
