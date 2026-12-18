using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Tests.Domain;

public sealed class StayFeedbackTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Guest = Guid.NewGuid();

    private static StayContext Stay(StayPresence presence) => new("ATOO-7", Guid.NewGuid(), "Awa Traoré", null, presence);

    [Theory]
    [InlineData(StayPresence.InHouse)]
    [InlineData(StayPresence.Departed)]
    public void On_note_pendant_le_sejour_ou_apres_le_depart(StayPresence presence)
    {
        var feedback = StayFeedback.Create(Stay(presence), Guest, 4, "  Très bon accueil  ", Now);

        Assert.Equal(4, feedback.Rating);
        Assert.Equal("Très bon accueil", feedback.Comment);
        Assert.Equal(Now, feedback.UpdatedAt);
    }

    [Fact]
    public void Les_points_coches_sont_gardes_a_part_sans_doublon()
    {
        var feedback = StayFeedback.Create(Stay(StayPresence.InHouse), Guest, 2, "Trop de bruit la nuit", Now, ["bruit", " attente ", "bruit"]);

        Assert.Equal(["bruit", "attente"], feedback.Tags);
        Assert.Equal("Trop de bruit la nuit", feedback.Comment);
    }

    [Fact]
    public void Sans_points_la_liste_est_vide()
    {
        Assert.Empty(StayFeedback.Create(Stay(StayPresence.InHouse), Guest, 5, null, Now).Tags);
    }

    [Theory]
    [InlineData("<script>")]
    [InlineData("Propreté")]
    [InlineData("")]
    public void Un_point_inconnu_est_refuse(string tag)
    {
        var error = Assert.Throws<RuleException>(() => StayFeedback.Create(Stay(StayPresence.InHouse), Guest, 4, null, Now, [tag]));

        Assert.Equal(RuleCode.InvalidTag, error.Code);
    }

    [Fact]
    public void Six_points_au_plus()
    {
        string[] seven = ["accueil", "proprete", "confort", "calme", "emplacement", "rapport_qualite_prix", "prix"];

        var error = Assert.Throws<RuleException>(() => StayFeedback.Create(Stay(StayPresence.InHouse), Guest, 4, null, Now, seven));

        Assert.Equal(RuleCode.InvalidTag, error.Code);
    }

    [Fact]
    public void Pas_d_avis_avant_l_arrivee()
    {
        var error = Assert.Throws<RuleException>(() => StayFeedback.Create(Stay(StayPresence.NotArrived), Guest, 5, null, Now));

        Assert.Equal(RuleCode.StayNotStarted, error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-3)]
    public void La_note_va_de_1_a_5(int rating)
    {
        var error = Assert.Throws<RuleException>(() => StayFeedback.Create(Stay(StayPresence.InHouse), Guest, rating, null, Now));

        Assert.Equal(RuleCode.InvalidRating, error.Code);
    }

    [Fact]
    public void Un_commentaire_trop_long_est_refuse_pas_coupe_en_silence()
    {
        var stay = Stay(StayPresence.InHouse);

        Assert.Equal(StayFeedback.CommentMaxLength,
            StayFeedback.Create(stay, Guest, 3, new string('a', StayFeedback.CommentMaxLength), Now).Comment!.Length);

        var error = Assert.Throws<RuleException>(() =>
            StayFeedback.Create(stay, Guest, 3, new string('a', StayFeedback.CommentMaxLength + 1), Now));
        Assert.Equal(RuleCode.CommentTooLong, error.Code);
    }

    [Fact]
    public void Le_nouvel_avis_remplace_le_precedent_et_un_commentaire_vide_s_efface()
    {
        var stay = Stay(StayPresence.InHouse);
        var feedback = StayFeedback.Create(stay, Guest, 2, "Bruyant", Now);

        feedback.Rate(stay, 5, "   ", Now.AddDays(1));

        Assert.Equal(5, feedback.Rating);
        Assert.Null(feedback.Comment);
        Assert.Equal(Now, feedback.CreatedAt);
        Assert.Equal(Now.AddDays(1), feedback.UpdatedAt);
    }
}
