using Renova.Core.Models;

namespace Renova.Core.Domain;

public enum SyncAction
{
    /// <summary>Local e nuvem são a mesma versão.</summary>
    InSync,

    /// <summary>Só a nuvem mudou desde a última versão em comum: adota a nuvem.</summary>
    TakeCloud,

    /// <summary>Só este aparelho mudou: envia para a nuvem.</summary>
    Upload,

    /// <summary>Os dois mudaram (ex.: edição offline): mescla por item e envia.</summary>
    Merge,
}

/// <summary>Decide o que fazer quando chega uma versão da nuvem. Puro, para ser testado.</summary>
public static class SyncPlanner
{
    /// <param name="lastSync">UpdatedAt (ticks UTC) da última versão que local e nuvem tinham em comum.</param>
    public static SyncAction Decide(RenovaData local, RenovaData cloud, long? lastSync)
    {
        var cloudTicks = cloud.UpdatedAt?.UtcTicks;
        var localTicks = local.UpdatedAt?.UtcTicks;
        if (cloudTicks == localTicks) return SyncAction.InSync;

        var localHasData = local.Items.Count > 0 || local.Payments.Count > 0;
        var cloudChanged = cloudTicks != lastSync;
        var localChanged = localHasData && localTicks != lastSync;

        if (cloudChanged && localChanged) return SyncAction.Merge;
        if (cloudChanged) return SyncAction.TakeCloud;
        return SyncAction.Upload;
    }
}
