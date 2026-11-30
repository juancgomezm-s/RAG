using Rag.Inference.OmniIk;

namespace Rag.Web;

internal sealed class OmniIkRuntimeMaintenance(OmniIkRuntimeLifetime lifetime, ILogger<OmniIkRuntimeMaintenance> logger)
    : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try { Log(await lifetime.StopIdleAsync(IdleTimeout, stoppingToken).ConfigureAwait(false)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OmniIkRuntimeConflictException)
            {
                logger.LogWarning(ex, "No se pudo comprobar el cierre de un proceso propio de OmniIk");
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        try { Log(await lifetime.ShutdownAsync(cancellationToken).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Terminó el plazo de cierre ordenado de OmniIk");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OmniIkRuntimeConflictException)
        {
            logger.LogWarning(ex, "No se pudo comprobar el cierre de un proceso propio de OmniIk");
        }
    }

    private void Log(IReadOnlyList<OmniIkShutdownResult> results)
    {
        foreach (var result in results)
        {
            if (result.Stopped)
                logger.LogInformation("Cierre de OmniIk {ProcessId}: {Status}", result.ProcessId, result.Status);
            else if (result.Status != OmniIkShutdownStatus.RejectedOtherLeases)
                logger.LogWarning("Cierre de OmniIk {ProcessId}: {Status}. {Reason}", result.ProcessId, result.Status, result.Reason);
        }
    }
}
