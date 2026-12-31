using System.Globalization;
using System.Text.RegularExpressions;
using PulseLab.Core;

// The language belongs to the whole process, and these tests change it.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PulseLab.Tests;

public class LocalizationTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void DynamicMessagesAreFormattedAcrossCatalogsAndPseudoLocale()
    {
        try
        {
            foreach (var code in Loc.Languages.Select(l => l.Code).Append(Loc.PseudoCode))
            {
                Loc.SetLanguage(code);
                var notes = ResultText.Issues((RunIssue)1023);
                Assert.Equal(10, notes.Count);
                Assert.Contains(notes, note => note.Contains("32"));
                Assert.All(notes, note => Assert.DoesNotContain("{", note));
                Assert.DoesNotContain("{", Loc.T("note.clean", 2000, 5, 2));
                Assert.All(ScoringTests.Examples(), score => Assert.DoesNotContain("{", ResultText.ScoreTip(score)));
                Assert.Equal(Loc.T("compare.anonymous"), ResultText.Reason("anonymous trace"));
                if (code != "en") Assert.NotEqual("No late reports", Loc.T("finding.clean"));
            }
        }
        finally { Loc.SetLanguage("en"); }
    }

    [Fact]
    public void InterruptTranslationPreservesEvidenceAndSeverity()
    {
        var report = InterruptAnalysis.Build([
            new InterruptSample(0, 20000, InterruptEventKind.Dpc, 1, "driver.sys", 0),
            new InterruptSample(1, 5000, InterruptEventKind.Isr, 2, "usbxhci.sys", 0),
        ], 10000000, 10, 2, eventsLost: 13, truncated: true);
        try
        {
            foreach (var code in Loc.Languages.Select(l => l.Code).Append(Loc.PseudoCode))
            {
                Loc.SetLanguage(code);
                var rows = InterruptText.Findings(report).ToArray();
                Assert.Equal(report.Findings.Select(x => (x.Id, x.Level)), rows.Select(x => (x.Id, x.Level)));
                Assert.Contains(rows, x => x.Id == "busy-driver" && x.Title.Contains("driver.sys"));
                Assert.Contains(rows, x => x.Id == "usb-stack" && x.Title.Contains("usbxhci.sys"));
                Assert.Contains(rows, x => x.Id == "events-lost" && x.Title.Contains("13"));
                Assert.All(rows, x => Assert.DoesNotContain("{", x.Title + x.Detail));
            }
        }
        finally { Loc.SetLanguage("en"); }
    }

    [Fact]
    public void ExposesElevenLanguages()
    {
        Assert.Equal(11, Loc.Languages.Count);
        Assert.Equal("en", Loc.Languages[0].Code);
        Assert.Contains(Loc.Languages, l => l.Code == "ja");
        Assert.Contains(Loc.Languages, l => l.Code == "zh-Hant");
        Assert.Contains(Loc.Languages, l => l.Code == "pt-BR");
    }

    [Fact]
    public void EveryLanguageHasTheSameCompleteKeySet()
    {
        Loc.SetLanguage("en");
        IReadOnlyCollection<string> englishKeys = Loc.Keys("en");
        foreach (string id in new[] { "timing.title", "timing.help", "tab.timing", "tip.interval", "nav.reaction", "reaction.boundary", "reaction.begin" })
            Assert.Contains(id, englishKeys);

        foreach (LanguageInfo language in Loc.Languages)
        {
            IReadOnlyCollection<string> keys = Loc.Keys(language.Code);
            Assert.True(englishKeys.SequenceEqual(keys), $"{language.Code} key set differs from English");
            foreach (string key in keys)
            {
                string? value = Loc.Raw(key, language.Code);
                Assert.DoesNotContain("▁", value!);
                Assert.DoesNotContain("\uFFFD", value!);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{language.Code}:{key} is empty");
            }
        }
    }

    [Fact]
    public void TranslationsPreserveFormatPlaceholders()
    {
        Loc.SetLanguage("en");
        foreach (LanguageInfo language in Loc.Languages)
        {
            foreach (string key in Loc.Keys("en"))
            {
                var expected = Placeholder.Matches(Loc.Raw(key, "en")!).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
                var actual = Placeholder.Matches(Loc.Raw(key, language.Code)!).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
                Assert.True(expected.SequenceEqual(actual), $"{language.Code}:{key} placeholders differ ({string.Join(",", actual)})");
            }
        }
    }

    [Fact]
    public void TranslationsAreActuallyTranslated()
    {
        Loc.SetLanguage("en");
        int translated = 0;
        int total = 0;
        foreach (string key in Loc.Keys("en"))
        {
            total++;
            string english = Loc.Raw(key, "en")!;
            bool anyDifferent = Loc.Languages
                .Where(l => l.Code != "en")
                .Any(l => !string.Equals(Loc.Raw(key, l.Code), english, StringComparison.Ordinal));
            if (anyDifferent)
            {
                translated++;
            }
        }

        Assert.True(translated >= total - 15, $"only {translated}/{total} keys differ from English");
    }

    [Fact]
    public void SetLanguageSwitchesActiveCatalogAndRaisesEvent()
    {
        int fired = 0;
        void Handler() => fired++;
        Loc.LanguageChanged += Handler;
        try
        {
            Assert.True(Loc.SetLanguage("de"));
            Assert.Equal("de", Loc.CurrentCode);
            Assert.Equal("Maus", Loc.T("mouse.device"));
            Assert.NotEqual("Mouse", Loc.T("mouse.device"));
            Assert.Equal("de", Loc.CurrentCulture.Name);

            Assert.True(Loc.SetLanguage("zh-TW"));
            Assert.Equal("zh-Hant", Loc.CurrentCode);
            Assert.Equal("滑鼠", Loc.T("mouse.device"));

            Assert.True(Loc.SetLanguage("pt"));
            Assert.Equal("pt-BR", Loc.CurrentCode);
        }
        finally
        {
            Loc.LanguageChanged -= Handler;
            Loc.SetLanguage("en");
        }

        Assert.True(fired >= 3);
    }

    [Fact]
    public void UnknownLanguageFallsBackToEnglish()
    {
        Assert.False(Loc.SetLanguage("tlh"));
        Assert.Equal("en", Loc.CurrentCode);
        Assert.Equal("Mouse", Loc.T("mouse.device"));
        Assert.True(Loc.IsSupported("en-XA"));
        Assert.True(Loc.IsSupported("zh-CN"));
        Assert.False(Loc.IsSupported("xx-unknown"));
    }

    [Fact]
    public void PseudoLocaleExpandsTextAndKeepsPlaceholders()
    {
        Assert.True(Loc.SetLanguage("qps-ploc"));
        Assert.Equal("qps-ploc", Loc.CurrentCode);
        string pseudo = Loc.T("mouse.device");
        Assert.NotEqual("Mouse", pseudo);
        Assert.StartsWith("[", pseudo);
        Assert.EndsWith("]", pseudo);
        Assert.Contains("Ṁ", pseudo);
        Assert.Equal("[{0} · {1}]", Loc.Pseudo("{0} · {1}"));
        Assert.Equal("[Ṁáüš]", Loc.Pseudo("Maus"));
        Loc.SetLanguage("en");
    }

    [Fact]
    public void MissingKeyFallsBackToEnglishThenKeyName()
    {
        Loc.SetLanguage("de");
        Assert.Equal("Messungen", Loc.T("tab.runs"));
        Assert.Equal("does.not.exist", Loc.T("does.not.exist"));
        Assert.Null(Loc.Raw("does.not.exist"));
        Assert.False(Loc.HasKey("does.not.exist"));
        Assert.True(Loc.HasKey("tab.runs"));
        Loc.SetLanguage("en");
    }

    [Fact]
    public void FormattingUsesPlaceholdersAndCulture()
    {
        Loc.SetLanguage("en");
        Assert.Equal("Late reports: 2", Loc.T("finding.late", 2));
        Loc.SetLanguage("fr");
        Assert.Equal("1,5", string.Format(Loc.CurrentCulture, "{0:0.0}", 1.5));
        Loc.SetLanguage("en");
    }

    [Fact]
    public void DiagnosticAndSetupMessagesResolveDirectlyInEveryCatalog()
    {
        try
        {
            foreach (var locale in Loc.Languages.Select(l => l.Code).Append(Loc.PseudoCode))
            {
                Loc.SetLanguage(locale);
                foreach (string key in Loc.Keys().Where(k => k.StartsWith("timing.", StringComparison.Ordinal)
                    || k.StartsWith("setup.", StringComparison.Ordinal)))
                {
                    var value = Loc.T(key, 11, 200, 5, 4, 6);
                    Assert.NotEqual(key, value);
                    Assert.DoesNotContain("{", value);
                    if (locale == Loc.PseudoCode) Assert.StartsWith("[", value);
                    else if (locale != "en") Assert.NotEqual(Loc.Raw(key, "en"), Loc.Raw(key, locale));
                }
            }
        }
        finally { Loc.SetLanguage("en"); }
    }

    [Fact]
    public void AllLiteralCatalogReferencesExist()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PulseLab.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var keys = Loc.Keys("en").ToHashSet();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*", SearchOption.AllDirectories))
        {
            if (path.Split(Path.DirectorySeparatorChar).Any(x => x is "bin" or "obj") ||
                Path.GetExtension(path) is not (".cs" or ".xaml")) continue;
            foreach (Match match in Regex.Matches(File.ReadAllText(path),
                """(?:Loc\.T\("([\w.]+)"\s*[,)]|\{loc:T ([\w.]+)\})"""))
            {
                string id = match.Groups[1].Value + match.Groups[2].Value;
                Assert.True(keys.Contains(id), $"{path}: {id}");
            }
        }
    }
}
