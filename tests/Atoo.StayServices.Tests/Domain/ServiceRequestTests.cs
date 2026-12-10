using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Tests.Domain;

/// <summary>Les règles d'une demande, sans base ni HTTP : chaque état, chaque limite.</summary>
public sealed class ServiceRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Guest = Guid.NewGuid();
    private static readonly Guid Employee = Guid.NewGuid();

    private static StayContext Stay(StayPresence presence = StayPresence.InHouse) =>
        new("atoo-2026-7", Guid.NewGuid(), "Awa Traoré", "204", presence);

    private static ServiceRequest Pending() =>
        ServiceRequest.Submit(Stay(), Guest, ServiceCategory.RoomService, "Deux bouteilles d'eau", Now);

    private static RuleCode Refusal(Action action) => Assert.Throws<RuleException>(action).Code;

    // ---------- Création ----------

    [Fact]
    public void Une_demande_garde_le_voyageur_l_hotel_la_chambre_et_le_nom_au_moment_de_la_demande()
    {
        var stay = Stay();
        var request = ServiceRequest.Submit(stay, Guest, ServiceCategory.Housekeeping, "  Des serviettes  ", Now);

        Assert.Equal(ServiceStatus.Pending, request.Status);
        Assert.Equal(Guest, request.GuestId);
        Assert.Equal(stay.EstablishmentId, request.EstablishmentId);
        Assert.Equal("ATOO-2026-7", request.ReservationReference); // forme enregistrée : majuscules
        Assert.Equal("204", request.RoomNumber);
        Assert.Equal("Awa Traoré", request.GuestName);
        Assert.Equal("Des serviettes", request.Message);
        Assert.Equal(Now, request.CreatedAt);
        Assert.True(request.IsOpen);
        Assert.Null(request.ClosedAt);
    }

    [Theory]
    [InlineData(StayPresence.NotArrived)]
    [InlineData(StayPresence.Departed)]
    public void Seul_un_voyageur_installe_peut_demander(StayPresence presence)
    {
        Assert.Equal(RuleCode.StayNotInHouse,
            Refusal(() => ServiceRequest.Submit(Stay(presence), Guest, ServiceCategory.RoomService, "Un café", Now)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Une_demande_vide_est_refusee(string? message)
    {
        Assert.Equal(RuleCode.RequestEmpty,
            Refusal(() => ServiceRequest.Submit(Stay(), Guest, ServiceCategory.RoomService, message, Now)));
    }

    [Fact]
    public void Une_demande_trop_longue_est_refusee_mais_la_limite_exacte_passe()
    {
        var atLimit = new string('a', RequestRules.MessageMaxLength);

        Assert.Equal(RequestRules.MessageMaxLength,
            ServiceRequest.Submit(Stay(), Guest, ServiceCategory.RoomService, atLimit, Now).Message.Length);
        Assert.Equal(RuleCode.RequestTooLong,
            Refusal(() => ServiceRequest.Submit(Stay(), Guest, ServiceCategory.RoomService, atLimit + "a", Now)));
    }

    [Theory]
    [InlineData("ROOM_SERVICE", ServiceCategory.RoomService)]
    [InlineData("housekeeping", ServiceCategory.Housekeeping)]
    [InlineData(" ACTIVITY ", ServiceCategory.Activity)]
    [InlineData("ASSISTANCE", ServiceCategory.Assistance)]
    public void Les_rubriques_s_ecrivent_comme_dans_les_applications(string value, ServiceCategory expected)
    {
        Assert.Equal(expected, RequestRules.ParseCategory(value));
    }

    [Theory]
    [InlineData("MESSAGE")] // remplacée par la conversation du service Communication
    [InlineData("RoomService")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData(null)]
    public void Une_rubrique_inconnue_est_refusee(string? value)
    {
        Assert.Equal(RuleCode.InvalidCategory, Refusal(() => RequestRules.ParseCategory(value)));
    }

    [Fact]
    public void Chaque_rubrique_a_un_libelle()
    {
        foreach (var category in Enum.GetValues<ServiceCategory>())
        {
            Assert.False(string.IsNullOrWhiteSpace(RequestRules.LabelOf(category)));
        }
    }

    // ---------- Parcours ----------

    [Fact]
    public void Parcours_complet_accepter_commencer_terminer()
    {
        var request = Pending();

        request.Accept(Employee, " Livré dans 20 min ", 3500m, 20, " Koffi ", Now.AddMinutes(1));
        Assert.Equal(ServiceStatus.Accepted, request.Status);
        Assert.Equal("Livré dans 20 min", request.HotelNote);
        Assert.Equal(3500m, request.Amount);
        Assert.Equal(20, request.DelayMinutes);
        Assert.Equal("Koffi", request.Assignee);
        Assert.Equal(Employee, request.HandledBy);

        // Un prix annoncé par l'hôtel : rien n'avance avant l'accord du voyageur.
        Assert.True(request.AwaitingGuestApproval);
        Assert.Equal(RuleCode.AwaitingGuestApproval, Refusal(() => request.Start(Employee, Now.AddMinutes(2))));
        request.ApprovePrice(Now.AddMinutes(3));

        request.Start(Employee, Now.AddMinutes(5));
        Assert.Equal(ServiceStatus.InProgress, request.Status);
        Assert.Equal(Now.AddMinutes(1), request.AcceptedAt); // l'acceptation garde sa date

        request.Complete(Employee, Now.AddMinutes(20));
        Assert.Equal(ServiceStatus.Done, request.Status);
        Assert.Equal(Now.AddMinutes(20), request.DoneAt);
        Assert.Equal(Now.AddMinutes(20), request.ClosedAt);
        Assert.False(request.IsOpen);
        Assert.Equal(BillingStatus.Pending, request.BillingStatus);
    }

    [Fact]
    public void Commencer_sans_accepter_vaut_acceptation()
    {
        var request = Pending();

        request.Start(Employee, Now.AddMinutes(2));

        Assert.Equal(Now.AddMinutes(2), request.AcceptedAt);
        Assert.Equal(Now.AddMinutes(2), request.StartedAt);
    }

    [Fact]
    public void Terminer_directement_une_demande_en_attente_est_permis()
    {
        // Le réceptionniste a déjà apporté le fer à repasser : il clôt d'un geste.
        var request = Pending();

        request.Complete(Employee, Now.AddMinutes(3));

        Assert.Equal(ServiceStatus.Done, request.Status);
    }

    [Fact]
    public void Un_refus_exige_une_raison_et_ferme_la_demande()
    {
        var request = Pending();

        Assert.Equal(RuleCode.DeclineReasonRequired, Refusal(() => request.Decline(Employee, "   ", Now)));
        Assert.Equal(ServiceStatus.Pending, request.Status); // rien n'a bougé

        request.Decline(Employee, "Cuisine fermée après 23 h", Now.AddMinutes(1));
        Assert.Equal(ServiceStatus.Declined, request.Status);
        Assert.Equal("Cuisine fermée après 23 h", request.HotelNote);
        Assert.Equal(Now.AddMinutes(1), request.ClosedAt);
    }

    [Fact]
    public void Le_voyageur_annule_seulement_avant_la_prise_en_charge()
    {
        var pending = Pending();
        pending.Cancel(Now.AddMinutes(1));
        Assert.Equal(ServiceStatus.Cancelled, pending.Status);
        Assert.Equal(Now.AddMinutes(1), pending.ClosedAt);

        var accepted = Pending();
        accepted.Accept(Employee, null, null, null, null, Now);
        Assert.Equal(RuleCode.RequestStatusConflict, Refusal(() => accepted.Cancel(Now)));
    }

    /// <summary>Chaque action, et les états d'où elle est refusée.</summary>
    public static TheoryData<string, ServiceStatus> Forbidden => new()
    {
        { "accept", ServiceStatus.Accepted },
        { "accept", ServiceStatus.InProgress },
        { "accept", ServiceStatus.Done },
        { "accept", ServiceStatus.Declined },
        { "accept", ServiceStatus.Cancelled },
        { "start", ServiceStatus.InProgress },
        { "start", ServiceStatus.Done },
        { "start", ServiceStatus.Declined },
        { "start", ServiceStatus.Cancelled },
        { "complete", ServiceStatus.Done },
        { "complete", ServiceStatus.Declined },
        { "complete", ServiceStatus.Cancelled },
        { "decline", ServiceStatus.InProgress },
        { "decline", ServiceStatus.Done },
        { "decline", ServiceStatus.Declined },
        { "decline", ServiceStatus.Cancelled },
        { "cancel", ServiceStatus.Accepted },
        { "cancel", ServiceStatus.InProgress },
        { "cancel", ServiceStatus.Done },
        { "cancel", ServiceStatus.Declined },
        { "cancel", ServiceStatus.Cancelled },
        { "assign", ServiceStatus.Done },
        { "assign", ServiceStatus.Declined },
        { "assign", ServiceStatus.Cancelled },
    };

    [Theory]
    [MemberData(nameof(Forbidden))]
    public void Une_action_hors_de_son_etat_est_refusee_sans_rien_changer(string action, ServiceStatus from)
    {
        var request = InStatus(from);
        var before = (request.Status, request.HotelNote, request.Assignee, request.ClosedAt);

        Assert.Equal(RuleCode.RequestStatusConflict, Refusal(() => Apply(request, action)));
        Assert.Equal(before, (request.Status, request.HotelNote, request.Assignee, request.ClosedAt));
    }

    // ---------- Montant, délai, responsable ----------

    [Theory]
    [InlineData(-1)]
    [InlineData(1500.5)] // le FCFA n'a pas de centimes
    [InlineData(10_000_001)]
    public void Un_montant_negatif_decimal_ou_demesure_est_refuse(double amount)
    {
        var request = Pending();

        Assert.Equal(RuleCode.InvalidAmount, Refusal(() => request.Accept(Employee, null, (decimal)amount, null, null, Now)));
        Assert.Equal(ServiceStatus.Pending, request.Status);
    }

    [Fact]
    public void Le_montant_maximal_est_accepte_et_attend_l_accord_du_voyageur()
    {
        var request = Pending();

        request.Accept(Employee, null, 10_000_000, null, null, Now);

        Assert.Equal(10_000_000, request.Amount);
        Assert.True(request.AwaitingGuestApproval);
    }

    [Fact]
    public void Un_montant_nul_veut_dire_rien_a_payer()
    {
        var request = Pending();

        request.Accept(Employee, null, 0, null, null, Now);

        Assert.Null(request.Amount);
        Assert.False(request.AwaitingGuestApproval);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24 * 60 + 1)]
    public void Un_delai_hors_de_la_journee_est_refuse(int minutes)
    {
        Assert.Equal(RuleCode.InvalidDelay, Refusal(() => Pending().Accept(Employee, null, null, minutes, null, Now)));
    }

    [Fact]
    public void Note_et_responsable_trop_longs_sont_coupes_vides_deviennent_absents()
    {
        var request = Pending();

        request.Accept(Employee, new string('n', 300), null, null, "   ", Now);

        Assert.Equal(RequestRules.NoteMaxLength, request.HotelNote!.Length);
        Assert.Null(request.Assignee);

        request.AssignTo(new string('x', 150));
        Assert.Equal(RequestRules.AssigneeMaxLength, request.Assignee!.Length);

        request.AssignTo(null);
        Assert.Null(request.Assignee);
    }

    private static ServiceRequest InStatus(ServiceStatus status)
    {
        var request = Pending();
        switch (status)
        {
            case ServiceStatus.Accepted:
                request.Accept(Employee, null, null, null, null, Now);
                break;
            case ServiceStatus.InProgress:
                request.Start(Employee, Now);
                break;
            case ServiceStatus.Done:
                request.Complete(Employee, Now);
                break;
            case ServiceStatus.Declined:
                request.Decline(Employee, "Indisponible", Now);
                break;
            case ServiceStatus.Cancelled:
                request.Cancel(Now);
                break;
        }
        Assert.Equal(status, request.Status);
        return request;
    }

    private static void Apply(ServiceRequest request, string action)
    {
        switch (action)
        {
            case "accept": request.Accept(Employee, "note", null, null, "Koffi", Now); break;
            case "start": request.Start(Employee, Now); break;
            case "complete": request.Complete(Employee, Now); break;
            case "decline": request.Decline(Employee, "raison", Now); break;
            case "cancel": request.Cancel(Now); break;
            case "assign": request.AssignTo("Koffi"); break;
            default: throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }
}
