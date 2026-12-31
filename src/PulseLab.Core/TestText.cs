namespace PulseLab.Core;

/// <summary>What the runs of a test mean, in words.</summary>
public static class TestText
{
    public static string Phase(TestPhase phase) => Loc.T(phase switch
    {
        TestPhase.Changed => "test.changed",
        TestPhase.Back => "test.back",
        _ => "test.before",
    });

    public static string Change(string change) => change switch
    {
        "Receiver" => Loc.T("try.wireless"),
        "Port" => Loc.T("try.port"),
        "Power" => Loc.T("try.power"),
        "Driver" => Loc.T("test.driver"),
        "Interrupts" => Loc.T("try.interrupts"),
        "Bios" => "BIOS",
        _ => Loc.T("test.other"),
    };

    /// <summary>What to do next, or how the test ended.</summary>
    public static string Title(ChangeTest test) => test.Next is { } next
        ? test.Late(next).Count is > 0 and int done ? $"{Phase(next)}: {done} / {ChangeTest.RunsPerPhase}"
            : Loc.T(next switch { TestPhase.Changed => "test.now.changed", TestPhase.Back => "test.now.back", _ => "test.now.before" })
        : Loc.T(test.Verdict switch
        {
            TestVerdict.Fewer => "test.fewer",
            TestVerdict.More => "test.more",
            TestVerdict.NoDifference => "test.same",
            _ => "test.unsure",
        });

    public static string Detail(ChangeTest test)
    {
        if (test.Next is { } next) return Loc.T(next == TestPhase.Before || test.Late(next).Count > 0 ? "test.hint.before" : "test.hint.changed");
        var (low, high) = test.Difference;
        var late = test.Runs.Where(r => r.Counts).Select(r => r.Late).DefaultIfEmpty(0).ToArray();
        return test.Verdict switch
        {
            TestVerdict.Fewer or TestVerdict.More => Loc.T("test.medians", Number(test.Median(TestPhase.Changed)), Number(test.Median(TestPhase.Before, TestPhase.Back))),
            TestVerdict.NoDifference => Loc.T("test.same.detail", Number(Math.Max(-low, high))),
            TestVerdict.NotUndone => Loc.T("test.notUndone"),
            TestVerdict.Incomplete => Loc.T("test.incomplete"),
            _ => Loc.T("test.spread", Number(late.Min()), Number(late.Max())),
        };
    }

    /// <summary>What stands behind the verdict, or what to do about it.</summary>
    public static string? Tip(ChangeTest test) => test.Verdict switch
    {
        TestVerdict.Fewer or TestVerdict.More => Loc.T("test.chance"),
        TestVerdict.Unsure or TestVerdict.NotUndone => Loc.T("test.quiet"),
        _ => null,
    };

    /// <summary>Why a run was not counted.</summary>
    public static string Refusal(TestRun run) => run.Refusal switch
    {
        TestRefusal.OtherMouse => Loc.T("compare.otherDevice"),
        TestRefusal.OtherRate => Loc.T("compare.otherRate"),
        TestRefusal.Doubtful => ResultText.Issues(run.Run.Flags).FirstOrDefault() ?? Loc.T("compare.invalid"),
        _ => "",
    };

    private static string Number(double value) => value.ToString("#,0.#", Loc.CurrentCulture);
}
