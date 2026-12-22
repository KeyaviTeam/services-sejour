using Atoo.StayServices.Api.Supervision;

namespace Atoo.StayServices.Tests.Supervision;

/// <summary>Les règles de « Santé d'Atoo » : mêmes seuils que les alertes d'atoo-infra.</summary>
public sealed class HealthRulesTests
{
    private const HealthState O = HealthState.Ok, S = HealthState.Slow, D = HealthState.Down, U = HealthState.Unknown;

    [Theory]
    [InlineData(1, 0.2, 100, 0, HealthState.Ok)]
    [InlineData(1, 3.1, 100, 0, HealthState.Slow)]
    [InlineData(1, 3.1, 19, 0, HealthState.Ok)]          // trop peu de demandes pour conclure
    [InlineData(1, 0.2, 100, 6, HealthState.Errors)]
    [InlineData(1, 0.2, 100, 5, HealthState.Ok)]         // 5 % pile : pas encore
    [InlineData(1, 0.2, 10, 4, HealthState.Ok)]          // moins de 5 erreurs
    [InlineData(1, 3.1, 100, 50, HealthState.Errors)]    // les erreurs passent avant la lenteur
    [InlineData(0, 0.2, 100, 0, HealthState.Down)]
    [InlineData(0.8, 0.2, 100, 0, HealthState.Down)]     // un contrôle échoué sur cinq
    public void L_etat_suit_les_seuils_des_alertes(double probe, double response, double requests, double errors, HealthState expected) =>
        Assert.Equal(expected, HealthRules.StateOf(new Reading(probe, response, requests, errors)));

    [Fact]
    public void Sans_mesure_l_etat_est_inconnu_jamais_bon()
    {
        Assert.Equal(U, HealthRules.StateOf(default));
        Assert.Equal(U, HealthRules.StateOf(new Reading(null, 0.2, 100, 0)));
        // Des demandes en erreur suffisent, même sans contrôle de santé.
        Assert.Equal(HealthState.Errors, HealthRules.StateOf(new Reading(null, 0.2, 100, 60)));
    }

    [Fact]
    public void Un_service_sans_visiteur_va_bien_et_Keycloak_est_juge_sur_son_controle()
    {
        Assert.Equal(O, HealthRules.StateOf(new Reading(1, null, null, null)));
        Assert.Equal(S, HealthRules.StateOf(new Reading(1, 1.4, null, null), probedOnly: true));
    }

    [Fact]
    public void L_incident_en_cours_remonte_a_son_debut()
    {
        Assert.Equal((S, 3), HealthRules.Current([O, D, O, S, S, S]));
        Assert.Equal((O, 0), HealthRules.Current([S, S, O]));
        // Une minute sans mesure ne coupe pas l'incident, deux si.
        Assert.Equal((S, 4), HealthRules.Current([O, S, U, S, S]));
        Assert.Equal((S, 1), HealthRules.Current([S, U, U, S]));
        // Le dernier contrôle n'est pas encore arrivé.
        Assert.Equal((S, 3), HealthRules.Current([O, S, S, U]));
        Assert.Equal((U, 0), HealthRules.Current([U, U]));
        Assert.Equal((U, 0), HealthRules.Current([]));
    }

    [Fact]
    public void Les_incidents_proches_n_en_font_qu_un()
    {
        var runs = HealthRules.Runs([O, S, O, D, O, O, S]).ToArray();

        Assert.Equal([(D, 1, 3), (S, 6, 6)], runs);
        Assert.Empty(HealthRules.Runs([O, U, O]));
    }

    [Fact]
    public void La_valeur_habituelle_ignore_l_incident_et_attend_une_heure_de_mesures()
    {
        var day = Enumerable.Repeat<double?>(0.2, 20).Concat(Enumerable.Repeat<double?>(4, 6)).ToArray();

        Assert.Equal(0.2, HealthRules.Usual(day));
        Assert.Null(HealthRules.Usual(day.Take(11)));
    }

    [Fact]
    public void Une_date_n_est_annoncee_qu_avec_du_recul_et_une_vraie_pente()
    {
        var now = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        var rising = Enumerable.Range(0, 97).Select(h => (double?)(70 + (h / 24d * 4))).ToArray();

        var perDay = HealthRules.TrendPerDay(rising);
        Assert.Equal(4, perDay!.Value, 3);
        Assert.Equal(now.AddDays(1.5), HealthRules.Reaches(92, 86, perDay, now));

        Assert.Null(HealthRules.TrendPerDay(rising[..60]));                                                  // deux jours et demi
        Assert.Null(HealthRules.TrendPerDay([.. Enumerable.Range(0, 97).Select(h => (double?)(h % 2 * 30))])); // en dents de scie
        Assert.Equal(0, HealthRules.TrendPerDay([.. Enumerable.Repeat<double?>(40, 97)]));
        Assert.Null(HealthRules.Reaches(92, 60, 0, now));
        Assert.Null(HealthRules.Reaches(92, 60, 0.01, now));                                                 // pas dans l'année
        Assert.Null(HealthRules.Reaches(92, 95, 4, now));                                                    // déjà atteinte
    }
}
