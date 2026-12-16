using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Helpers;
using gAPI.Core.Server.Wss;
using System.Collections.Concurrent;

namespace gAPI.Core.Server.Collections;

public class StreamingCache
{
    private readonly ConcurrentDictionary<RequestId, (SessionId Session, UserId? User)> apiInputOwners = [];

    public bool TryRegisterApiInputOwner(RequestId request, SessionId session, UserId? user) =>
        apiInputOwners.TryAdd(request, (session, user));

    public void RemoveApiInputOwner(RequestId request) => apiInputOwners.TryRemove(request, out _);

    public bool CanAcceptStreamingResponse(RoutingDto routing, SessionId session, UserId? user) =>
        apiInputOwners.TryGetValue(routing.RequestId, out var owner)
            ? owner.Session == session && owner.User == user
            : routing.ServiceId.Value != "gapi-api-stream";

    public readonly ConcurrentDictionary<RequestArgumentIndexDto, IAsyncEnumerableRegistration> StreamingRequestHandlers = [];
    public readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, Action<StreamingHandler>> StreamingResponseHandlers = [];
}
