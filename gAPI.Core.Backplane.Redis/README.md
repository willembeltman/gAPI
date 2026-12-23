# gAPI.Core.Backplane.Redis

Register in your server using `builder.Services.AddRedisBackplane(connectionString, clusterNamespace)`. Every host in a logical application uses the same, unique cluster namespace. Use a private, authenticated broker and isolate applications using Redis ACLs. This is independent of the AutoBus provider.

Messages are transient Pub/Sub, not Redis Streams. Each member subscribes to one exclusive channel. A leased sorted set of active member channels enables atomic fanout with a Redis Lua script. Both broadcast and directed delivery arrive in publish order on the same channel, and disconnected members receive no replay. Only member channel names and 15-second leases are stored (no application payloads). The Redis connection needs database 0 and permission for sorted sets, Lua evaluation, time and publish/subscribe commands.
