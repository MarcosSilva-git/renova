using Microsoft.JSInterop;

namespace Renova.Web.Services;

/// <summary>Ponte tipada para wwwroot/js/renova.js. Só troca valores simples com o JS.</summary>
public sealed class RenovaJs(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module =>
        _module ??= js.InvokeAsync<IJSObjectReference>("import", "./js/renova.js").AsTask();

    private async ValueTask<T> Call<T>(string fn, params object?[] args) =>
        await (await Module).InvokeAsync<T>(fn, args);

    private async ValueTask Call(string fn, params object?[] args) =>
        await (await Module).InvokeVoidAsync(fn, args);

    public ValueTask<string?> StorageGetAsync(string key) => Call<string?>("storageGet", key);
    public ValueTask<bool> StorageSetAsync(string key, string value) => Call<bool>("storageSet", key, value);

    public ValueTask<bool> FsSupportedAsync() => Call<bool>("fsSupported");
    public ValueTask<string> InitFileAsync() => Call<string>("initFile");
    public ValueTask<string?> FileNameAsync() => Call<string?>("fileName");
    public ValueTask<string?> ReadFileAsync() => Call<string?>("readFile");
    public ValueTask<bool> ReconnectFileAsync() => Call<bool>("reconnectFile");
    public ValueTask<string> CreateFileAsync(string json) => Call<string>("createFile", json);
    public ValueTask<string?> PickFileAsync() => Call<string?>("pickFile");
    public ValueTask<string?> AdoptPendingAsync() => Call<string?>("adoptPending");
    public ValueTask DiscardPendingAsync() => Call("discardPending");
    public ValueTask UnlinkFileAsync() => Call("unlinkFile");
    public ValueTask<string> WriteFileAsync(string json) => Call<string>("writeFile", json);

    public ValueTask DownloadAsync(string name, string json) => Call("download", name, json);
    public ValueTask RegisterShortcutsAsync() => Call("registerShortcuts");
    public ValueTask<bool> ConfirmAsync(string message) => js.InvokeAsync<bool>("confirm", message);

    public async ValueTask DisposeAsync()
    {
        if (_module is { IsCompletedSuccessfully: true })
        {
            try { await (await _module).DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}
