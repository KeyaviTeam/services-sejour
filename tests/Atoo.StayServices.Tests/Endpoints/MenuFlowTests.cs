using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.StayServices.Api.Billing;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// La carte des services de bout en bout : l'hôtel part de la carte de
/// départ et fixe ses prix, le voyageur commande au prix de la carte, la
/// réception accepte, le montant part à la facture, le voyageur est prévenu.
/// Vraie chaîne HTTP, vraie sécurité, vrai PostgreSQL.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class MenuFlowTests : IDisposable
{
    private const string Prefix = StayScenario.Prefix;
    private static readonly string[] Manager = ["stay.requests", "tarifs.view", "tarifs.update"];
    private static readonly string[] ReadOnlyEstablishments = ["establishments.read"];
    private static readonly string[] PlatformSettings = ["platform.settings.manage"];

    private readonly StayApi _api;

    public MenuFlowTests(PostgresFixture database)
    {
        _api = new StayApi(database);
        // 9 h du matin à l'hôtel : le petit-déjeuner de la carte de départ (6 h 30 – 10 h 30) se commande.
        _api.Clock.SetUtcNow(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(9), TimeSpan.Zero));
    }

    public void Dispose() => _api.Dispose();

    private HttpClient ManagerOf(StayScenario stay) =>
        _api.ClientFor(TestTokens.Employee(stay.HotelId.ToString(), Manager, subject: Guid.NewGuid().ToString()));

    private static async Task<List<HotelMenuItemView>> HotelMenuAsync(HttpClient manager)
    {
        var response = await manager.GetAsync($"{Prefix}/hotel/menu");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<List<HotelMenuItemView>>();
    }

    private static object Body(HotelMenuItemView item, decimal? price = null, bool? offered = null, string? section = null) => new
    {
        section = section ?? item.Section,
        category = JsonNamingPolicy.SnakeCaseUpper.ConvertName(item.Category.ToString()),
        name = item.Name,
        description = item.Description,
        priceKind = JsonNamingPolicy.SnakeCaseUpper.ConvertName(item.PriceKind.ToString()),
        price = price ?? item.Price,
        delayMinutes = item.DelayMinutes,
        onBooking = item.OnBooking,
        availableFrom = item.AvailableFrom,
        availableTo = item.AvailableTo,
        maxQuantity = item.MaxQuantity,
        team = item.Team,
        offered = offered ?? item.Offered,
    };

    /// <summary>L'hôtel ouvre sa carte et met son prix au petit-déjeuner et à l'eau.</summary>
    private static async Task<(HotelMenuItemView Breakfast, HotelMenuItemView Water)> PriceBreakfastAndWaterAsync(StayScenario stay, HttpClient manager)
    {
        var menu = await HotelMenuAsync(manager);
        var breakfast = menu.Single(i => i.Name == "Petit-déjeuner continental");
        var water = menu.Single(i => i.Name == "Eau minérale 1,5 L");
        breakfast = await (await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{breakfast.Id}", Body(breakfast, 5000))).ReadAsync<HotelMenuItemView>();
        water = await (await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{water.Id}", Body(water, 1000))).ReadAsync<HotelMenuItemView>();
        return (breakfast, water);
    }

    private static Task<HttpResponseMessage> OrderAsync(StayScenario stay, object body) =>
        stay.Guest.PostAsJsonAsync($"{stay.GuestRoute()}/orders", body);

    [Fact]
    public async Task La_carte_de_depart_est_copiee_une_fois_sans_prix_ni_visibilite_pour_le_voyageur()
    {
        var stay = new StayScenario(_api);
        var manager = ManagerOf(stay);

        var menu = await HotelMenuAsync(manager);

        Assert.Equal(10, menu.Count);
        var breakfast = menu.Single(i => i.Name == "Petit-déjeuner continental");
        Assert.Null(breakfast.Price);
        Assert.Equal(5000, breakfast.SuggestedPrice);
        Assert.False(breakfast.Visible);
        Assert.True(breakfast.FromTemplate);
        // Offert : visible tout de suite, sans prix à fixer.
        Assert.True(menu.Single(i => i.Name == "Serviettes propres").Visible);

        // Le voyageur ne voit que ce que l'hôtel a rendu payable et proposé.
        var guestMenu = await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/menu")).ReadAsync<List<GuestMenuSectionView>>();
        Assert.DoesNotContain(guestMenu.SelectMany(s => s.Items), i => i.Name == "Petit-déjeuner continental");
        Assert.Contains(guestMenu.SelectMany(s => s.Items), i => i.Name == "Serviettes propres");

        // L'hôtel vide sa carte : elle n'est pas recopiée à l'ouverture suivante.
        foreach (var item in menu)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await manager.DeleteAsync($"{Prefix}/hotel/menu/items/{item.Id}")).StatusCode);
        }
        Assert.Empty(await HotelMenuAsync(manager));
    }

    [Fact]
    public async Task Le_voyageur_commande_au_prix_de_la_carte_et_ce_prix_reste_fige()
    {
        var stay = new StayScenario(_api);
        var manager = ManagerOf(stay);
        var (breakfast, water) = await PriceBreakfastAndWaterAsync(stay, manager);

        var response = await OrderAsync(stay, new
        {
            items = new[] { new { menuItemId = breakfast.Id, quantity = 2 }, new { menuItemId = water.Id, quantity = 1 } },
            note = "Vers 8 h, café sans sucre",
            expectedTotal = 11000,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.ReadAsync<GuestRequestView>();
        Assert.Equal(RequestOrigin.Menu, order.Origin);
        Assert.Equal(11000, order.Amount);
        Assert.Equal(2, order.Lines.Count);
        Assert.Equal(10000, order.Lines[0].Total);
        Assert.Equal("Petit-déjeuner continental ×2, Eau minérale 1,5 L", order.Message);
        Assert.Equal("Vers 8 h, café sans sucre", order.GuestNote);
        Assert.False(order.AwaitingGuestApproval);

        // L'hôtel change son prix ensuite : la commande garde celui vu par le voyageur.
        await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{breakfast.Id}", Body(breakfast, 6000));
        var seen = Assert.Single(await stay.HotelListAsync());
        Assert.Equal(11000, seen.Amount);
        Assert.Equal(5000, seen.Lines[0].UnitPrice);
    }

    [Fact]
    public async Task Apres_l_heure_de_depart_plus_de_commande_et_une_prolongation_les_rouvre()
    {
        var stay = new StayScenario(_api);
        var (_, water) = await PriceBreakfastAndWaterAsync(stay, ManagerOf(stay));
        var body = new { items = new[] { new { menuItemId = water.Id, quantity = 1 } }, expectedTotal = 1000 };
        var departure = _api.Clock.GetUtcNow().AddHours(-1);

        // Heure de départ passée (message d'Hébergement) : la commande est refusée.
        await _api.PublishAsync("stay.departure_passed",
            TestMessages.DeparturePassed(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, departure));
        var refused = await OrderAsync(stay, body);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("STAY_NOT_IN_HOUSE", await refused.ProblemCodeAsync());
        Assert.Empty(await stay.HotelListAsync());

        // L'hôtel prolonge : le voyageur commande de nouveau.
        await _api.PublishAsync("stay.extended",
            TestMessages.Extended(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, departure.AddDays(1)));
        Assert.Equal(HttpStatusCode.Created, (await OrderAsync(stay, body)).StatusCode);
    }

    [Fact]
    public async Task Une_commande_dont_le_total_a_change_est_refusee_sans_rien_creer()
    {
        var stay = new StayScenario(_api);
        var (breakfast, _) = await PriceBreakfastAndWaterAsync(stay, ManagerOf(stay));

        var response = await OrderAsync(stay, new { items = new[] { new { menuItemId = breakfast.Id, quantity = 1 } }, expectedTotal = 4000 });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("MENU_CHANGED", await response.ProblemCodeAsync());
        Assert.Empty(await stay.GuestListAsync());
    }

    [Fact]
    public async Task Les_commandes_invalides_sont_refusees_avec_un_code_clair()
    {
        var stay = new StayScenario(_api);
        var manager = ManagerOf(stay);
        var (breakfast, _) = await PriceBreakfastAndWaterAsync(stay, manager);
        var towels = (await HotelMenuAsync(manager)).Single(i => i.Name == "Serviettes propres");

        // Un service d'un autre hôtel : comme s'il n'existait pas.
        var other = new StayScenario(_api);
        var (otherBreakfast, _) = await PriceBreakfastAndWaterAsync(other, ManagerOf(other));

        async Task Refused(object body, HttpStatusCode status, string code)
        {
            var response = await OrderAsync(stay, body);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(code, await response.ProblemCodeAsync());
        }

        await Refused(new { items = Array.Empty<object>() }, HttpStatusCode.BadRequest, "INVALID_ORDER");
        await Refused(new { items = new[] { new { menuItemId = breakfast.Id, quantity = 7 } }, expectedTotal = 35000 }, HttpStatusCode.BadRequest, "INVALID_ORDER");
        await Refused(new { items = new[] { new { menuItemId = breakfast.Id, quantity = 1 }, new { menuItemId = breakfast.Id, quantity = 1 } } }, HttpStatusCode.BadRequest, "INVALID_ORDER");
        await Refused(new { items = new[] { new { menuItemId = breakfast.Id, quantity = 1 }, new { menuItemId = towels.Id, quantity = 1 } }, expectedTotal = 5000 }, HttpStatusCode.BadRequest, "INVALID_ORDER");
        await Refused(new { items = new[] { new { menuItemId = otherBreakfast.Id, quantity = 1 } }, expectedTotal = 5000 }, HttpStatusCode.Conflict, "ITEM_UNAVAILABLE");

        // Hors des horaires du service.
        _api.Clock.Advance(TimeSpan.FromHours(5));
        await Refused(new { items = new[] { new { menuItemId = breakfast.Id, quantity = 1 } }, expectedTotal = 5000 }, HttpStatusCode.Conflict, "ITEM_UNAVAILABLE");
        Assert.Empty(await stay.GuestListAsync());
    }

    [Fact]
    public async Task Un_service_sur_reservation_demande_un_jour_et_une_heure_a_venir()
    {
        var stay = new StayScenario(_api);
        var manager = ManagerOf(stay);
        var shuttle = (await HotelMenuAsync(manager)).Single(i => i.Name == "Navette aéroport");
        shuttle = await (await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{shuttle.Id}", Body(shuttle, 15000))).ReadAsync<HotelMenuItemView>();

        var missing = await OrderAsync(stay, new { items = new[] { new { menuItemId = shuttle.Id, quantity = 1 } }, expectedTotal = 15000 });
        Assert.Equal("INVALID_BOOKING_TIME", await missing.ProblemCodeAsync());

        var at = _api.Clock.GetUtcNow().AddDays(1);
        var booked = await OrderAsync(stay, new { items = new[] { new { menuItemId = shuttle.Id, quantity = 1 } }, expectedTotal = 15000, requestedFor = at });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        Assert.Equal(at, (await booked.ReadAsync<GuestRequestView>()).RequestedFor);
    }

    [Fact]
    public async Task Livree_la_commande_part_a_la_facture_et_le_voyageur_est_prevenu_a_chaque_etape()
    {
        var stay = new StayScenario(_api);
        var (breakfast, _) = await PriceBreakfastAndWaterAsync(stay, ManagerOf(stay));
        var order = await (await OrderAsync(stay, new { items = new[] { new { menuItemId = breakfast.Id, quantity = 2 } }, expectedTotal = 10000 }))
            .ReadAsync<GuestRequestView>();

        // La réception ne change pas un prix de la carte.
        var otherPrice = await stay.HotelAsync("accept", order.PublicId, new { amount = 8000 });
        Assert.Equal(HttpStatusCode.Conflict, otherPrice.StatusCode);
        Assert.Equal("PRICE_FIXED_BY_MENU", await otherPrice.ProblemCodeAsync());

        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("accept", order.PublicId, new { delayMinutes = 20, assignee = "Cuisine" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("start", order.PublicId)).StatusCode);
        var done = await (await stay.HotelAsync("done", order.PublicId)).ReadAsync<HotelRequestView>();
        Assert.Equal(BillingStatus.Pending, done.BillingStatus);

        // Notifications au téléphone : écrites dans l'outbox, pour ce voyageur, sans l'organisation interne.
        await using (var scope = _api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StayServicesDbContext>();
            var pushes = await db.Outbox.Where(m => m.CorrelationId == order.PublicId.ToString()).OrderBy(m => m.CreatedAt).ToListAsync();
            Assert.Equal(3, pushes.Count);
            Assert.All(pushes, p => Assert.Equal("notification.send.v1", p.RoutingKey));
            using var accepted = JsonDocument.Parse(pushes[0].Payload);
            var data = accepted.RootElement.GetProperty("data");
            Assert.Equal("PUSH", data.GetProperty("channel").GetString());
            Assert.Equal(stay.GuestId, data.GetProperty("recipient").GetProperty("subject").GetGuid());
            Assert.Contains("arrive vers 9 h 20", data.GetProperty("variables").GetProperty("body").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Cuisine", pushes[0].Payload, StringComparison.Ordinal);
            using var delivered = JsonDocument.Parse(pushes[2].Payload);
            Assert.Contains("ajoutés à votre facture", delivered.RootElement.GetProperty("data").GetProperty("variables").GetProperty("body").GetString(), StringComparison.Ordinal);
        }

        // La facturation reçoit le montant une fois, avec l'identifiant de la demande.
        var billing = new FakeBilling(ChargeOutcome.Billed);
        await SendBillingAsync(billing);
        // La base est partagée : on ne regarde que ce séjour.
        var charge = Assert.Single(billing.Calls, c => c.Reference == stay.Reference);
        Assert.Equal((stay.Reference, order.PublicId, 10000m), (charge.Reference, charge.SourceId, charge.Amount));
        Assert.Equal("Petit-déjeuner continental ×2", charge.Description);

        var seen = Assert.Single(await stay.GuestListAsync());
        Assert.True(seen.Billed);
        Assert.Contains(_api.Notifier.For(order.PublicId), s => s.Change == RequestChange.Billed);

        // Plus rien à envoyer.
        await SendBillingAsync(billing);
        Assert.Single(billing.Calls, c => c.Reference == stay.Reference);
    }

    [Fact]
    public async Task Un_sejour_deja_facture_laisse_le_montant_a_la_reception_et_une_panne_est_reessayee()
    {
        var stay = new StayScenario(_api);
        var (_, water) = await PriceBreakfastAndWaterAsync(stay, ManagerOf(stay));
        var order = await (await OrderAsync(stay, new { items = new[] { new { menuItemId = water.Id, quantity = 1 } }, expectedTotal = 1000 }))
            .ReadAsync<GuestRequestView>();
        await stay.HotelAsync("done", order.PublicId);

        await SendBillingAsync(new FakeBilling(ChargeOutcome.Retry));
        Assert.Equal(BillingStatus.Pending, Assert.Single(await stay.HotelListAsync()).BillingStatus);

        // Le nouvel essai attend son heure, puis la facturation répond « déjà facturé ».
        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        await SendBillingAsync(new FakeBilling(ChargeOutcome.FolioClosed));
        Assert.Equal(BillingStatus.FolioClosed, Assert.Single(await stay.HotelListAsync()).BillingStatus);
    }

    [Fact]
    public async Task Un_prix_annonce_par_l_hotel_attend_l_accord_du_voyageur_avant_d_avancer()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync("ASSISTANCE", "Un fer à repasser, s'il vous plaît");

        var accepted = await (await stay.HotelAsync("accept", request.PublicId, new { amount = 2000 })).ReadAsync<HotelRequestView>();
        Assert.True(accepted.AwaitingGuestApproval);

        var tooEarly = await stay.HotelAsync("start", request.PublicId);
        Assert.Equal("AWAITING_GUEST_APPROVAL", await tooEarly.ProblemCodeAsync());
        Assert.Equal("AWAITING_GUEST_APPROVAL", await (await stay.HotelAsync("done", request.PublicId)).ProblemCodeAsync());

        var approved = await (await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{request.PublicId}/approve", null)).ReadAsync<GuestRequestView>();
        Assert.False(approved.AwaitingGuestApproval);
        Assert.Contains(_api.Notifier.For(request.PublicId), s => s.Change == RequestChange.Approved);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("done", request.PublicId)).StatusCode);

        // Plus rien à confirmer.
        var again = await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{request.PublicId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_peut_refuser_le_prix_annonce_en_annulant()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync("HOUSEKEEPING", "Repasser deux chemises");
        await stay.HotelAsync("accept", request.PublicId, new { amount = 3000 });

        var cancelled = await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{request.PublicId}/cancel", null);

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(ServiceStatus.Cancelled, (await cancelled.ReadAsync<GuestRequestView>()).Status);
    }

    [Fact]
    public async Task Changer_la_carte_demande_tarifs_update_et_la_lire_tarifs_view()
    {
        var stay = new StayScenario(_api);
        var item = (await HotelMenuAsync(ManagerOf(stay))).First();

        // La réception (stay.requests seulement) ne lit ni ne change la carte.
        Assert.Equal(HttpStatusCode.Forbidden, (await stay.Reception.GetAsync($"{Prefix}/hotel/menu")).StatusCode);
        var readOnly = stay.Colleague(["tarifs.view"]);
        Assert.Equal(HttpStatusCode.OK, (await readOnly.GetAsync($"{Prefix}/hotel/menu")).StatusCode);
        var refused = await readOnly.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{item.Id}", Body(item, 100));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("INSUFFICIENT_PERMISSION", await refused.ProblemCodeAsync());

        // Un gérant d'un autre hôtel ne trouve pas ce service.
        var other = new StayScenario(_api);
        var outsider = ManagerOf(other);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{item.Id}", Body(item, 100))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.DeleteAsync($"{Prefix}/hotel/menu/items/{item.Id}")).StatusCode);
    }

    [Fact]
    public async Task L_hotel_cree_son_propre_service_et_range_sa_carte()
    {
        var stay = new StayScenario(_api);
        var manager = ManagerOf(stay);
        await HotelMenuAsync(manager);

        var created = await manager.PostAsJsonAsync($"{Prefix}/hotel/menu/items", new
        {
            section = "Spa",
            category = "ACTIVITY",
            name = "Gommage aux huiles",
            priceKind = "FIXED",
            price = 12000,
            onBooking = true,
            availableFrom = "09:00",
            availableTo = "19:00",
            maxQuantity = 2,
            offered = true,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var spa = await created.ReadAsync<HotelMenuItemView>();
        Assert.False(spa.FromTemplate);
        Assert.True(spa.Visible);

        var bad = await manager.PostAsJsonAsync($"{Prefix}/hotel/menu/items", new { section = "Spa", category = "ACTIVITY", name = "", priceKind = "FIXED" });
        Assert.Equal("INVALID_MENU_ITEM", await bad.ProblemCodeAsync());
        var badHours = await manager.PostAsJsonAsync($"{Prefix}/hotel/menu/items", new { section = "Spa", category = "ACTIVITY", name = "Sauna", availableFrom = "9h" });
        Assert.Equal("INVALID_MENU_ITEM", await badHours.ProblemCodeAsync());
        var badPrice = await manager.PostAsJsonAsync($"{Prefix}/hotel/menu/items", new { section = "Spa", category = "ACTIVITY", name = "Sauna", priceKind = "FIXED", price = 10.5 });
        Assert.Equal("INVALID_AMOUNT", await badPrice.ProblemCodeAsync());

        var menu = await HotelMenuAsync(manager);
        var reversed = menu.Select(i => i.Id).Reverse().ToArray();
        var reordered = await (await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/order", new { ids = reversed })).ReadAsync<List<HotelMenuItemView>>();
        Assert.Equal(spa.Id, reordered[0].Id);
        var incomplete = await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/order", new { ids = reversed.Skip(1) });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
    }

    [Fact]
    public async Task La_carte_de_depart_est_reservee_a_l_equipe_ATOO_avec_la_bonne_permission()
    {
        var subject = Guid.NewGuid();
        var agent = _api.ClientFor(TestTokens.Sign(TestTokens.StaffClaims(subject.ToString(), application: "atoo-backoffice", role: "atoo-admin")));
        var route = $"{Prefix}/backoffice/menu-template";

        // Pas encore de droits recopiés : refusé.
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(route)).StatusCode);

        await _api.PublishAsync("backoffice.access.updated", new
        {
            subject,
            role = "SUPPORT",
            permissions = ReadOnlyEstablishments,
            revoked = false,
            revision = 1,
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(route)).StatusCode);

        await _api.PublishAsync("backoffice.access.updated", new
        {
            subject,
            role = "ADMIN",
            permissions = PlatformSettings,
            revoked = false,
            revision = 2,
        });
        var template = await (await agent.GetAsync(route)).ReadAsync<List<TemplateItemView>>();
        Assert.True(template.Count >= 10);

        var created = await agent.PostAsJsonAsync($"{route}/items", new
        {
            section = "Bien-être",
            category = "ACTIVITY",
            name = "Yoga au lever du soleil",
            priceKind = "FIXED",
            price = 8000,
            delayMinutes = 0,
            offered = false,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var yoga = await created.ReadAsync<TemplateItemView>();
        Assert.Equal(8000, yoga.SuggestedPrice);
        Assert.Equal(HttpStatusCode.NoContent, (await agent.DeleteAsync($"{route}/items/{yoga.Id}")).StatusCode);

        // Un employé d'hôtel, même propriétaire, ne touche pas à la carte de départ ;
        // un membre d'ATOO ne lit pas les demandes d'un hôtel.
        var owner = _api.ClientFor(TestTokens.Employee(isOwner: true, subject: Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"{Prefix}/hotel/requests")).StatusCode);

        // Droits retirés : refusé de nouveau.
        await _api.PublishAsync("backoffice.access.updated", new { subject, role = "ADMIN", permissions = Array.Empty<string>(), revoked = true, revision = 3 });
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(route)).StatusCode);
    }

    private async Task SendBillingAsync(IBillingClient billing)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var sender = new BillingSender(
            scope.ServiceProvider.GetRequiredService<StayServicesDbContext>(), billing, _api.Notifier, _api.Clock,
            NullLogger<BillingSender>.Instance);
        await sender.SendBatchAsync(CancellationToken.None);
    }

    private sealed class FakeBilling(ChargeOutcome outcome) : IBillingClient
    {
        public sealed record Call(string Reference, Guid SourceId, string Description, decimal Amount);

        public List<Call> Calls { get; } = [];

        public bool IsEnabled => true;

        public Task<ChargeResult> ChargeAsync(string reference, Guid sourceId, string description, decimal amount, CancellationToken ct)
        {
            Calls.Add(new Call(reference, sourceId, description, amount));
            return Task.FromResult(new ChargeResult(outcome, outcome.ToString()));
        }
    }
}
