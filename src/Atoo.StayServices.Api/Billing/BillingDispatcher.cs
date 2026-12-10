using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Billing;

/// <summary>
/// Envoie à la facturation les montants des demandes livrées, par lots,
/// jusqu'à réussir. Chaque demande est verrouillée pendant son envoi
/// (<c>FOR UPDATE SKIP LOCKED</c>) : deux instances du service ne l'envoient
/// pas en même temps, et la facturation ignore de toute façon un renvoi.
/// </summary>
public sealed partial class BillingSender(
    StayServicesDbContext db, IBillingClient billing, IRequestNotifier notifier, TimeProvider clock, ILogger<BillingSender> logger)
{
    public const int BatchSize = 20;

    public async Task<int> SendBatchAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var batch = await db.ServiceRequests.FromSql($"""
            -- xmin : la version de ligne, que SELECT * ne renvoie pas.
            SELECT *, xmin FROM service_request
            WHERE billing_status = 'Pending' AND billing_next_attempt_at <= {now}
            ORDER BY billing_next_attempt_at
            LIMIT {BatchSize}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);

        var changed = new List<ServiceRequest>();
        foreach (var request in batch)
        {
            ChargeResult result;
            try
            {
                result = await billing.ChargeAsync(request.ReservationReference, request.Id, request.Summary(), request.Amount!.Value, ct);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                result = new ChargeResult(ChargeOutcome.Retry, error.GetType().Name);
            }

            var at = clock.GetUtcNow();
            switch (result.Outcome)
            {
                case ChargeOutcome.Billed:
                    request.MarkBilled(at);
                    changed.Add(request);
                    break;
                case ChargeOutcome.FolioClosed:
                    request.MarkBillingStopped(BillingStatus.FolioClosed, result.Detail);
                    changed.Add(request);
                    LogFolioClosed(logger, request.Id, request.ReservationReference);
                    break;
                case ChargeOutcome.Stopped:
                    request.MarkBillingStopped(BillingStatus.NotBilled, result.Detail);
                    changed.Add(request);
                    LogStopped(logger, request.Id, result.Detail);
                    break;
                default:
                    request.MarkBillingRetry(result.Detail, at);
                    LogRetry(logger, request.Id, request.BillingAttempts, result.Detail);
                    break;
            }
        }

        // Même si l'arrêt est demandé : ce qui est parti doit être noté.
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        foreach (var request in changed)
        {
            try
            {
                await notifier.NotifyAsync(request, RequestChange.Billed);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                LogNotifyFailed(logger, error, request.Id);
            }
        }
        return batch.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Demande {RequestId} : le séjour {Reference} est déjà facturé ; la réception doit ajouter le montant.")]
    private static partial void LogFolioClosed(ILogger logger, Guid requestId, string reference);

    [LoggerMessage(Level = LogLevel.Error, Message = "Demande {RequestId} : facturation refusée définitivement ({Detail}).")]
    private static partial void LogStopped(ILogger logger, Guid requestId, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Demande {RequestId} : facturation à réessayer (essai {Attempts}, {Detail}).")]
    private static partial void LogRetry(ILogger logger, Guid requestId, int attempts, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Temps réel non envoyé après facturation de {RequestId}.")]
    private static partial void LogNotifyFailed(ILogger logger, Exception error, Guid requestId);
}

/// <summary>Tourne en arrière-plan : un lot toutes les 5 secondes tant qu'il y a des montants à envoyer.</summary>
public sealed partial class BillingDispatcher(
    IServiceScopeFactory scopes, IBillingClient billing, TimeProvider clock, ILogger<BillingDispatcher> logger) : BackgroundService
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!billing.IsEnabled)
        {
            LogDisabled(logger);
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            var taken = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                taken = await scope.ServiceProvider.GetRequiredService<BillingSender>().SendBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                LogFailed(logger, error.GetType().Name, error.Message);
            }
            if (taken < BillingSender.BatchSize)
            {
                await Task.Delay(PollInterval, clock, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Facturation non configurée (Billing:BaseUrl, ServiceAccount) : les montants livrés restent à envoyer.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Envoi à la facturation interrompu ({Error} : {Detail}) ; nouvel essai dans 5 s.")]
    private static partial void LogFailed(ILogger logger, string error, string detail);
}
