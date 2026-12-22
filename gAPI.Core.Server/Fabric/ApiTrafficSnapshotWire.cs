using gAPI.Core.Server.Dashboard;

namespace gAPI.Core.Server.Fabric;

public static class ApiTrafficSnapshotWire
{
    // Fixed layout, no length-controlled allocation or raw session/credential data.
    public static void Write(BinaryWriter writer, ApiTrafficSnapshot value)
    {
        writer.Write(value.WindowMilliseconds);
        writer.Write(value.HttpRequests);
        writer.Write(value.WssCalls);
        writer.Write(value.HttpFailures);
        writer.Write(value.HttpRejected);
        writer.Write(value.WssFailures);
        writer.Write(value.HttpDeclaredReceivedBytes);
        writer.Write(value.HttpDeclaredSentBytes);
        writer.Write(value.WssReceivedBytes);
        writer.Write(value.WssSentBytes);
        writer.Write(value.HttpRequestsTotal);
        writer.Write(value.WssCallsTotal);
        writer.Write(value.HttpAverageMilliseconds);
        writer.Write(value.ActiveWssConnections);
        writer.Write(value.ActiveActors);
        writer.Write(value.PeakActorCalls);
        writer.Write((value.PeakUserId ?? Guid.Empty).ToByteArray());
    }

    public static ApiTrafficSnapshot Read(BinaryReader reader)
    {
        long ReadLong() => Math.Max(0, reader.ReadInt64());
        var value = new ApiTrafficSnapshot(Math.Max(1, ReadLong()), ReadLong(), ReadLong(), ReadLong(), ReadLong(), ReadLong(),
            ReadLong(), ReadLong(), ReadLong(), ReadLong(), ReadLong(), ReadLong(), ReadLong(),
            Math.Max(0, reader.ReadInt32()), Math.Max(0, reader.ReadInt32()), ReadLong(), null);
        var user = new Guid(reader.ReadBytes(16));
        return value with { PeakUserId = user == Guid.Empty ? null : user };
    }
}
