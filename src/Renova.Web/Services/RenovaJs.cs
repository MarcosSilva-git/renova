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

    public ValueTask<bool> CloudInitAsync<T>(DotNetObjectReference<T> callbacks) where T : class => Call<bool>("cloudInit", callbacks);
    public ValueTask<string?> CloudSignInAsync() => Call<string?>("cloudSignIn");
    public ValueTask CloudSignOutAsync() => Call("cloudSignOut");
    public ValueTask<bool> CloudSaveAsync(string json) => Call<bool>("cloudSave", json);
    public ValueTask<string?> AccessSetStatusAsync(string uid, string status) => Call<string?>("accessSetStatus", uid, status);
    public ValueTask<string?> AccessRemoveAsync(string uid) => Call<string?>("accessRemove", uid);

    public ValueTask DownloadAsync(string name, string text) => Call("download", name, text);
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
