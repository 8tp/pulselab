using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseLab.Core;

public enum ReactionInput { Left, Right, Middle, X1, X2, Space }

public sealed record ReactionSettings(string Background = "#000000", string Stimulus = "#00FF00",
    int Trials = 10, double MinSeconds = 1.5, double MaxSeconds = 4,
    ReactionInput Input = ReactionInput.Left, string Label = "")
{
    public static string? ColorHex(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.StartsWith('#') && text.Length == 7 && !text.Contains(',')) text = text[1..];
        if (text.Length == 6 && text.All(char.IsAsciiHexDigit)) return "#" + text.ToUpperInvariant();
        if (text.Split(',') is [var red, var green, var blue] &&
            byte.TryParse(red.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(green.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(blue.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var b))
            return $"#{r:X2}{g:X2}{b:X2}";
        return null;
    }

    public void Validate()
    {
        if (Background == null || Stimulus == null || Background != ColorHex(Background) ||
            Stimulus != ColorHex(Stimulus) || Background == Stimulus)
            throw new ArgumentException("Expected distinct #RRGGBB colors.");
        if (Trials is < 1 or > 100 || !(0.5 <= MinSeconds && MinSeconds < MaxSeconds && MaxSeconds <= 10))
            throw new ArgumentException("Invalid trial count or wait range.");
        if (!Enum.IsDefined(Input) || Label == null || Label.Length > 160 || Label.Any(char.IsControl))
            throw new ArgumentException("Invalid input or label.");
    }

    public static double Contrast(string first, string second)
    {
        static double Linear(byte b)
        {
            double v = b / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        static double Luminance(string s)
        {
            var rgb = Convert.FromHexString(s.AsSpan(1));
            return .2126 * Linear(rgb[0]) + .7152 * Linear(rgb[1]) + .0722 * Linear(rgb[2]) + .05;
        }
        double ratio = Luminance(first) / Luminance(second);
        return Math.Max(ratio, 1 / ratio);
    }
}

public sealed record ReactionDisplay(string Name, string Source, int Width, int Height, double? Hertz);

/// <summary>What the times of a session start from: the refresh that showed the colour, or the moment Present returned.</summary>
public enum ReactionClock { Present, Refresh }

/// <summary>FalseStarts and Missed count the attempts before this one that had to be repeated.</summary>
public sealed record ReactionTrial(long BackgroundQpc, double RequestedWaitMs, long PresentReturnQpc,
    long? RefreshQpc, long InputQpc, int FalseStarts, int Missed = 0)
{
    /// <summary>Nobody sees a colour and presses faster than this, so an earlier press was a guess.</summary>
    public const double FastestMs = 100;

    /// <summary>After this long without a press the trial is repeated.</summary>
    public const double SlowestMs = 3000;

    /// <summary>
    /// The two clocks can be a frame or more apart, so one session never mixes them. The refresh is closer to what
    /// the eye sees, but it counts only when Windows reported it for every trial.
    /// </summary>
    public static ReactionClock ClockOf(IEnumerable<ReactionTrial> trials) =>
        trials.All(t => t.RefreshQpc.HasValue) ? ReactionClock.Refresh : ReactionClock.Present;

    public long Onset(ReactionClock clock) => clock == ReactionClock.Refresh && RefreshQpc is long refresh ? refresh : PresentReturnQpc;
    public double WaitMs(long frequency, ReactionClock clock) => (Onset(clock) - BackgroundQpc) * 1000d / frequency;
    public double ResponseMs(long frequency, ReactionClock clock) => (InputQpc - Onset(clock)) * 1000d / frequency;
}

public sealed record ReactionStats(int Count, double Median, double Mean, double Best, double Worst,
    double StandardDeviation, double Iqr)
{
    public static ReactionStats? Compute(IEnumerable<double> times)
    {
        var values = times.Order().ToArray();
        if (values.Length == 0) return null;
        if (values.Any(v => !double.IsFinite(v) || v < 0)) throw new ArgumentException("Invalid response.");
        double Quantile(double q)
        {
            double position = (values.Length - 1) * q;
            int i = (int)position;
            return values[i] + (values[(int)Math.Ceiling(position)] - values[i]) * (position - i);
        }
        double mean = values.Average();
        return new(values.Length, Quantile(.5), mean, values[0], values[^1],
            Math.Sqrt(values.Average(x => (x - mean) * (x - mean))), Quantile(.75) - Quantile(.25));
    }
}

public sealed record ReactionSession(DateTimeOffset StartedUtc, ReactionSettings Settings, ReactionDisplay Display,
    string Renderer, string FullscreenMode, string OperatingSystem, long QpcFrequency, ReactionTrial[] Trials)
{
    public int Schema => 1;
    public ReactionClock Clock => ReactionTrial.ClockOf(Trials);

    /// <summary>The test repeats a trial with an impossible time. Should a file hold one, it is counted the same way.</summary>
    public int FalseStarts => Trials.Sum(t => t.FalseStarts) + Responses.Count(ms => ms < ReactionTrial.FastestMs);
    public int Missed => Trials.Sum(t => t.Missed) + Responses.Count(ms => ms > ReactionTrial.SlowestMs);

    /// <summary>The response times that count, in order.</summary>
    [JsonIgnore]
    public IReadOnlyList<double> Times => [.. Responses.Where(ms => ms is >= ReactionTrial.FastestMs and <= ReactionTrial.SlowestMs)];
    public ReactionStats? Stats => ReactionStats.Compute(Times);
    public ScoreResult Score => Scoring.Reaction(this);

    private IEnumerable<double> Responses
    {
        get
        {
            var clock = Clock;
            return Trials.Select(t => t.ResponseMs(QpcFrequency, clock));
        }
    }

    public void Validate()
    {
        if (Settings == null || Display == null || Display.Width <= 0 || Display.Height <= 0 ||
            Display.Hertz is <= 0 || string.IsNullOrWhiteSpace(Display.Name) || string.IsNullOrWhiteSpace(Display.Source) ||
            string.IsNullOrWhiteSpace(Renderer) || string.IsNullOrWhiteSpace(OperatingSystem) ||
            string.IsNullOrWhiteSpace(FullscreenMode) || StartedUtc == default || QpcFrequency <= 0 ||
            Trials == null || Settings.Trials != Trials.Length) throw new InvalidDataException("Incomplete session.");
        Settings.Validate();
        long previous = 0;
        foreach (var t in Trials)
        {
            if (t == null || t.BackgroundQpc < previous || t.PresentReturnQpc < t.BackgroundQpc ||
                t.RefreshQpc < t.BackgroundQpc || t.InputQpc < (t.RefreshQpc ?? t.PresentReturnQpc) ||
                t.FalseStarts is < 0 or > 1_000_000 || t.Missed is < 0 or > 1_000_000 ||
                !(t.RequestedWaitMs >= Settings.MinSeconds * 1000 && t.RequestedWaitMs <= Settings.MaxSeconds * 1000))
                throw new InvalidDataException("Invalid trial.");
            previous = t.InputQpc;
        }
    }

    public string ToJson()
    {
        Validate();
        return JsonSerializer.Serialize(this, ReactionJson.Default.ReactionSession);
    }

    public static ReactionSession Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("Schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var version) || version != 1)
                throw new InvalidDataException("Unknown reaction schema.");
            var session = doc.Deserialize(ReactionJson.Default.ReactionSession)!;
            session.Validate();
            return session;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid reaction data.", ex);
        }
    }

    public string ToCsv()
    {
        Validate();
        static string Cell(string value)
        {
            if (value.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var rows = new StringBuilder("trial,wait_ms,response_ms,false_starts,requested_wait_ms,background_qpc,present_return_qpc,refresh_qpc,input_qpc,qpc_hz,started_utc,background,stimulus,input,monitor,source,width,height,hz,mode,renderer,os,min_s,max_s,label,score,clock,missed\r\n");
        int index = 0;
        var clock = Clock;
        string score = Score.Score?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";
        foreach (var t in Trials)
        {
            rows.Append(CultureInfo.InvariantCulture, $"{++index},{t.WaitMs(QpcFrequency, clock):F4},{t.ResponseMs(QpcFrequency, clock):F4},{t.FalseStarts},{t.RequestedWaitMs:R},{t.BackgroundQpc},{t.PresentReturnQpc},{t.RefreshQpc},{t.InputQpc},{QpcFrequency},{StartedUtc:O},");
            rows.Append(CultureInfo.InvariantCulture, $"{Settings.Background},{Settings.Stimulus},{Settings.Input},{Cell(Display.Name)},{Cell(Display.Source)},{Display.Width},{Display.Height},{Display.Hertz:R},{Cell(FullscreenMode)},{Cell(Renderer)},{Cell(OperatingSystem)},{Settings.MinSeconds:R},{Settings.MaxSeconds:R},{Cell(Settings.Label)},{score},{clock},{t.Missed}\r\n");
        }
        return rows.ToString();
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ReactionSession))]
internal partial class ReactionJson : JsonSerializerContext;

public enum ReactionPhase { Ready, Waiting, Stimulus, TooSoon, Missed, Feedback, Complete, Aborted }

/// <summary>Single consumer. Input edges may have arrived while Present was still in progress.</summary>
public sealed class ReactionTest
{
    private readonly List<ReactionTrial> _trials = [];
    private readonly ReactionSettings _settings;
    private readonly long _frequency;
    private int _early, _missed;
    private long _background, _present, _earliest;
    private long? _refresh;
    private double _delay;
    private bool _held;

    public ReactionTest(ReactionSettings settings, long frequency)
    {
        settings.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        _settings = settings;
        _frequency = frequency;
    }

    public ReactionPhase Phase { get; private set; }
    public IReadOnlyList<ReactionTrial> Trials => _trials;

    /// <summary>The trial on screen is repeated when nothing was pressed by then.</summary>
    public long Latest { get; private set; }

    public void Input(ReactionInput input, bool down, long ticks)
    {
        if (input != _settings.Input || down == _held) return;
        _held = down;
        if (!down) return;
        switch (Phase)
        {
            case ReactionPhase.Ready or ReactionPhase.TooSoon or ReactionPhase.Missed:
                Phase = ReactionPhase.Waiting;
                break;
            case ReactionPhase.Waiting:
            case ReactionPhase.Stimulus when ticks < _earliest:
                _early++;
                Phase = ReactionPhase.TooSoon;
                break;
            case ReactionPhase.Stimulus when ticks > Latest:
                Miss();
                break;
            case ReactionPhase.Stimulus:
                _trials.Add(new(_background, _delay, _present, _refresh, ticks, _early, _missed));
                _early = _missed = 0;
                Phase = ReactionPhase.Feedback;
                break;
        }
    }

    public void Background(long ticks, double delayMs)
    {
        if (Phase != ReactionPhase.Waiting) throw new InvalidOperationException();
        _background = ticks;
        _delay = delayMs;
    }

    public void Stimulus(long presentReturn, long? refresh)
    {
        if (Phase != ReactionPhase.Waiting) throw new InvalidOperationException();
        _present = presentReturn;
        _refresh = refresh;

        // Which clock the session uses is known only at the end, so a press has to be within the limits on both.
        long seen = refresh ?? presentReturn;
        _earliest = Math.Max(presentReturn, seen) + (long)Math.Ceiling(ReactionTrial.FastestMs * _frequency / 1000);
        Latest = Math.Min(presentReturn, seen) + (long)(ReactionTrial.SlowestMs * _frequency / 1000);
        Phase = ReactionPhase.Stimulus;
    }

    /// <summary>Nothing was pressed while the colour was on screen.</summary>
    public void Miss()
    {
        if (Phase != ReactionPhase.Stimulus) throw new InvalidOperationException();
        _missed++;
        Phase = ReactionPhase.Missed;
    }

    public void EndFeedback()
    {
        if (Phase != ReactionPhase.Feedback) throw new InvalidOperationException();
        Phase = _trials.Count == _settings.Trials ? ReactionPhase.Complete : ReactionPhase.Waiting;
    }

    public void Abort() => Phase = ReactionPhase.Aborted;
}
