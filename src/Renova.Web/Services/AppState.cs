using Renova.Core;
using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Web.Services;

public enum FileStatus { None, Saved, Saving, Permission, Error, Unsupported }

public sealed record DashboardView(List<DerivedItem> Items, List<DerivedItem> Visible, Summary Summary);

public sealed record PaidResult(string Name, DateOnly NextDue, Func<Task> Undo);

/// <summary>
/// Estado da aplicação. Fonte imediata: localStorage. Espelho durável: arquivo .json vinculado.
/// </summary>
public sealed class AppState(RenovaJs js)
{
    private const string StorageKey = "renova:data";
    private CancellationTokenSource? _writeCts;

    public RenovaData Data { get; private set; } = RenovaData.Empty();
    public bool Loaded { get; private set; }

    public string Query { get; private set; } = "";
    public string Filter { get; private set; } = "all";

    public bool FileSupported { get; private set; }
    public FileStatus FileStatus { get; private set; } = FileStatus.None;
    public string? FileName { get; private set; }

    public event Action? Changed;
    private void Notify() => Changed?.Invoke();

    // ------------------------------------------------------------ início

    public async Task<string?> InitializeAsync()
    {
        var local = await js.StorageGetAsync(StorageKey);
        if (local is not null)
        {
            var parsed = DataSerializer.Parse(local);
            if (parsed.Ok) Data = parsed.Data!;
        }

        FileSupported = await js.FsSupportedAsync();
        FileStatus = ParseStatus(await js.InitFileAsync());
        string? error = null;
        if (FileStatus is FileStatus.Saved or FileStatus.Permission) FileName = await js.FileNameAsync();
        if (FileStatus == FileStatus.Saved)
        {
            var text = await js.ReadFileAsync();
            if (text is not null) error = await ReconcileAsync(text);
        }

        await js.RegisterShortcutsAsync();
        Loaded = true;
        Notify();
        return error;
    }

    /// <summary>Com um arquivo vinculado, fica com a versão mais recente (navegador × arquivo).</summary>
    private async Task<string?> ReconcileAsync(string text)
    {
        var res = DataSerializer.Parse(text);
        if (!res.Ok) return "O arquivo vinculado é inválido: " + res.Errors[0];

        var fileNewer = (res.Data!.UpdatedAt ?? DateTimeOffset.MinValue) >= (Data.UpdatedAt ?? DateTimeOffset.MinValue);
        if (Data.Items.Count == 0 || fileNewer) await ReplaceAllAsync(res.Data, writeFile: false);
        else ScheduleWrite(DataSerializer.Serialize(Data)); // o navegador tem algo mais novo
        return null;
    }

    // ------------------------------------------------------------ leitura

    public DashboardView BuildView(DateOnly today)
    {
        var items = Rules.DeriveAll(Data, today);
        var q = Query.Trim();
        var visible = items
            .Where(i => Filter == "all" || i.CategoryInfo.Key == Filter)
            .Where(i => q.Length == 0
                || i.Item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.Item.Provider.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new DashboardView(items, visible, Rules.Summarize(items));
    }

    public void SetQuery(string query) { Query = query; Notify(); }
    public void SetFilter(string filter) { Filter = filter; Notify(); }

    // ------------------------------------------------------------ escrita

    public async Task CommitAsync(Action<RenovaData> mutate)
    {
        mutate(Data);
        Data.UpdatedAt = DateTimeOffset.UtcNow;
        await PersistAsync(writeFile: true);
        Notify();
    }

    public async Task ReplaceAllAsync(RenovaData next, bool writeFile = true)
    {
        Data = next;
        Data.UpdatedAt ??= DateTimeOffset.UtcNow;
        await PersistAsync(writeFile);
        Notify();
    }

    private async Task PersistAsync(bool writeFile)
    {
        var json = DataSerializer.Serialize(Data);
        await js.StorageSetAsync(StorageKey, json);
        if (writeFile) ScheduleWrite(json);
    }

    private void ScheduleWrite(string json)
    {
        if (FileStatus is FileStatus.None or FileStatus.Unsupported or FileStatus.Permission) return;
        _writeCts?.Cancel();
        var cts = _writeCts = new CancellationTokenSource();
        FileStatus = FileStatus.Saving;
        _ = WriteLaterAsync(json, cts.Token);
    }

    private async Task WriteLaterAsync(string json, CancellationToken ct)
    {
        try { await Task.Delay(400, ct); }
        catch (TaskCanceledException) { return; }
        FileStatus = ParseStatus(await js.WriteFileAsync(json));
        Notify();
    }

    // ------------------------------------------------------------ itens

    public Task SaveItemAsync(Item item) => CommitAsync(d =>
    {
        item.UpdatedAt = DateTimeOffset.UtcNow;
        var index = d.Items.FindIndex(i => i.Id == item.Id);
        if (index >= 0) d.Items[index] = item;
        else
        {
            item.Id = DataSerializer.NewId();
            item.CreatedAt = item.UpdatedAt;
            d.Items.Add(item);
        }
    });

    /// <summary>Remove e devolve uma ação para desfazer.</summary>
    public async Task<Func<Task>?> DeleteItemAsync(string id)
    {
        var item = Data.Items.Find(i => i.Id == id);
        if (item is null) return null;
        await CommitAsync(d => d.Items.RemoveAll(i => i.Id == id));
        return () => CommitAsync(d => d.Items.Add(item));
    }

    /// <summary>Registra o pagamento e avança o vencimento um ciclo.</summary>
    public async Task<PaidResult?> MarkPaidAsync(string id, DateOnly today)
    {
        var item = Data.Items.Find(i => i.Id == id);
        if (item is null) return null;

        var previousDue = item.NextDue;
        var payment = new Payment
        {
            Id = DataSerializer.NewId(),
            ItemId = item.Id,
            ItemName = item.Name,
            Date = today,
            DueDate = previousDue,
            Amount = item.Amount,
            Currency = item.Currency,
        };

        await CommitAsync(d =>
        {
            item.NextDue = Rules.NextDue(item.NextDue, item.Cycle);
            item.UpdatedAt = DateTimeOffset.UtcNow;
            d.Payments.Insert(0, payment);
        });

        return new PaidResult(item.Name, item.NextDue, () => CommitAsync(d =>
        {
            item.NextDue = previousDue;
            item.UpdatedAt = DateTimeOffset.UtcNow;
            d.Payments.RemoveAll(p => p.Id == payment.Id);
        }));
    }

    public Task SetRatesAsync(decimal usd, decimal eur) => CommitAsync(d =>
    {
        d.Settings.Rates["USD"] = usd;
        d.Settings.Rates["EUR"] = eur;
    });

    public async Task WipeAsync()
    {
        await UnlinkFileAsync();
        await ReplaceAllAsync(RenovaData.Empty(), writeFile: false);
    }

    // ------------------------------------------------------------ arquivo

    /// <summary>'saved' | 'aborted' | 'error' | 'permission'</summary>
    public async Task<string> CreateFileAsync()
    {
        var result = await js.CreateFileAsync(DataSerializer.Serialize(Data));
        if (result != "aborted")
        {
            FileStatus = ParseStatus(result);
            FileName = await js.FileNameAsync();
            Notify();
        }
        return result;
    }

    public ValueTask<string?> PickFileAsync() => js.PickFileAsync();
    public ValueTask DiscardPendingAsync() => js.DiscardPendingAsync();

    /// <summary>Aplica uma importação já validada. Se veio de "Abrir arquivo", vincula aquele arquivo.</summary>
    public async Task ApplyImportAsync(RenovaData incoming, bool merge, bool fromPicker)
    {
        if (fromPicker)
        {
            FileName = await js.AdoptPendingAsync();
            FileStatus = FileStatus.Saved;
        }

        if (merge)
        {
            Data = DataOps.Merge(Data, incoming);
            await CommitAsync(_ => { });
        }
        else
        {
            await ReplaceAllAsync(incoming);
        }
    }

    public async Task<string?> ReconnectAsync()
    {
        if (!await js.ReconnectFileAsync()) return "Permissão negada. Os dados continuam salvos no navegador.";
        FileStatus = FileStatus.Saved;
        var text = await js.ReadFileAsync();
        var error = text is null ? null : await ReconcileAsync(text);
        Notify();
        return error;
    }

    public async Task UnlinkFileAsync()
    {
        _writeCts?.Cancel();
        await js.UnlinkFileAsync();
        FileName = null;
        FileStatus = FileSupported ? FileStatus.None : FileStatus.Unsupported;
        Notify();
    }

    public ValueTask ExportAsync(DateOnly today) =>
        js.DownloadAsync($"renova-{today:yyyy-MM-dd}.json", DataSerializer.Serialize(Data));

    private static FileStatus ParseStatus(string status) => status switch
    {
        "saved" => FileStatus.Saved,
        "permission" => FileStatus.Permission,
        "error" => FileStatus.Error,
        "unsupported" => FileStatus.Unsupported,
        _ => FileStatus.None,
    };
}
