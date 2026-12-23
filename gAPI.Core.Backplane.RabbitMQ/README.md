# gAPI.Core.Backplane.RabbitMQ

Register the RabbitMQ backplane in the server with `builder.Services.AddRabbitMQBackplane(connectionString, clusterNamespace)`. Every host in a logical application uses the same, unique cluster namespace. Use a private, authenticated broker and isolate applications with broker credentials/ACLs; never put credentials in the repository. This selection is independent of AutoBus transport. Backplane traffic is transient; disconnected member messages are not replayed.

Uses a shared direct exchange and one exclusive auto-delete queue per member. Each queue is bound to the broadcast route and only its member-specific route. No persistent queues or retries.
