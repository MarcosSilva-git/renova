using System.Text.Json;
using Microsoft.JSInterop;
using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Web.Services;

public enum CloudStatus { Unavailable, Connecting, SignedOut, Syncing, Synced, Error }

/// <summary>Situação da conta conectada: o admin sempre é Approved; os outros dependem da aprovação.</summary>
public enum AccessStatus { Unknown, Pending, Approved, Blocked }

public sealed record AccessRequest(string Uid, string Email, string Name, string Photo, AccessStatus Status, DateTimeOffset? RequestedAt);

public sealed record DashboardView(List<DerivedItem> Items, List<DerivedItem> Visible, Summary Summary);

public sealed record PaidResult(string Name, DateOnly NextDue, Func<Task> Undo);

/// <summary>
/// Estado da aplicação.
/// Fonte da verdade: Firestore (login Google obrigatório), sincronizado entre aparelhos.
/// Cache local: localStorage — o app abre na hora e funciona offline. Sair da conta apaga o cache.
/// </summary>
public sealed class AppState(RenovaJs js)
{
    private const string StorageKey = "renova:data";
    private const string LastSyncKey = "renova:lastSync";

    private CancellationTokenSource? _cloudCts;
    private DotNetObjectReference<AppState>? _callbacks;

    /// <summary>UpdatedAt (ticks UTC) da última versão em comum com a nuvem.</summary>
    private long? _lastSync;

    private bool _accessListLoaded;

    public RenovaData Data { get; private set; } = RenovaData.Empty();
    public bool Loaded { get; private set; }

    public string Query { get; private set; } = "";
    public string Filter { get; private set; } = "all";

    public CloudStatus CloudStatus { get; private set; } = CloudStatus.Connecting;
    public string? CloudEmail { get; private set; }
    public string? CloudError { get; private set; }

    public bool IsAdmin { get; private set; }
    public AccessStatus Access { get; private set; } = AccessStatus.Unknown;

    /// <summary>Pedidos de acesso (só preenchido para o administrador).</summary>
    public IReadOnlyList<AccessRequest> AccessRequests { get; private set; } = [];
    public int PendingRequests => AccessRequests.Count(r => r.Status == AccessStatus.Pending);

    /// <summary>Disparado quando chega um pedido de acesso novo (para avisar o admin).</summary>
    public event Action<AccessRequest>? NewAccessRequest;

    public event Action? Changed;
    private void Notify() => Changed?.Invoke();

    // ------------------------------------------------------------ início

    public async Task InitializeAsync()
    {
        var local = await js.StorageGetAsync(StorageKey);
        if (local is not null)
        {
            var parsed = DataSerializer.Parse(local);
            if (parsed.Ok) Data = parsed.Data!;
        }

        var raw = await js.StorageGetAsync(LastSyncKey);
        _lastSync = long.TryParse(raw, out var ticks) ? ticks : null;

        await js.RegisterShortcutsAsync();
        Loaded = true;
        Notify();

        _callbacks = DotNetObjectReference.Create(this);
        if (!await js.CloudInitAsync(_callbacks))
        {
            CloudStatus = CloudStatus.Unavailable;
            Notify();
        }
        // se deu certo, OnAuthChanged chega logo em seguida com o estado do login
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
        await PersistLocalAsync();
        ScheduleCloudSave();
        Notify();
    }

    public async Task ReplaceAllAsync(RenovaData next, bool pushCloud = true)
    {
        Data = next;
        Data.UpdatedAt ??= DateTimeOffset.UtcNow;
        await PersistLocalAsync();
        if (pushCloud) ScheduleCloudSave();
        Notify();
    }

    private async Task PersistLocalAsync() =>
        await js.StorageSetAsync(StorageKey, DataSerializer.Serialize(Data));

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

    // ------------------------------------------------------------ nuvem (Firebase)

    /// <summary>null = ok; senão, mensagem para o usuário.</summary>
    public async Task<string?> SignInAsync()
    {
        CloudError = null;
        var result = await js.CloudSignInAsync();
        return result switch
        {
            null or "cancelado" => null,
            "indisponivel" => "Não foi possível carregar o Firebase. Verifique a conexão.",
            "auth/unauthorized-domain" => "Este domínio não está autorizado no Firebase (Authentication → Configurações → Domínios autorizados).",
            "auth/network-request-failed" => "Sem conexão com a internet.",
            _ => $"Não foi possível entrar ({result}).",
        };
    }

    /// <summary>Sai da conta e apaga a cópia deste navegador. Os dados continuam na nuvem.</summary>
    public async Task SignOutAsync()
    {
        _cloudCts?.Cancel();
        await js.CloudSignOutAsync();
        await SetLastSyncAsync(null);
        await ReplaceAllAsync(RenovaData.Empty(), pushCloud: false);
    }

    [JSInvokable]
    public async Task OnAuthChanged(string? email, bool isAdmin)
    {
        CloudEmail = email;
        CloudError = null;
        IsAdmin = isAdmin;
        Access = AccessStatus.Unknown;
        AccessRequests = [];
        _accessListLoaded = false;
        if (email is null)
        {
            _cloudCts?.Cancel();
            await SetLastSyncAsync(null); // a próxima conta conectada começa do zero (mescla)
        }
        CloudStatus = email is null ? CloudStatus.SignedOut : CloudStatus.Syncing;
        Notify();
    }

    [JSInvokable]
    public Task OnAccessChanged(string status)
    {
        Access = ParseAccess(status);
        Notify();
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnAccessList(string json)
    {
        var previous = AccessRequests.Select(r => r.Uid).ToHashSet();
        var list = new List<AccessRequest>();
        using (var doc = JsonDocument.Parse(json))
        {
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var ms = e.GetProperty("requestedAt").GetInt64();
                list.Add(new AccessRequest(
                    e.GetProperty("uid").GetString() ?? "",
                    e.GetProperty("email").GetString() ?? "",
                    e.GetProperty("name").GetString() ?? "",
                    e.GetProperty("photo").GetString() ?? "",
                    ParseAccess(e.GetProperty("status").GetString()),
                    ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null));
            }
        }

        AccessRequests = list.OrderBy(r => r.Status).ThenByDescending(r => r.RequestedAt).ToList();
        var firstLoad = !_accessListLoaded;
        _accessListLoaded = true;
        if (!firstLoad)
        {
            foreach (var r in AccessRequests.Where(r => r.Status == AccessStatus.Pending && !previous.Contains(r.Uid)))
                NewAccessRequest?.Invoke(r);
        }
        Notify();
        return Task.CompletedTask;
    }

    /// <summary>null = ok; senão, mensagem de erro.</summary>
    public async Task<string?> SetAccessAsync(string uid, AccessStatus status)
    {
        var code = await js.AccessSetStatusAsync(uid, status switch
        {
            AccessStatus.Approved => "approved",
            AccessStatus.Blocked => "blocked",
            _ => "pending",
        });
        return code is null ? null : $"Não foi possível alterar o acesso ({code}).";
    }

    public async Task<string?> RemoveAccessAsync(string uid)
    {
        var code = await js.AccessRemoveAsync(uid);
        return code is null ? null : $"Não foi possível remover ({code}).";
    }

    private static AccessStatus ParseAccess(string? status) => status switch
    {
        "approved" => AccessStatus.Approved,
        "blocked" => AccessStatus.Blocked,
        "pending" => AccessStatus.Pending,
        _ => AccessStatus.Unknown,
    };

    [JSInvokable]
    public Task OnCloudError(string code)
    {
        CloudStatus = CloudStatus.Error;
        CloudError = code == "permission-denied"
            ? "Acesso negado pelo Firestore. Confira as regras de segurança."
            : $"Erro de sincronização ({code}).";
        Notify();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Chega a cada mudança no documento da nuvem. Compara com a última versão em comum (_lastSync):
    /// só a nuvem mudou → adota a nuvem; só o local mudou → envia; os dois mudaram → mescla e envia.
    /// </summary>
    [JSInvokable]
    public async Task OnCloudData(string? json)
    {
        var localHasData = Data.Items.Count > 0 || Data.Payments.Count > 0;

        if (json is null)
        {
            // primeira vez nesta conta: sobe o que tiver aqui
            if (localHasData) ScheduleCloudSave();
            else CloudStatus = CloudStatus.Synced;
            Notify();
            return;
        }

        var res = DataSerializer.Parse(json);
        if (!res.Ok)
        {
            CloudStatus = CloudStatus.Error;
            CloudError = "Os dados na nuvem estão inválidos: " + res.Errors[0];
            Notify();
            return;
        }

        var cloud = res.Data!;
        var cloudTicks = cloud.UpdatedAt?.UtcTicks;
        var localTicks = Data.UpdatedAt?.UtcTicks;

        if (cloudTicks == localTicks)
        {
            await SetLastSyncAsync(cloud.UpdatedAt);
            if (_cloudCts is null || _cloudCts.IsCancellationRequested) CloudStatus = CloudStatus.Synced;
            Notify();
            return;
        }

        var cloudChanged = cloudTicks != _lastSync;
        var localChanged = localHasData && localTicks != _lastSync;

        if (cloudChanged && localChanged)
        {
            Data = DataOps.Merge(Data, cloud);
            Data.UpdatedAt = DateTimeOffset.UtcNow;
            await PersistLocalAsync();
            ScheduleCloudSave();
        }
        else if (cloudChanged)
        {
            Data = cloud;
            await PersistLocalAsync();
            await SetLastSyncAsync(cloud.UpdatedAt);
            CloudStatus = CloudStatus.Synced;
        }
        else
        {
            ScheduleCloudSave();
        }

        Notify();
    }

    private void ScheduleCloudSave()
    {
        if (CloudEmail is null) return;
        _cloudCts?.Cancel();
        var cts = _cloudCts = new CancellationTokenSource();
        CloudStatus = CloudStatus.Syncing;
        _ = CloudSaveLaterAsync(cts);
    }

    private async Task CloudSaveLaterAsync(CancellationTokenSource cts)
    {
        try { await Task.Delay(600, cts.Token); }
        catch (TaskCanceledException) { return; }

        var version = Data.UpdatedAt;
        var ok = await js.CloudSaveAsync(DataSerializer.Serialize(Data));
        if (cts.IsCancellationRequested) return; // outra gravação mais nova assumiu

        if (ok)
        {
            await SetLastSyncAsync(version);
            CloudStatus = CloudStatus.Synced;
        }
        else
        {
            CloudStatus = CloudStatus.Error;
            CloudError = "Não foi possível salvar na nuvem.";
        }
        cts.Cancel(); // marca esta gravação como concluída
        Notify();
    }

    private async Task SetLastSyncAsync(DateTimeOffset? version)
    {
        _lastSync = version?.UtcTicks;
        await js.StorageSetAsync(LastSyncKey, _lastSync?.ToString() ?? "");
    }
}
