using PulseLab.Core;

namespace PulseLab.Tests;

public class ReactionTests
{
    [Fact]
    public void ValidateRangesAndNormalizeSrgb()
    {
        var defaults = new ReactionSettings();
        defaults.Validate();
        Assert.Equal("#00FF00", ReactionSettings.ColorHex("0, 255, 0"));
        Assert.Equal("#ABCDEF", ReactionSettings.ColorHex("abcdef"));
        Assert.Equal(21, ReactionSettings.Contrast("#000000", "#FFFFFF"), 8);
        foreach (string value in new[] { "#FFF", "", "blue", "256,0,0", "00FFGG", "FFFFFFFF" })
            Assert.Null(ReactionSettings.ColorHex(value));
        (defaults with { MinSeconds = .5, MaxSeconds = 10, Trials = 100 }).Validate();
        foreach (var invalid in new[] { defaults with { Trials = 0 }, defaults with { Trials = 101 },
            defaults with { Background = defaults.Stimulus }, defaults with { Stimulus = "white" },
            defaults with { MaxSeconds = 1.5 }, defaults with { MinSeconds = 4.2 },
            defaults with { MinSeconds = .49 }, defaults with { MaxSeconds = 10.1 },
            defaults with { MaxSeconds = double.NaN }, defaults with { Input = (ReactionInput)99 } })
            Assert.Throws<ArgumentException>(invalid.Validate);
    }

    [Fact]
    public void StatsRetainTailAndUsePopulationDeviation()
    {
        Assert.Null(ReactionStats.Compute([]));
        Assert.Equal(new ReactionStats(1, 80, 80, 80, 80, 0, 0), ReactionStats.Compute([80]));
        Assert.Equal(new ReactionStats(4, 5, 5, 2, 8, Math.Sqrt(5), 3), ReactionStats.Compute([6, 2, 8, 4]));
        var odd = ReactionStats.Compute([150, 190, 5000])!;
        Assert.Equal(190, odd.Median);
        Assert.Equal(5000, odd.Worst);
        Assert.Equal(1780, odd.Mean);
        Assert.Throws<ArgumentException>(() => ReactionStats.Compute([-1]));
    }

    [Fact]
    public void EdgeGateRetryLatePresentAndAutomaticAdvance()
    {
        var test = new ReactionTest(new(Trials: 2, Input: ReactionInput.Space), 1000);
        void Key(bool down, long ticks) => test.Input(ReactionInput.Space, down, ticks);
        test.Input(ReactionInput.Left, true, 0);
        Assert.Equal(ReactionPhase.Ready, test.Phase);
        Key(true, 1);
        Key(true, 2);
        Assert.Equal(ReactionPhase.Waiting, test.Phase);
        test.Background(3, 2000);
        Key(false, 4);
        Key(true, 5);
        Key(true, 6);
        Assert.Equal(ReactionPhase.TooSoon, test.Phase);
        Key(false, 7);
        Key(true, 8);
        test.Background(10, 2000);
        Key(false, 20);
        test.Stimulus(2010, 2020);
        Key(true, 2019);
        Assert.Equal(ReactionPhase.TooSoon, test.Phase);
        Assert.Empty(test.Trials);
        Key(false, 2100);
        Key(true, 2200);
        test.Background(2220, 2000);
        Key(false, 2230);
        test.Stimulus(4220, 4230);
        Key(true, 4400);
        Assert.Equal(ReactionPhase.Feedback, test.Phase);
        Assert.Equal(2, Assert.Single(test.Trials).FalseStarts);
        Assert.Equal(170, test.Trials[0].ResponseMs(1000, ReactionClock.Refresh));
        test.EndFeedback();
        test.Background(5300, 2000);
        Key(true, 5310);
        Assert.Equal(ReactionPhase.Waiting, test.Phase);
        Key(false, 5400);
        test.Stimulus(7300, null);
        Key(true, 7500);
        test.EndFeedback();
        Assert.Equal(ReactionPhase.Complete, test.Phase);
        Assert.Equal(200, test.Trials[1].ResponseMs(1000, ReactionClock.Present));
        Assert.Equal(0, test.Trials[1].FalseStarts);
    }

    [Fact]
    public void GuessesAndMissedColoursRepeatTheTrial()
    {
        var test = new ReactionTest(new(Trials: 1), 1000);
        void Press(long ticks)
        {
            test.Input(ReactionInput.Left, true, ticks);
            test.Input(ReactionInput.Left, false, ticks + 1);
        }
        void Colour(long present, long? refresh)
        {
            Press(present - 2000);
            test.Background(present - 1990, 1990);
            test.Stimulus(present, refresh);
        }

        // 99 ms after the later of the two clocks is a guess.
        Colour(10_000, 10_010);
        Press(10_109);
        Assert.Equal(ReactionPhase.TooSoon, test.Phase);
        Colour(20_010, 20_000);
        Press(20_109);
        Assert.Equal(ReactionPhase.TooSoon, test.Phase);

        // Nothing for three seconds, once by the timer and once with a press that came too late.
        Colour(30_000, 30_010);
        Assert.Equal(33_000, test.Latest);
        test.Miss();
        Assert.Equal(ReactionPhase.Missed, test.Phase);
        Assert.Throws<InvalidOperationException>(test.Miss);
        Colour(40_000, null);
        Press(43_001);
        Assert.Equal(ReactionPhase.Missed, test.Phase);
        Assert.Empty(test.Trials);

        Colour(50_000, 50_010);
        Press(50_110);
        var trial = Assert.Single(test.Trials);
        Assert.Equal((2, 2, 100d), (trial.FalseStarts, trial.Missed, trial.ResponseMs(1000, ReactionClock.Refresh)));
        test.EndFeedback();
        Assert.Equal(ReactionPhase.Complete, test.Phase);
    }

    private static ReactionSession Session(params ReactionTrial[] trials) => new(DateTimeOffset.UtcNow, new(Trials: trials.Length),
        new("Monitor", "DISPLAY1", 1920, 1080, 240), "D3D11", "Exclusive", "Windows", 1000, trials);

    private static ReactionTrial Trial(int index, int present, int? refresh, int input, int missed = 0) =>
        new(index * 10_000, 2000, index * 10_000 + present, index * 10_000 + refresh, index * 10_000 + input, 0, missed);

    [Fact]
    public void OneSessionUsesOneClock()
    {
        var all = Session(Trial(0, 2000, 2010, 2210), Trial(1, 2000, 2010, 2230));
        Assert.Equal(ReactionClock.Refresh, all.Clock);
        Assert.Equal([200, 220], all.Times);

        // One trial without a refresh time moves the whole session to the other clock.
        var one = Session(Trial(0, 2000, 2010, 2210), Trial(1, 2000, null, 2230));
        Assert.Equal(ReactionClock.Present, one.Clock);
        Assert.Equal([210, 230], one.Times);
        Assert.Contains("\"Clock\": \"Present\"", one.ToJson());
        string[] rows = one.ToCsv().Split("\r\n");
        Assert.EndsWith(",score,clock,missed", rows[0]);
        Assert.StartsWith("1,2000.0000,210.0000,", rows[1]);
        Assert.EndsWith(",Present,0", rows[1]);
        Assert.Equal(one.Times, ReactionSession.Parse(one.ToJson()).Times);
    }

    [Fact]
    public void OlderSessionsFollowTheSameLimits()
    {
        var session = Session(Trial(0, 2000, 2000, 2040), Trial(1, 2000, 2000, 2100), Trial(2, 2000, 2000, 2300, missed: 1),
            Trial(3, 2000, 2000, 5000), Trial(4, 2000, 2000, 5001));
        Assert.Equal([100, 300, 3000], session.Times);
        Assert.Equal((1, 2, 300d), (session.FalseStarts, session.Missed, session.Stats!.Median));
        Assert.Null(session.Score.Score);

        // Files from before the count of missed trials was saved.
        string old = string.Join('\n', session.ToJson().Split('\n').Where(line => !line.Contains("\"Missed\"")))
            .Replace("\"FalseStarts\": 0,", "\"FalseStarts\": 0");
        Assert.Equal(1, ReactionSession.Parse(old).Missed);

        // A press between the two clocks was possible before, and on the later clock it lies before the colour.
        var early = Session(Trial(0, 2010, 2000, 2005), Trial(1, 2010, null, 2200));
        Assert.Equal([190], ReactionSession.Parse(early.ToJson()).Times);
        Assert.Null(Session(Trial(0, 2000, 2000, 2040)).Stats);
    }

    [Fact]
    public void AbortIsTerminal()
    {
        var test = new ReactionTest(new(), 1000);
        test.Input(ReactionInput.Left, true, 1);
        test.Abort();
        test.Input(ReactionInput.Left, false, 2);
        test.Input(ReactionInput.Left, true, 3);
        Assert.Equal(ReactionPhase.Aborted, test.Phase);
        Assert.Empty(test.Trials);
    }

    [Fact]
    public void RoundTripRecomputesStatisticsAndRejectsPartialOrCorruptData()
    {
        var session = new ReactionSession(DateTimeOffset.UtcNow, new(Trials: 1, Label: "=A,\"B\""),
            new("Monitor", "DISPLAY1", 1920, 1080, 239.9), "D3D11", "Borderless", "Windows", 10_000_000,
            [new(10, 1500, 15_000_010, null, 16_925_010, 2)]);
        string json = session.ToJson();
        var saved = ReactionSession.Parse(json);
        Assert.Equal(json, saved.ToJson());
        Assert.Equal(192.5, saved.Stats!.Median);
        Assert.Equal(2, saved.FalseStarts);
        Assert.Contains("1,1500.0000,192.5000,2,", saved.ToCsv());
        Assert.Contains("\"'=A,\"\"B\"\"\"", saved.ToCsv());
        Assert.Throws<InvalidDataException>(() => ReactionSession.Parse(json.Replace("16925010", "100")));
        Assert.Throws<InvalidDataException>(() => (session with { Trials = [] }).ToJson());
        Assert.Throws<InvalidDataException>(() => (session with { QpcFrequency = 0 }).ToJson());
        foreach (string bad in new[] { "null", "[]", "{", "{}", "{\"Schema\":1}", "{\"Schema\":2}" })
            Assert.Throws<InvalidDataException>(() => ReactionSession.Parse(bad));
    }
}
