using MisakiSharp;

namespace MoonTTS.Engine.Kokoro;

/* File Structure:
        - Phonemize(string text, string voiceId, bool isZhV11) : string
        - NormalizeText(string text) : string
        - GetEnglishG2P(bool british) : EnglishG2P
        - GetEspeakG2P(string lang) : EspeakG2P
*/

/* Thread-safe lazy wrapper over MisakiSharp G2P phonemizers for all 9 Kokoro language prefixes */
internal static class KokoroPhonemizer
{
    private static readonly object s_lock = new();
    private static EnglishG2P? s_enUs;
    private static EnglishG2P? s_enGb;
    private static readonly Dictionary<string, EspeakG2P> s_espeak = new(StringComparer.OrdinalIgnoreCase);

    /* Converts raw input text into Kokoro phonemes based on the voice ID language prefix and model version */
    public static string Phonemize(string text, string voiceId, bool isZhV11)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        string normalized = NormalizeText(text);
        char prefix = string.IsNullOrEmpty(voiceId) ? 'a' : char.ToLowerInvariant(voiceId[0]);

        return prefix switch
        {
            'a' => GetEnglishG2P(british: false).Phonemize(normalized).Item1,
            'b' => GetEnglishG2P(british: true).Phonemize(normalized).Item1,
            'j' => JapaneseG2P.Phonemize(normalized),
            'z' => PhonemizeChinese(normalized, isZhV11),
            'e' => GetEspeakG2P("es").Phonemize(normalized),
            'f' => GetEspeakG2P("fr-fr").Phonemize(normalized),
            'h' => GetEspeakG2P("hi").Phonemize(normalized),
            'i' => GetEspeakG2P("it").Phonemize(normalized),
            'p' => GetEspeakG2P("pt-br").Phonemize(normalized),
            _ => GetEnglishG2P(british: false).Phonemize(normalized).Item1
        };
    }

    /* Routes Chinese text through v1.1-zh Zhuyin or v1.0 legacy IPA with embedded English fallback */
    private static string PhonemizeChinese(string text, bool isZhV11)
    {
        lock (s_lock)
        {
            ChineseG2P.EnglishPhonemizer ??= snippet => GetEnglishG2P(british: false).Phonemize(snippet).Item1;
        }

        return isZhV11
            ? ChineseG2P.Phonemize(text)
            : ChineseG2P.PhonemizeLegacy(text);
    }

    /* Collapses carriage returns and repeated blank lines before G2P */
    private static string NormalizeText(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();

    /* Lazily instantiates US or British English MisakiSharp G2P */
    private static EnglishG2P GetEnglishG2P(bool british)
    {
        lock (s_lock)
        {
            if (british)
                return s_enGb ??= new EnglishG2P(british: true);

            return s_enUs ??= new EnglishG2P(british: false);
        }
    }

    /* Lazily instantiates distilled MisakiSharp EspeakG2P for Spanish, French, Hindi, Italian, and Portuguese */
    private static EspeakG2P GetEspeakG2P(string lang)
    {
        lock (s_lock)
        {
            if (!s_espeak.TryGetValue(lang, out EspeakG2P? g2p))
            {
                g2p = new EspeakG2P(lang);
                s_espeak[lang] = g2p;
            }
            return g2p;
        }
    }
}
