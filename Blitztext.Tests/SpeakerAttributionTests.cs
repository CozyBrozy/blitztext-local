using Blitztext.Core.Conversation;
using Blitztext.Core.Transcription;

namespace Blitztext.Tests;

public sealed class SpeakerAttributionTests
{
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void TwoSpeakersInsideOneSegmentKeepTheirWordsAndReturningVoice()
    {
        var entry = new ConversationEntry("Andere Teilnehmer", At(10), At(13), "Erstens. Zweitens! Genau.")
        {
            Words = [new(At(10), At(10.9), "Erstens."), new(At(11), At(11.8), "Zweitens!"),
                new(At(12), At(13), "Genau.")]
        };
        var turns = SpeakerAttribution.Align([entry, new("Du", At(11.9), At(12), "Mhm.")],
            [new(1, 10, 11), new(2, 11, 12), new(1, 12, 13)]);
        Assert.Equal(["Sprecher 1", "Sprecher 2", "Du", "Sprecher 1"], turns.Select(t => t.Source));
        Assert.Equal(["Erstens.", "Zweitens!", "Mhm.", "Genau."], turns.Select(t => t.Text));
    }

    [Theory]
    [InlineData("same", "Sprecher 1")]
    [InlineData("overlap", "Überlappung")]
    [InlineData("uncovered", "Nicht zugeordnet")]
    [InlineData("switch", "Sprecher unklar")]
    public void MissingOrUnusableWordTimesDoNotInventAWordAssignment(string situation, string label)
    {
        SpeakerInterval[] intervals = situation switch
        {
            "same" => [new(1, 0, 2), new(1, 0.2, 2.5)],
            "overlap" => [new(1, 0, 2), new(2, 1, 2)],
            "switch" => [new(1, 0, 1.1), new(2, 1.1, 2)],
            _ => [new(3, 5, 6)]
        };
        var turns = SpeakerAttribution.Align([new("Andere Teilnehmer", At(0), At(2), "Wörter erhalten.")
            { Words = [new(At(0), At(2), "Falscher Text")] }], intervals);
        Assert.Equal(label, Assert.Single(turns).Source);
        Assert.Equal("Wörter erhalten.", turns[0].Text);
    }

    [Fact]
    public void InvalidEngineTurnDoesNotPublish()
        => Assert.Throws<InvalidDataException>(() => SpeakerAttribution.Align([], [new(1, 0, double.NaN)]));
}
