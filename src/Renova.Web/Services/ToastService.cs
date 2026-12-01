namespace Renova.Web.Services;

public sealed record Toast(Guid Id, string Message, string? ActionLabel, Func<Task>? Action, bool IsError);

public sealed class ToastService
{
    private readonly List<Toast> _items = [];

    public IReadOnlyList<Toast> Items => _items;
    public event Action? Changed;

    public void Show(string message, string? actionLabel = null, Func<Task>? action = null, bool error = false)
    {
        var toast = new Toast(Guid.NewGuid(), message, actionLabel, action, error);
        _items.Add(toast);
        Changed?.Invoke();
        _ = DismissLaterAsync(toast, action is null ? 3500 : 6000);
    }

    public void Error(string message) => Show(message, error: true);

    public async Task RunActionAsync(Toast toast)
    {
        Dismiss(toast);
        if (toast.Action is not null) await toast.Action();
    }

    public void Dismiss(Toast toast)
    {
        if (_items.Remove(toast)) Changed?.Invoke();
    }

    private async Task DismissLaterAsync(Toast toast, int ms)
    {
        await Task.Delay(ms);
        Dismiss(toast);
    }
}
