using gAPI.Core.Client.Razor;
using gAPI.Core.Dtos;
using gAPI.Core.Interfaces;
using Microsoft.JSInterop;
using Xunit;

namespace gAPI.Test.Integration;

public class ListDataSourceInteropTests
{
    [Theory]
    [InlineData("intersectionObserver.register")]
    [InlineData("intersectionObserver.ensureVisible")]
    [InlineData("intersectionObserver.unregister")]
    public async Task BrowserDisconnectDoesNotEscapeObserverLifecycle(string disconnectedAt)
    {
        var js = new ObserverRuntime(disconnectedAt, new JSDisconnectedException("Disconnected for test."));
        await using (var source = CreateSource(js))
        {
            await source.AfterRenderAsync();
            Assert.Equal(disconnectedAt == "intersectionObserver.unregister", source.Registered);
        }

        Assert.Contains(disconnectedAt, js.Calls);
    }

    [Fact]
    public async Task UnexpectedJavaScriptErrorIsNotHidden()
    {
        var js = new ObserverRuntime("intersectionObserver.register", new JSException("Unexpected script failure."));
        await using var source = CreateSource(js);

        await Assert.ThrowsAsync<JSException>(source.AfterRenderAsync);
    }

    [Fact]
    public async Task GridRowCreatesWithParentKeyAndDeletesOnlyPersistedItems()
    {
        var rows = new List<GridRow>();
        var deleteCalls = 0;
        var js = new ObserverRuntime("unused", new Exception());
        await using var source = new ListDataSource<GridRow, int>(js, () => { }, row => row.Id,
            (skip, take, order, ct) => Task.FromResult(new BaseListResponseT<GridRow>
            {
                Success = true, CanCreate = true, Response = rows.Skip(skip ?? 0).Take(take ?? 10).ToArray()
            }),
            SetForeignKey: row => row.ParentId = 42,
            Create: (row, ct) =>
            {
                var saved = row with { Id = 1, CanUpdate = true, CanDelete = true };
                rows.Add(saved);
                return Task.FromResult(new BaseResponseT<GridRow> { Success = true, Response = saved });
            },
            Delete: (id, ct) =>
            {
                deleteCalls++;
                rows.RemoveAll(row => row.Id == id);
                return Task.FromResult(new BaseResponseT<bool> { Success = true, Response = true });
            });

        await source.InitialiseAsync();
        Assert.True(source.CanAddRow);
        source.AddRow();
        var draft = Assert.Single(source.Items);
        Assert.True(draft.NewModelFlag);
        Assert.Equal(42, draft.Model!.ParentId);
        await source.DeleteRowAsync(draft);
        Assert.Empty(source.Items);
        Assert.Equal(0, deleteCalls);

        source.AddRow();
        await source.SaveRowAsync(Assert.Single(source.Items));
        var persisted = Assert.Single(source.Items);
        Assert.False(persisted.NewModelFlag);
        Assert.Equal(1, persisted.Model!.Id);
        Assert.Equal(42, persisted.Model.ParentId);
        Assert.False(source.CanSaveRow(persisted)); // no Update delegate supplied
        Assert.True(source.CanDeleteRow(persisted));
        await source.DeleteRowAsync(persisted);
        Assert.Empty(source.Items);
        Assert.Equal(1, deleteCalls);
    }

    [Fact]
    public async Task GridDoesNotAllowCreateWhenTheListDeniesIt()
    {
        var js = new ObserverRuntime("unused", new Exception());
        await using var source = new ListDataSource<GridRow, int>(js, () => { }, row => row.Id,
            (_, _, _, _) => Task.FromResult(new BaseListResponseT<GridRow> { Success = true, Response = [] }),
            Create: (_, _) => throw new InvalidOperationException("Not allowed"));
        await source.InitialiseAsync();
        Assert.False(source.CanAddRow);
        source.AddRow();
        Assert.Empty(source.Items);
    }

    private sealed record GridRow : ICrudEntity
    {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public bool CanUpdate { get; set; }
        public bool CanDelete { get; set; }
    }

    private static ListDataSource<object, int> CreateSource(IJSRuntime js) =>
        new(js, () => { }, _ => 0, (_, _, _, _) => throw new InvalidOperationException("Not a data-loading test."));

    private sealed class ObserverRuntime(string failAt, Exception failure) : IJSRuntime
    {
        public List<string> Calls { get; } = [];

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            Reply<T>(Calls, identifier, failAt, failure);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => Reply<T>(Calls, identifier, failAt, failure);

    }

    private static ValueTask<T> Reply<T>(List<string> calls, string identifier, string failAt, Exception failure)
    {
        calls.Add(identifier);
        return identifier == failAt ? ValueTask.FromException<T>(failure) : ValueTask.FromResult(default(T)!);
    }
}
