#if GAPI_TEST_INVALID_PERSISTENCE
using gAPI.Core.Attributes;

namespace gAPI.Test.AutoBus.Shared;

[GenerateBus]
public interface IInvalidPersistentMethods
{
    [IsPersistent]
    void InvalidVoid();
    [IsPersistent]
    Task<int> InvalidValue();
    [IsPersistent]
    Task InvalidStream(IAsyncEnumerable<int> stream);
}
#endif