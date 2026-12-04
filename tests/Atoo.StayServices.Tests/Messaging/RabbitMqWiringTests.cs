using System.Net;
using System.Net.Http.Json;
using System.Text;
using Atoo.StayServices.Tests.Endpoints;
using Atoo.StayServices.Tests.Support;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace Atoo.StayServices.Tests.Messaging;

/// <summary>
/// Un vrai RabbitMQ (même image qu'atoo-infra), avec la file du service
/// déclarée comme dans <c>atoo-infra/rabbitmq/definitions.json</c> : file
/// quorum, file d'erreur par <c>atoo.dlx</c>, 5 livraisons au plus.
/// </summary>
/// <remarks>
/// Le service, lui, ne déclare rien : c'est le test qui joue le rôle
/// d'atoo-infra. On vérifie ici le câblage (confirmation après écriture,
/// file d'erreur) ; les règles sont dans StaffAccessMessageTests.
/// </remarks>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    public const string Password = "mot-de-passe-de-test-rabbitmq";
    public const string Queue = "sejour.catalogue-events";
    public const string ReservationQueue = "sejour.reservation-events";

    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4.1-management")
        .WithUsername("sejour")
        .WithPassword(Password)
        .Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync("atoo.dlx", ExchangeType.Direct, durable: true);
        // Les deux files que le service lit, chacune avec sa file d'erreur.
        foreach (var queue in new[] { Queue, ReservationQueue })
        {
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-dead-letter-exchange"] = "atoo.dlx",
                ["x-dead-letter-routing-key"] = queue,
                // Dans atoo-infra, c'est une politique (« limite-de-livraisons ») ; même effet.
                ["x-delivery-limit"] = 5,
            });
            await channel.QueueDeclareAsync($"{queue}.dlq", durable: true, exclusive: false, autoDelete: false,
                new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
            await channel.QueueBindAsync($"{queue}.dlq", "atoo.dlx", queue);
        }
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public Task<IConnection> ConnectAsync() => new ConnectionFactory
    {
        HostName = _container.Hostname,
        Port = _container.GetMappedPublicPort(5672),
        UserName = "sejour",
        Password = Password,
    }.CreateConnectionAsync();

    /// <summary>Réglages qui branchent le service sur ce RabbitMQ.</summary>
    public Dictionary<string, string> Settings() => new()
    {
        ["RabbitMq:Enabled"] = "true",
        ["RabbitMq:Host"] = _container.Hostname,
        ["RabbitMq:Port"] = _container.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RabbitMq:VirtualHost"] = "/",
        ["RabbitMq:Password"] = Password,
    };
}

[Collection(PostgresTestGroup.Name)]
public sealed class RabbitMqWiringTests(PostgresFixture database, RabbitMqFixture rabbit) : IClassFixture<RabbitMqFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Des_droits_publies_dans_la_file_ouvrent_les_demandes_puis_le_message_est_retire()
    {
        using var api = new StayApi(database, rabbit.Settings());
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        using var staff = api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: person.ToString()));
        staff.DefaultRequestHeaders.Add("X-Establishment-Id", hotel.ToString());

        await PublishAsync(Encoding.UTF8.GetBytes(TestMessages.Envelope("staff.access.updated",
            TestMessages.StaffAccess(hotel, person, ["stay.requests"]))));

        await EventuallyAsync(async () => (await staff.GetAsync($"{StayScenario.Prefix}/hotel/requests")).StatusCode == HttpStatusCode.OK);
        await EventuallyAsync(async () => await CountAsync(RabbitMqFixture.Queue) == 0);
        Assert.Equal(0u, await CountAsync($"{RabbitMqFixture.Queue}.dlq"));
    }

    [Fact]
    public async Task Une_arrivee_publiee_dans_la_file_des_reservations_ouvre_les_demandes_du_voyageur()
    {
        using var api = new StayApi(database, rabbit.Settings());
        var (reservation, hotel, guest) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var reference = $"ATOO-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        using var client = api.ClientFor(TestTokens.Client(guest.ToString()));

        await PublishAsync(Encoding.UTF8.GetBytes(TestMessages.Envelope("stay.checked_in",
            TestMessages.CheckedIn(reservation, reference, hotel, guest))), RabbitMqFixture.ReservationQueue);

        await EventuallyAsync(async () => (await client.PostAsJsonAsync(
            $"{StayScenario.Prefix}/client/stays/{reference}/requests",
            new { category = "ROOM_SERVICE", message = "Deux serviettes" })).StatusCode == HttpStatusCode.Created);
        await EventuallyAsync(async () => await CountAsync(RabbitMqFixture.ReservationQueue) == 0);
        Assert.Equal(0u, await CountAsync($"{RabbitMqFixture.ReservationQueue}.dlq"));
    }

    [Fact]
    public async Task Un_message_inutilisable_part_tout_de_suite_en_file_d_erreur_intact()
    {
        using var api = new StayApi(database, rabbit.Settings());
        _ = api.Services; // démarre le service, donc sa lecture de la file
        var garbage = Encoding.UTF8.GetBytes("{\"pas\":\"une enveloppe\"}");

        await PublishAsync(garbage);

        await EventuallyAsync(async () => await CountAsync($"{RabbitMqFixture.Queue}.dlq") >= 1);
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        var parked = await channel.BasicGetAsync($"{RabbitMqFixture.Queue}.dlq", autoAck: true);
        // Intact, pour que l'équipe puisse l'examiner et le rejouer.
        Assert.Equal(garbage, parked!.Body.ToArray());
    }

    private async Task PublishAsync(byte[] body, string queue = RabbitMqFixture.Queue)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.BasicPublishAsync(string.Empty, queue, mandatory: true,
            new BasicProperties { Persistent = true, ContentType = "application/json" }, body);
    }

    private async Task<uint> CountAsync(string queue)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        return await channel.MessageCountAsync(queue);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "La condition n'est pas devenue vraie à temps.");
            await Task.Delay(200);
        }
    }
}
