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

public sealed record DashboardView(
    List<DerivedItem> Items,
    List<DerivedItem> Archived,
    List<DerivedItem> Visible,
    Summary Summary,
    List<MonthlySpend> Spend,
    MonthToPay ToPay);

/// <summary>Fornecedor já usado: nome como foi digitado, último link de pagamento e categoria.</summary>
public sealed record ProviderHint(string Name, string PaymentUrl, string Category);

public sealed record PaidResult(string Name, DateOnly NextDue, Func<Task> Undo);

/// <summary>
/// Estado da aplicação.
/// Fonte da verdade: Firestore (login Google obrigatório), sincronizado entre aparelhos.
/// Cache local: localStorage — o app abre na hora e funciona offline. Sair da conta apaga o cache.
/// </summary>
public sealed class AppState(RenovaJs js, RatesService rates)
{
    private const string StorageKey = "renova:data";
    private const string LastSyncKey = "renova:lastSync";

    private CancellationTokenSource? _cloudCts;
    private DotNetObjectReference<AppState>? _callbacks;

    /// <summary>UpdatedAt (ticks UTC) da última versão em comum com a nuvem.</summary>
    private long? _lastSync;

    private bool _accessListLoaded;
    private bool _ratesChecked;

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

    // Depois de entrar, sem nada salvo no aparelho (ex.: logo após sair e entrar de novo), a tela
    // espera o primeiro retorno da nuvem em vez de mostrar o painel vazio por um instante.
    private bool _cloudAnswered;
    private int _authGeneration;
    private static readonly TimeSpan CloudWaitLimit = TimeSpan.FromSeconds(8);

    /// <summary>Conectado e aprovado, sem dados locais, esperando os dados da nuvem.</summary>
    public bool WaitingCloudData =>
        CloudEmail is not null
        && (IsAdmin || Access == AccessStatus.Approved)
        && !_cloudAnswered
        && Data.Items.Count == 0 && Data.Payments.Count == 0;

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
        var archived = Rules.DeriveArchived(Data, today);
        var q = Query.Trim();
        var source = Filter == "archived" ? archived : items;
        var visible = source
            .Where(i => Filter is "all" or "archived" || i.CategoryInfo.Key == Filter)
            .Where(i => q.Length == 0
                || i.Item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.Item.Provider.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new DashboardView(items, archived, visible, Rules.Summarize(items), Rules.SpendByMonth(Data, today),
            Rules.ToPayThisMonth(Data, today));
    }

    /// <summary>Fornecedores distintos já cadastrados (inclui arquivados), do mais usado ao menos usado.</summary>
    public IReadOnlyList<ProviderHint> ProviderHints() =>
        Data.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Provider))
            .GroupBy(i => i.Provider.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g =>
            {
                var latest = g.OrderByDescending(i => i.UpdatedAt).First();
                var url = g.OrderByDescending(i => i.UpdatedAt).Select(i => i.PaymentUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? "";
                return new ProviderHint(latest.Provider.Trim(), url, latest.Category);
            })
            .ToList();

    /// <summary>Pessoas distintas já usadas em "Com quem" / "Quem paga", da mais usada à menos usada.</summary>
    public IReadOnlyList<string> PeopleHints() =>
        Data.Items
            .Where(i => i.Share != ShareMode.Mine && !string.IsNullOrWhiteSpace(i.SharedWith))
            .GroupBy(i => i.SharedWith.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.OrderByDescending(i => i.UpdatedAt).First().SharedWith.Trim())
            .ToList();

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
        if (index >= 0)
        {
            DataOps.RecordPriceChange(d.Items[index], item, Rules.Today());
            d.Items[index] = item;
        }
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
            MyShare = item.MyShare,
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

    public Task SetRatesAsync(decimal usd, decimal eur, DateOnly? quoteDate = null) => CommitAsync(d =>
    {
        d.Settings.Rates["USD"] = usd;
        d.Settings.Rates["EUR"] = eur;
        d.Settings.RatesUpdatedAt = quoteDate ?? Rules.Today();
    });

    /// <summary>Atualiza as cotações uma vez por dia, sozinho, depois que os dados estão em dia com a nuvem.</summary>
    private async Task RefreshRatesIfStaleAsync()
    {
        if (_ratesChecked) return;
        _ratesChecked = true;
        if (Data.Settings.RatesUpdatedAt is { } last && last >= Rules.Today()) return;

        var quote = await rates.FetchAsync();
        if (quote is null) return;
        var date = DateOnly.TryParse(quote.Date, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : Rules.Today();
        await SetRatesAsync(Math.Round(quote.Usd, 4), Math.Round(quote.Eur, 4), Rules.Today() > date ? Rules.Today() : date);
    }

    // ------------------------------------------------------------ categorias

    public int CategoryUsage(string id) => DataOps.CategoryUsage(Data, id);

    /// <summary>null = criada; senão, o motivo.</summary>
    public async Task<string?> AddCategoryAsync(string label, string color)
    {
        label = label.Trim();
        if (label.Length == 0) return "Dê um nome para a categoria.";
        if (label.Length > 30) return "Use até 30 caracteres.";
        if (Data.Categories.Any(c => string.Equals(c.Label, label, StringComparison.CurrentCultureIgnoreCase)))
            return "Já existe uma categoria com esse nome.";
        await CommitAsync(d => DataOps.AddCategory(d, label, color));
        return null;
    }

    /// <summary>null = excluída; senão, o motivo.</summary>
    public async Task<string?> RemoveCategoryAsync(string id)
    {
        var usage = CategoryUsage(id);
        if (usage > 0) return usage == 1 ? "Está em uso por 1 item." : $"Está em uso por {usage} itens.";
        await CommitAsync(d => DataOps.RemoveCategory(d, id));
        if (Filter == id) Filter = "all";
        return null;
    }

    /// <summary>Arquiva (some do painel e dos totais) ou reativa um item.</summary>
    public Task SetArchivedAsync(string id, bool archived) => CommitAsync(d =>
    {
        var item = d.Items.Find(i => i.Id == id);
        if (item is null) return;
        item.Archived = archived;
        item.UpdatedAt = DateTimeOffset.UtcNow;
    });

    /// <summary>Altera valor e data de um pagamento. null = ok; senão, o motivo.</summary>
    public async Task<string?> UpdatePaymentAsync(string paymentId, DateOnly date, decimal amount)
    {
        if (amount < 0) return "Valor inválido.";
        var ok = false;
        await CommitAsync(d => ok = DataOps.UpdatePayment(d, paymentId, date, amount));
        return ok ? null : "Pagamento não encontrado.";
    }

    /// <summary>Exclui um pagamento do histórico (voltando o vencimento, se foi o último).</summary>
    public async Task<RemovePaymentResult> RemovePaymentAsync(string paymentId)
    {
        RemovePaymentResult result = new(false, false, null);
        await CommitAsync(d => result = DataOps.RemovePayment(d, paymentId));
        return result;
    }

    // ------------------------------------------------------------ backup

    public string ExportJson() => DataSerializer.Serialize(Data);

    /// <summary>Restaura um backup (substitui tudo) e envia para a nuvem. null = ok; senão, o erro.</summary>
    public async Task<string?> RestoreAsync(string json)
    {
        var res = DataSerializer.Parse(json);
        if (!res.Ok) return "Backup inválido: " + string.Join(" ", res.Errors.Take(2));
        var data = res.Data!;
        data.UpdatedAt = DateTimeOffset.UtcNow; // vira a versão mais nova, em todos os aparelhos
        await ReplaceAllAsync(data);
        return null;
    }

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
        _cloudAnswered = false;
        var generation = ++_authGeneration;
        if (email is not null)
        {
            // sem internet a nuvem pode demorar a responder: não prende a tela de carregamento
            _ = Task.Delay(CloudWaitLimit).ContinueWith(_ =>
            {
                if (generation != _authGeneration || _cloudAnswered) return;
                _cloudAnswered = true;
                Notify();
            }, TaskScheduler.Current);
        }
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
        _cloudAnswered = true;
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
        _cloudAnswered = true;
        var localHasData = Data.Items.Count > 0 || Data.Payments.Count > 0;

        if (json is null)
        {
            // primeira vez nesta conta: sobe o que tiver aqui
            if (localHasData) ScheduleCloudSave();
            else CloudStatus = CloudStatus.Synced;
            Notify();
            _ = RefreshRatesIfStaleAsync();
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
        switch (SyncPlanner.Decide(Data, cloud, _lastSync))
        {
            case SyncAction.InSync:
                await SetLastSyncAsync(cloud.UpdatedAt);
                if (_cloudCts is null || _cloudCts.IsCancellationRequested) CloudStatus = CloudStatus.Synced;
                break;
            case SyncAction.TakeCloud:
                Data = cloud;
                await PersistLocalAsync();
                await SetLastSyncAsync(cloud.UpdatedAt);
                CloudStatus = CloudStatus.Synced;
                break;
            case SyncAction.Merge:
                Data = DataOps.Merge(Data, cloud);
                Data.UpdatedAt = DateTimeOffset.UtcNow;
                await PersistLocalAsync();
                ScheduleCloudSave();
                break;
            default:
                ScheduleCloudSave();
                break;
        }

        Notify();
        if (CloudStatus == CloudStatus.Synced) _ = RefreshRatesIfStaleAsync();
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
