using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseLab.Core;

public sealed record LanguageInfo(string Code, string Name);

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class LocalizationJsonContext : JsonSerializerContext
{
}

/// <summary>
/// The texts of the app, one JSON file per language in <c>Localization/</c>. A text that is missing appears in
/// English. The pseudo language makes every text longer, to find places where a translation would not fit.
/// Values go into <c>{0}</c>, and each text is a whole sentence, because the order of words differs between languages.
/// </summary>
public static class Loc
{
    public const string EnglishCode = "en";
    public const string PseudoCode = "qps-ploc";

    public static readonly IReadOnlyList<LanguageInfo> Languages =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("fr", "Français"),
        new("it", "Italiano"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文"),
    ];

    private const string PseudoFrom = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string PseudoTo = "áƀçďéƒĝĥíĵķļɱñöþǫŕšţüṽŵẋýžÁƁÇĎÉƑĜĤÍĴĶĻṀÑÖÞǪŔŠŢÜṼŴẊÝŽ";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> _english = LoadCatalog(EnglishCode);
    private static Dictionary<string, string> _active = _english;
    private static string _currentCode = EnglishCode;
    private static CultureInfo _currentCulture = CultureInfo.GetCultureInfo("en-US");

    public static event Action? LanguageChanged;

    public static string CurrentCode
    {
        get
        {
            lock (Gate)
            {
                return _currentCode;
            }
        }
    }

    public static CultureInfo CurrentCulture
    {
        get
        {
            lock (Gate)
            {
                return _currentCulture;
            }
        }
    }

    /// <summary>True for every real catalog language, the pseudo-locale and its common aliases.</summary>
    public static bool IsSupported(string? code)
    {
        string normalized = NormalizeCode(code);
        return normalized == PseudoCode || Languages.Any(l => string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Selects the active language. Unknown codes fall back to English; returns false if unknown.</summary>
    public static bool SetLanguage(string? code)
    {
        string normalized = NormalizeCode(code);
        bool known = normalized == PseudoCode || Languages.Any(l => string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase));
        if (!known)
        {
            normalized = EnglishCode;
        }

        Dictionary<string, string> active;
        lock (Gate)
        {
            Dictionary<string, string> english = LoadCatalog(EnglishCode);
            _english = english;
            active = normalized == PseudoCode
                ? BuildPseudoCatalog(english)
                : normalized.Equals(EnglishCode, StringComparison.OrdinalIgnoreCase)
                    ? new Dictionary<string, string>(english, StringComparer.Ordinal)
                    : Merge(english, LoadCatalog(normalized));
            _active = active;
            _currentCode = normalized == PseudoCode ? PseudoCode : CanonicalCode(normalized);
            _currentCulture = BuildCulture(_currentCode);
        }

        LanguageChanged?.Invoke();
        return known;
    }

    public static string T(string key) => T(key, []);

    public static string T(string key, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        string text;
        CultureInfo culture;
        lock (Gate)
        {
            if (!_active.TryGetValue(key, out text!) && !_english.TryGetValue(key, out text!))
            {
                text = key;
            }

            culture = _currentCulture;
        }

        if (args.Length == 0)
        {
            return text;
        }

        try
        {
            return string.Format(culture, text, args);
        }
        catch (FormatException)
        {
            return text;
        }
    }

    public static bool HasKey(string key, string? code = null)
    {
        string normalized = NormalizeCode(code ?? CurrentCode);
        if (normalized == PseudoCode)
        {
            return LoadCatalog(EnglishCode).ContainsKey(key);
        }

        lock (Gate)
        {
            if (code == null)
            {
                return _active.ContainsKey(key);
            }
        }

        return LoadCatalog(normalized).ContainsKey(key);
    }

    public static IReadOnlyCollection<string> Keys(string? code = null)
    {
        string normalized = NormalizeCode(code ?? CurrentCode);
        if (normalized == PseudoCode)
        {
            normalized = EnglishCode;
        }

        return LoadCatalog(normalized).Keys.OrderBy(static k => k, StringComparer.Ordinal).ToList();
    }

    public static string? Raw(string key, string? code = null)
    {
        string normalized = NormalizeCode(code ?? CurrentCode);
        if (normalized == PseudoCode)
        {
            normalized = EnglishCode;
        }

        return LoadCatalog(normalized).TryGetValue(key, out string? value) ? value : null;
    }

    /// <summary>Pseudo-localisation: accents every letter outside {placeholders} and brackets the text.</summary>
    public static string Pseudo(string text)
    {
        var builder = new StringBuilder(text.Length + 4);
        builder.Append('[');
        bool inPlaceholder = false;
        foreach (char c in text)
        {
            if (c == '{')
            {
                inPlaceholder = true;
                builder.Append(c);
                continue;
            }

            if (c == '}')
            {
                inPlaceholder = false;
                builder.Append(c);
                continue;
            }

            if (!inPlaceholder && c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                int index = PseudoFrom.IndexOf(c);
                builder.Append(PseudoTo[index]);
            }
            else
            {
                builder.Append(c);
            }
        }

        builder.Append(']');
        return builder.ToString();
    }

    private static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return EnglishCode;
        }

        string value = code.Trim().Replace('_', '-');
        if (value.Equals(PseudoCode, StringComparison.OrdinalIgnoreCase) || value.Equals("qps-plocm", StringComparison.OrdinalIgnoreCase) || value.Equals("en-xa", StringComparison.OrdinalIgnoreCase))
        {
            return PseudoCode;
        }

        string lower = value.ToLowerInvariant();
        return lower switch
        {
            "zh" or "zh-cn" or "zh-sg" or "zh-hans" or "zh-hans-cn" => "zh-Hans",
            "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" or "zh-hant-tw" => "zh-Hant",
            "pt" or "pt-br" => "pt-BR",
            "de" or "de-de" or "de-at" or "de-ch" => "de",
            "es" or "es-es" or "es-mx" or "es-419" => "es",
            "fr" or "fr-fr" or "fr-ca" => "fr",
            "it" or "it-it" => "it",
            "ru" or "ru-ru" => "ru",
            "ja" or "ja-jp" => "ja",
            "ko" or "ko-kr" => "ko",
            "en" or "en-us" or "en-gb" => "en",
            _ => value,
        };
    }

    private static string CanonicalCode(string normalized) =>
        Languages.FirstOrDefault(l => string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase))?.Code ?? EnglishCode;

    private static CultureInfo BuildCulture(string code)
    {
        if (code == PseudoCode)
        {
            return CultureInfo.GetCultureInfo("en-US");
        }

        try
        {
            return CultureInfo.GetCultureInfo(code);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("en-US");
        }
    }

    private static Dictionary<string, string> Merge(Dictionary<string, string> english, Dictionary<string, string> translation)
    {
        var merged = new Dictionary<string, string>(english, StringComparer.Ordinal);
        foreach ((string key, string value) in translation)
        {
            if (!string.IsNullOrEmpty(value))
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    private static Dictionary<string, string> BuildPseudoCatalog(Dictionary<string, string> english)
    {
        var pseudo = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in english)
        {
            pseudo[key] = Pseudo(value);
        }

        return pseudo;
    }

    private static Dictionary<string, string> LoadCatalog(string code)
    {
        lock (Gate)
        {
            if (Catalogs.TryGetValue(code, out Dictionary<string, string>? cached))
            {
                return cached;
            }

            var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
            Assembly assembly = typeof(Loc).Assembly;
            string? resource = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(".Localization." + code + ".json", StringComparison.OrdinalIgnoreCase));
            if (resource != null)
            {
                try
                {
                    using Stream? stream = assembly.GetManifestResourceStream(resource);
                    if (stream != null)
                    {
                        Dictionary<string, string>? parsed = JsonSerializer.Deserialize(stream, LocalizationJsonContext.Default.DictionaryStringString);
                        if (parsed != null)
                        {
                            foreach ((string key, string value) in parsed)
                            {
                                loaded[key] = value;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    // A broken catalog behaves like an empty one; English still works.
                }
            }

            Catalogs[code] = loaded;
            return loaded;
        }
    }
}
