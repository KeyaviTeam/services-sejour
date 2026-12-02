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
