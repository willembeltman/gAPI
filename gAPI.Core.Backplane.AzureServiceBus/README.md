# gAPI.Core.Backplane.AzureServiceBus

Register the AzureServiceBus backplane in the server with `builder.Services.AddAzureServiceBusBackplane(connectionString, clusterNamespace)`. Every host in a logical application uses the same, unique cluster namespace. Use a private, authenticated broker and isolate applications with broker credentials/ACLs; never put credentials in the repository. This selection is independent of AutoBus transport. Backplane traffic is transient; disconnected member messages are not replayed.

Requires a Service Bus connection with Manage, Send and Listen privileges and a tier supporting topics/subscriptions. Creates a shared topic and one temporary filtered subscription per member. Frame payload limit 240 KiB; the gAPI backplane framing layer must split larger logical messages. Local emulator administration uses port 5300.
