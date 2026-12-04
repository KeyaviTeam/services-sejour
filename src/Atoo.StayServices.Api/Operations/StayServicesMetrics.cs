using System.Diagnostics.Metrics;
using Atoo.StayServices.Api.Domain;

namespace Atoo.StayServices.Api.Operations;

/// <summary>
/// Les chiffres métier du service : demandes créées et clôturées, avis
/// donnés, messages reçus, jetons refusés.
/// </summary>
/// <remarks>
/// Des compteurs seulement, sans identifiant de personne, d'hôtel ou de
/// réservation : une métrique sert à voir une tendance, pas à suivre
/// quelqu'un. Les chiffres techniques (requêtes HTTP, durées, connexions
/// temps réel) sont déjà publiés par ASP.NET Core lui-même.
/// </remarks>
public sealed class StayServicesMetrics
{
    public const string MeterName = "Atoo.StayServices";

    private readonly Counter<long> _requestsCreated;
    private readonly Counter<long> _requestsClosed;
    private readonly Counter<long> _feedbackSubmitted;
    private readonly Counter<long> _messages;
    private readonly Counter<long> _tokensRejected;

    public StayServicesMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _requestsCreated = meter.CreateCounter<long>("atoo.stay_requests.created", "{request}", "Demandes envoyées par des voyageurs, par rubrique.");
        _requestsClosed = meter.CreateCounter<long>("atoo.stay_requests.closed", "{request}", "Demandes terminées, refusées ou annulées, par issue.");
        _feedbackSubmitted = meter.CreateCounter<long>("atoo.stay_feedback.submitted", "{feedback}", "Avis donnés ou modifiés.");
        _messages = meter.CreateCounter<long>(
            "atoo.stay_services.messages", "{message}", "Messages RabbitMQ reçus, par type et par issue (processed, duplicate, ignored, rejected, retried).");
        _tokensRejected = meter.CreateCounter<long>(
            "atoo.stay_services.tokens.rejected", "{token}", "Jetons refusés (signature, émetteur, dates, application ou rôle non admis).");
    }

    public void RequestCreated(ServiceCategory category) =>
        _requestsCreated.Add(1, new KeyValuePair<string, object?>("category", category.ToString()));

    public void RequestClosed(ServiceStatus outcome) =>
        _requestsClosed.Add(1, new KeyValuePair<string, object?>("status", outcome.ToString()));

    public void FeedbackSubmitted() => _feedbackSubmitted.Add(1);

    /// <param name="type">Type du message (jamais son contenu).</param>
    public void MessageHandled(string type, string outcome) =>
        _messages.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("outcome", outcome));

    public void TokenRejected() => _tokensRejected.Add(1);
}
