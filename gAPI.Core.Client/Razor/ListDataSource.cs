using gAPI.Core.Dtos;
using gAPI.Core.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Http;
using Microsoft.JSInterop;
using System.Runtime.CompilerServices;

namespace gAPI.Core.Client.Razor;

public class ListDataSource<T, TKey>(
    IJSRuntime JS,
    Action StateHasChanged,
    Func<T, TKey> GetPrimaryKey,
    Func<int?, int?, string[]?, CancellationToken, Task<BaseListResponseT<T>>> List,
    Action<T>? SetForeignKey = null,
    Action<T>? AfterSaveAction = null,
    Action<T?>? AfterCancelAction = null,
    Func<T, CancellationToken, Task<BaseResponseT<T>>>? Create = null,
    Func<TKey, CancellationToken, Task<BaseResponseT<T>>>? Read = null,
    Func<T, CancellationToken, Task<BaseResponseT<T>>>? Update = null,
    Func<TKey, CancellationToken, Task<BaseResponseT<bool>>>? Delete = null,
    Func<TKey, IFormFile?, CancellationToken, Task<BaseResponseT<T>>>? FileUpdate = null,
    Func<TKey, CancellationToken, Task<BaseResponseT<bool>>>? FileDelete = null,
    string? ItemBasePath = null,
    IReadOnlyDictionary<string, string>? ForeignItemBasePaths = null) : IAsyncDisposable
    where T : class, new()
    where TKey : struct
{
    private readonly CancellationTokenSource Cts = new();
    private DotNetObjectReference<ListDataSource<T, TKey>>? DotNetRef;
    private bool IsRegistrated = false;
    private CancellationTokenSource? LoadCts;
    private readonly Func<int?, int?, string[]?, CancellationToken, Task<BaseListResponseT<T>>> List = List;

    public List<ItemDataSource<T, TKey>> Items { get; } = [];
    public BaseListResponseT<T>? Response { get; private set; }
    public BaseResponse? StatusResponse { get; private set; }
    public string SentinelId { get; set; } = $"sentinel_{Guid.NewGuid()}";
    public int Take { get; set; } = 10;
    public bool HasMore { get; private set; } = true;
    public bool OrderByDirectionDesc { get; private set; } = false;
    public bool OrderByDirectionAsc => !OrderByDirectionDesc;
    public string OrderByColumn { get; private set; } = "";
    public bool OrderByColumnIsNull => string.IsNullOrEmpty(OrderByColumn);
    public string? ItemBasePath { get; set; } = ItemBasePath;
    public string? GetForeignItemLink<TForeignKey>(string propertyName, TForeignKey? key) where TForeignKey : struct
        => ForeignItemBasePaths?.TryGetValue(propertyName, out var path) == true
            ? DropDownItemLink.Build<TForeignKey>(path, key)
            : null;

    public bool ShowDropdown { get; set; } = false;
    public bool IsLoading { get; private set; } = false;

    public string[]? OrderBy =>
        string.IsNullOrEmpty(OrderByColumn)
            ? null
            : [$"{OrderByColumn} {(OrderByDirectionDesc ? "desc" : "asc")}"];

    public bool Registered { get; private set; }


    public bool IsEditingRow { get; private set; }
    public bool CanAddRow => Create != null && Response?.CanCreate == true && !IsLoading && !IsEditingRow && !Items.Any(item => item.NewModelFlag);

    public bool CanSaveRow(ItemDataSource<T, TKey> item)
        => !IsLoading && !IsEditingRow && (item.NewModelFlag ? Create != null && Response?.CanCreate == true : Update != null && (item.Model is not gAPI.Core.Interfaces.ICrudEntity entity || entity.CanUpdate));

    public bool CanDeleteRow(ItemDataSource<T, TKey> item)
        => !IsLoading && !IsEditingRow && (item.NewModelFlag || Delete != null && (item.Model is not gAPI.Core.Interfaces.ICrudEntity entity || entity.CanDelete));

    public void AddRow()
    {
        if (!CanAddRow)
            return;

        var item = new ItemDataSource<T, TKey>(x => GetPrimaryKey(x),
            AfterSaveAction, AfterCancelAction, Create, Read, Update, Delete, FileUpdate, FileDelete);
        item.NewModel();
        if (item.Model != null)
            SetForeignKey?.Invoke(item.Model);
        Items.Insert(0, item);
        StateHasChanged();
    }

    public async Task SaveRowAsync(ItemDataSource<T, TKey> item)
    {
        if (!Items.Contains(item) || !CanSaveRow(item))
            return;

        IsEditingRow = true;
        var wasNew = item.NewModelFlag;
        try
        {
            await HandleValidSubmit(item);
            if (wasNew && item.StatusResponse?.Success == true)
                await ReloadRowsAsync();
        }
        catch
        {
            if (item.StatusResponse?.Success != false)
                item.StatusResponse = new BaseResponse { Success = false };
        }
        finally
        {
            IsEditingRow = false;
            StateHasChanged();
        }
    }

    public async Task DeleteRowAsync(ItemDataSource<T, TKey> item)
    {
        if (!Items.Contains(item) || !CanDeleteRow(item))
            return;

        IsEditingRow = true;
        try
        {
            if (item.NewModelFlag)
            {
                Items.Remove(item);
                item.Cancel();
                await item.DisposeAsync();
            }
            else
            {
                await item.HandleDelete();
                if (item.StatusResponse?.Success == true)
                    await ReloadRowsAsync();
            }
        }
        catch
        {
            if (item.StatusResponse?.Success != false)
                item.StatusResponse = new BaseResponse { Success = false };
        }
        finally
        {
            IsEditingRow = false;
            StateHasChanged();
        }
    }

    private async Task ReloadRowsAsync()
    {
        var previous = Items.ToArray();
        Items.Clear();
        HasMore = true;
        foreach (var item in previous)
            await item.DisposeAsync();
        await LoadMoreAsync();
    }

    public async Task InitialiseAsync()
    {
        try
        {
            //await RegisterAsync();
            await LoadMoreAsync();
        }
        catch
        {
            Response = new BaseListResponseT<T>()
            {
                Error = BaseResponseErrorEnum.ErrorInApp
            };
        }
    }

    public async Task AfterRenderAsync()
    {
        if (!HasMore)
        {
            await UnRegisterAsync();
            Registered = false;
            return;
        }

        // Register only the current sentinel; JavaScript reuses an existing observer.
        Registered = await RegisterAsync();
        if (Registered)
            await EnsureVisibleAsync();
    }

    private async Task<bool> RegisterAsync()
    {
        DotNetRef ??= DotNetObjectReference.Create(this);
        try
        {
            await JS.InvokeVoidAsync("intersectionObserver.register", DotNetRef, SentinelId);
            IsRegistrated = true;
            return true;
        }
        catch (JSDisconnectedException)
        {
            IsRegistrated = false;
            return false;
        }
    }

    public Task OnHandleFileSelected(ItemDataSource<T, TKey> item, InputFileChangeEventArgs e)
        => item.HandleFileSelected(e);

    public Task OnHandleFileSelected(ItemDataSource<T, TKey> item, InputFileChangeEventArgs e, int maxUploadBytes)
        => item.HandleFileSelected(e, maxUploadBytes);
    public void OnCancelFileSelected(ItemDataSource<T, TKey> item)
    {
        item.CancelFileSelected();
    }
    public void OnHandleFileRemoved(ItemDataSource<T, TKey> item)
    {
        item.HandleFileRemoved();
    }
    public async Task HandleValidSubmit(ItemDataSource<T, TKey> item)
    {
        if (SetForeignKey != null) // SetForeignKey is optional
        {
            if (item.Model == null)
                throw new Exception("Model cannot be null.");
            SetForeignKey(item.Model);
        }
        await item.HandleValidSubmit();
    }
    private string? ActiveDropdownId;
    public bool IsDropdownOpen(string? id) => ShowDropdown && ActiveDropdownId == id;
    public void ToggleDropdown(string? id)
    {
        ShowDropdown = !IsDropdownOpen(id);
        ActiveDropdownId = ShowDropdown ? id : null;
    }

    public void ToggleDropdown()
    {
        ShowDropdown = !ShowDropdown;
    }
    public async Task CloseDropdown(ItemDataSource<T, TKey>? item)
    {
        if (item != null)
        {
            // Plaats gekozen item bovenaan
            Items.Remove(item);
            Items.Insert(0, item);
        }

        ShowDropdown = false;
        ActiveDropdownId = null;
        await UnRegisterAsync();
    }
    //public async Task OrderByChanged(ChangeEventArgs e)
    //{
    //    OrderByColumn = e.Value?.ToString() ?? "";
    //    Items.Clear();
    //    await LoadMoreAsync();
    //}
    //public async Task OrderByDirectionChanged(ChangeEventArgs e)
    //{
    //    OrderByDirectionDesc = Convert.ToBoolean(e.Value);
    //    Items.Clear();
    //    await LoadMoreAsync();
    //}
    //public async Task OrderByColumnClicked(string columnName)
    //{
    //    if (OrderByColumn != columnName)
    //    {
    //        OrderByColumn = columnName;
    //        OrderByDirectionDesc = false;
    //    }
    //    else if (!OrderByDirectionDesc)
    //    {
    //        OrderByDirectionDesc = true;
    //    }
    //    else
    //    {
    //        OrderByColumn = "";
    //    }
    //    Items.Clear();
    //    await LoadMoreAsync();
    //}

    [JSInvokable]
    public async Task OnIntersect()
    {
        if (!IsLoading && !IsEditingRow && HasMore)
            await LoadMoreAsync();
    }

    private async Task EnsureVisibleAsync()
    {
        if (DotNetRef != null)
        {
            try
            {
                await JS.InvokeVoidAsync("intersectionObserver.ensureVisible", DotNetRef, SentinelId);
            }
            catch (JSDisconnectedException)
            {
                IsRegistrated = false;
                Registered = false;
            }
        }
    }

    private async Task UnRegisterAsync()
    {
        if (IsRegistrated)
        {
            try
            {
                await JS.InvokeVoidAsync("intersectionObserver.unregister", SentinelId);
            }
            catch (JSDisconnectedException)
            {
                // No interop calls can be sent after the Blazor circuit disconnects.
            }
            finally
            {
                IsRegistrated = false;
            }
        }
    }
    private async Task LoadMoreAsync()
    {
        // 🎯 FIX 1: Eerst controleren, dan pas tokens muteren!
        // Als we al laden of er is geen data meer, direct de methode verlaten.
        if (IsLoading || !HasMore)
            return;

        IsLoading = true;
        StateHasChanged(); // Zorg dat de UI (zoals een spinner) direct weet dat we laden

        LoadCts?.Cancel();
        LoadCts = new CancellationTokenSource();
        var ct = LoadCts.Token;

        try
        {
            var newItems = ListItems(Items.Count(item => !item.NewModelFlag), Take, OrderBy, ct);
            var count = 0;

            await foreach (var item in newItems.WithCancellation(ct))
            {
                Items.Add(item);
                count++;
            }

            // Als we minder items terugkrijgen dan we vroegen, is de koek op
            HasMore = count >= Take;
        }
        catch (OperationCanceledException)
        {
            // Netjes opgevangen als er tussentijds geannuleerd werd (bijv. door snel her-ordenen)
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Fout tijdens infinite scroll: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            StateHasChanged();
        }
    }

    private async IAsyncEnumerable<ItemDataSource<T, TKey>> ListItems(int? skip, int? take, string[]? orderBy, [EnumeratorCancellation] CancellationToken ct)
    {
        Response = await List(skip, take, orderBy, ct);
        StatusResponse = Response;
        if (Response?.Response == null)
        {
            yield break;
        }

        foreach (var item in Response.Response)
        {
            ct.ThrowIfCancellationRequested();
            yield return new ItemDataSource<T, TKey>(
                GetPrimaryKey: a => GetPrimaryKey(a),
                AfterSaveAction,
                AfterCancelAction,
                Create,
                Read,
                Update,
                Delete,
                FileUpdate,
                FileDelete)
            {
                Response = new BaseResponseT<T> { Response = item }
            };
        }
    }

    public async ValueTask DisposeAsync()
    {
        await UnRegisterAsync();
        if (LoadCts != null)
        {
            await LoadCts.CancelAsync();
            LoadCts.Dispose();
        }
        await Cts.CancelAsync();
        Cts.Dispose();
        GC.SuppressFinalize(this);
    }

    // 🎯 Voeg deze handige reset-methode toe om de state correct klaar te zetten voor de nieuwe sortering
    private void ResetForReorder()
    {
        Items.Clear();
        HasMore = true; // CRUCIAL: Zorg dat LoadMoreAsync weer data mag ophalen!
    }

    public async Task OrderByChanged(ChangeEventArgs e)
    {
        OrderByColumn = e.Value?.ToString() ?? "";
        ResetForReorder(); // <-- Gebruik de reset helper
        await LoadMoreAsync();
    }

    public async Task OrderByDirectionChanged(ChangeEventArgs e)
    {
        OrderByDirectionDesc = Convert.ToBoolean(e.Value);
        ResetForReorder(); // <-- Gebruik de reset helper
        await LoadMoreAsync();
    }

    public async Task OrderByColumnClicked(string columnName)
    {
        if (OrderByColumn != columnName)
        {
            OrderByColumn = columnName;
            OrderByDirectionDesc = false;
        }
        else if (!OrderByDirectionDesc)
        {
            OrderByDirectionDesc = true;
        }
        else
        {
            OrderByColumn = "";
        }

        ResetForReorder(); // <-- Gebruik de reset helper
        await LoadMoreAsync();
    }


}