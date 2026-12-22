using System.Net;
using Atoo.StayServices.Api.Supervision;
using Atoo.StayServices.Tests.Endpoints;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Supervision;

/// <summary>« Santé d'Atoo » : réservée à l'équipe ATOO, fidèle aux mesures, et muette plutôt que fausse sans elles.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class HealthRoutesTests(PostgresFixture database) : IAsyncLifetime
{
    private const string Prefix = $"{StayScenario.Prefix}/backoffice/health";
    private const string Overview = $"{Prefix}/overview";
    private static readonly string[] Allowed = ["platform.settings.manage"];
    private static readonly string[] NotEnough = ["platform.reservations.read", "establishments.read"];

    private FakePrometheus _prometheus = null!;
    private StayApi _api = null!;

    public async Task InitializeAsync()
    {
        _prometheus = await FakePrometheus.StartAsync(TimeProvider.System);
        _api = Api(_prometheus.Url);
    }

    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await _prometheus.DisposeAsync();
    }

    private StayApi Api(string url) => new(database, new Dictionary<string, string>
    {
        ["Supervision:PrometheusUrl"] = url,
        ["Supervision:LogsUrl"] = "https://logs.atoo.test",
    });

    private static async Task<HttpClient> AgentAsync(StayApi api, string[] permissions)
    {
        var id = Guid.NewGuid();
        await api.PublishAsync("backoffice.access.updated", new { subject = id, role = "SUPPORT", permissions, revoked = false, revision = 1 });
        return api.ClientFor(TestTokens.Sign(TestTokens.StaffClaims(id.ToString(), application: "atoo-backoffice", role: "atoo-admin")));
    }

    private static string Name(string label) => $"{{\"nom\":\"{label}\"}}";

    /// <summary>Tout va bien, sauf Réservations : lentes depuis 12 minutes, connexions pleines, quatre fois plus de demandes.</summary>
    private void SlowBookings()
    {
        foreach (var service in HealthCatalog.Services)
        {
            var slow = service.Code == "hebergement";
            _prometheus.Say("probe_success{vue=\"interne\"}", Name(service.Label), _ => 1);
            if (service.Code != HealthCatalog.Keycloak)
            {
                _prometheus.Say("atoo:reponse95:5m", Name(service.Label), m => slow && m < 12 ? 3.1 : 0.2);
                _prometheus.Say("atoo:demandes:5m", Name(service.Label), m => slow && m < 12 ? 3600 : 900);
            }
            if (service.Database is { } name)
            {
                _prometheus.Say("idle in transaction", $"{{\"datname\":\"{name}\"}}", m => slow && m < 12 ? 20 : 1);
            }
        }
        _prometheus.Say("sum(pg_stat_activity_count)", "{}", _ => 61);
        _prometheus.Say("pg_settings_max_connections", "{}", _ => 200);
        _prometheus.Say("pg_up", "{}", _ => 1);
        _prometheus.Say("sum by (queue)", "{\"queue\":\"billing.reservation-events.dlq\"}", _ => 10);
        _prometheus.Say("sum by (queue)", "{\"queue\":\"notification.send\"}", _ => 14);
        _prometheus.Say("count(rabbitmq", "{}", _ => 30);
    }

    [Fact]
    public async Task L_equipe_ATOO_voit_le_service_lent_depuis_quand_et_pourquoi()
    {
        SlowBookings();
        var agent = await AgentAsync(_api, Allowed);

        var view = await (await agent.GetAsync(Overview)).ReadAsync<HealthOverview>();

        Assert.Equal(9, view.Services.Count);
        var bookings = view.Services.Single(s => s.Code == "hebergement");
        Assert.Equal(HealthState.Slow, bookings.State);
        Assert.False(bookings.SinceEarlier);
        Assert.InRange((view.MeasuredAt - bookings.Since!.Value).TotalMinutes, 10, 13);
        Assert.Equal(3.1, bookings.Response);
        Assert.Equal(0.2, bookings.UsualResponse);
        Assert.Equal(720, bookings.RequestsPerMinute);
        Assert.Equal(180, bookings.UsualRequestsPerMinute);
        Assert.Equal([HealthCause.ServiceConnections, HealthCause.Traffic], bookings.Causes.Select(c => c.Code));
        Assert.Equal((20, 20), (bookings.Causes[0].Value, bookings.Causes[0].Limit));
        Assert.Equal(61, bookings.States.Count);
        Assert.Equal(24, bookings.Hours.Count);
        Assert.Equal(HealthState.Ok, bookings.Hours[0]);

        Assert.All(view.Services.Where(s => s.Code != "hebergement"), s => Assert.Equal(HealthState.Ok, s.State));
        Assert.Equal((61, 200), (view.Database.Connections, view.Database.MaxConnections));
        Assert.Equal((14, 10), (view.Messages.Waiting, view.Messages.Failed));
        Assert.Equal("https://logs.atoo.test/", view.LogsUrl);
        // Pas mesuré : absent, jamais zéro.
        Assert.Null(view.Server.CpuPercent);
    }

    [Fact]
    public async Task Le_detail_rend_la_courbe_et_les_connexions()
    {
        SlowBookings();
        var agent = await AgentAsync(_api, Allowed);

        var hour = await (await agent.GetAsync($"{Prefix}/services/hebergement")).ReadAsync<ServiceDetailView>();
        var week = await (await agent.GetAsync($"{Prefix}/services/cms?period=7d")).ReadAsync<ServiceDetailView>();

        Assert.Equal(61, hour.Points.Count);
        Assert.Equal(HealthState.Ok, hour.Points[0].State);
        Assert.Equal((HealthState.Slow, 3.1), (hour.Points[^1].State, hour.Points[^1].Response));
        Assert.Equal(new ConnectionsView(20, 20), hour.Connections);
        Assert.Equal(337, week.Points.Count);
        Assert.Null(week.Connections);
    }

    [Fact]
    public async Task A_surveiller_compte_les_incidents_et_n_annonce_que_ce_qui_est_mesure()
    {
        // 15 jours de contrôles, dont un arrêt de 10 minutes il y a 4 jours.
        const double fourDays = 4 * 24 * 60;
        foreach (var service in HealthCatalog.Services)
        {
            _prometheus.Say("probe_success{vue=\"interne\"}", Name(service.Label),
                m => service.Code == "notification" && m > fourDays && m <= fourDays + 10 ? 0 : 1);
        }
        _prometheus.Say("mountpoint", "{}", _ => 41);
        _prometheus.Say("probe_ssl_earliest_cert_expiry", Name("api.atoo.test"), _ => DateTimeOffset.UtcNow.AddDays(9).ToUnixTimeSeconds());
        var agent = await AgentAsync(_api, Allowed);

        var view = await (await agent.GetAsync($"{Prefix}/watch")).ReadAsync<HealthWatchView>();

        var incident = Assert.Single(view.Incidents);
        Assert.Equal(("notification", HealthState.Down, 10), (incident.Code, incident.State, incident.Minutes));
        Assert.NotNull(incident.To);
        Assert.All(view.Services, s => Assert.Equal(15, s.Days.Count));
        Assert.Equal(100, view.Services.Single(s => s.Code == "cms").AvailablePercent);
        Assert.InRange(view.Services.Single(s => s.Code == "notification").AvailablePercent!.Value, 99.9, 99.96);
        Assert.True(view.Items.Single(i => i.Kind == WatchKind.Certificate).ToDo);
        Assert.True(view.Items.Single(i => i.Kind == WatchKind.Backup).ToDo);
        var disk = view.Items.Single(i => i.Kind == WatchKind.Disk);
        Assert.Equal((41d, false), (disk.Value, disk.ToDo));
        Assert.DoesNotContain(view.Items, i => i.Kind == WatchKind.FailedMessages);
    }

    [Fact]
    public async Task Seule_la_permission_des_reglages_ouvre_la_page()
    {
        SlowBookings();
        var stay = new StayScenario(_api);
        var other = await AgentAsync(_api, NotEnough);
        var unknown = _api.ClientFor(TestTokens.AtooAgent());

        foreach (var route in new[] { Overview, $"{Prefix}/services/cms", $"{Prefix}/watch" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await stay.Guest.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await stay.Reception.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await unknown.GetAsync(route)).StatusCode);
        }
        // Un refus n'a rien demandé à Prometheus.
        Assert.Empty(_prometheus.Received);
    }

    [Theory]
    [InlineData("services/postgres")]
    [InlineData("services/hebergement?period=30d")]
    [InlineData("services/hebergement%22%7D%20or%20up")]
    public async Task Un_service_ou_une_periode_inconnus_sont_refuses_sans_toucher_Prometheus(string route)
    {
        var agent = await AgentAsync(_api, Allowed);

        var response = await agent.GetAsync($"{Prefix}/{route}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
        Assert.Empty(_prometheus.Received);
    }

    [Theory]
    [InlineData("vide")]
    [InlineData("panne")]
    [InlineData("illisible")]
    [InlineData("inattendu")]
    [InlineData("absent")]
    [InlineData("pas-configure")]
    public async Task Sans_mesures_la_page_le_dit_au_lieu_d_annoncer_que_tout_va_bien(string what)
    {
        _prometheus.IsBroken = what == "panne";
        _prometheus.RawBody = what switch { "illisible" => "<html>", "inattendu" => "{\"status\":\"success\"}", _ => null };
        await using var api = Api(what switch { "absent" => "http://127.0.0.1:1", "pas-configure" => "", _ => _prometheus.Url });
        var agent = await AgentAsync(api, Allowed);

        var response = await agent.GetAsync(Overview);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("MEASURES_UNAVAILABLE", await response.ProblemCodeAsync());
        Assert.DoesNotContain("127.0.0.1", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dix_lectures_de_suite_n_en_font_qu_une_pour_Prometheus()
    {
        SlowBookings();
        var agent = await AgentAsync(_api, Allowed);
        await agent.GetAsync(Overview);
        var once = _prometheus.Received.Count;

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => agent.GetAsync(Overview)));
        Assert.Equal(once, _prometheus.Received.Count);

        _api.Clock.Advance(TimeSpan.FromSeconds(16));
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(Overview)).StatusCode);
        Assert.True(_prometheus.Received.Count > once);
    }
}
