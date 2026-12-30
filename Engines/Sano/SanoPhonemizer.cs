using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonTTS.Engine.Sano;

/* File Structure:
        - SanoPhonemizer (Static Class)
            - BosId
            - EosId
            - PadId
            - HeartNanoVocabulary
            - EnsureInitialized() : void
            - PhonemizeHeartNano(string text, int maxTokens) : int[]
            - PhonemizePiper(string text, SanoPiperPhonemeConfig config, string fallbackEspeakVoice, int maxTokens) : int[]
            - ApplyMisakiE2m(string phonemes) : string
            - MapHeartNanoTokens(string normalizedPhonemes, int maxTokens) : int[]
            - MapPiperPhonemesToIds(string rawIpa, SanoPiperPhonemeConfig config, int maxTokens) : int[]
            - SetEspeakVoiceIfNeeded(string espeakVoice) : void
            - PhonemizeRaw(string text, int phonemeMode) : string
            - PhonemizeClause(string clause, int phonemeMode, StringBuilder sb) : void
            - ApplyReplacements(string input, (string Old, string New)[] replacements) : string
            - ClauseOrTokenRegex() : Regex
            - SyllabicRegex() : Regex
            - LanguageFlagRegex() : Regex
            - ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) : IntPtr
            - espeak_Initialize(int output, int buflength, string? path, int options) : int
            - espeak_SetVoiceByName(string name) : int
            - espeak_TextToPhonemes(byte** textptr, int textmode, int phonememode) : byte*
*/

/* Native libespeak-ng phonemizer implementing both Heart Nano (Misaki E2M) and Clean Studio Nano (Piper NFD) frontends */
public static unsafe partial class SanoPhonemizer
{
    private const string LibraryName = "espeak-ng";
    private const int AudioOutputSynchronous = 0x02;
    private const int EspeakCharsUtf8 = 1;

    /* espeakPHONEMES_IPA (0x02) | espeakPHONEMES_TIE (0x80) with '^' tie char in bits 8..23 */
    private const int EspeakPhonemesIpaWithTie = ('^' << 8) | 0x80 | 0x02;

    /* espeakPHONEMES_IPA (0x02) without tie chars for Piper phoneme tables */
    private const int EspeakPhonemesIpaNoTie = 0x02;

    public const int PadId = 0;
    public const int BosId = 1;
    public const int EosId = 2;

    private static readonly Lock s_espeakLock = new();
    private static bool s_isInitialized;
    private static int s_resolverRegistered;
    private static string s_activeEspeakVoice = string.Empty;

    /* Frozen 62-symbol vocabulary for Heart Nano (matches pypkg/sanotts/nano_frontend.py DEFAULT_VOCABULARY) */
    public static readonly IReadOnlyDictionary<char, int> HeartNanoVocabulary = new Dictionary<char, int>
    {
        [' '] = 3, ['!'] = 4, ['"'] = 5, ['('] = 6, [')'] = 7, [','] = 8, ['.'] = 9,
        [':'] = 10, [';'] = 11, ['?'] = 12, ['A'] = 13, ['I'] = 14, ['O'] = 15, ['T'] = 16,
        ['W'] = 17, ['Y'] = 18, ['b'] = 19, ['d'] = 20, ['f'] = 21, ['h'] = 22, ['i'] = 23,
        ['j'] = 24, ['k'] = 25, ['l'] = 26, ['m'] = 27, ['n'] = 28, ['p'] = 29, ['s'] = 30,
        ['t'] = 31, ['u'] = 32, ['v'] = 33, ['w'] = 34, ['z'] = 35, ['æ'] = 36, ['ð'] = 37,
        ['ŋ'] = 38, ['ɐ'] = 39, ['ɑ'] = 40, ['ɔ'] = 41, ['ə'] = 42, ['ɛ'] = 43, ['ɜ'] = 44,
        ['ɡ'] = 45, ['ɪ'] = 46, ['ɹ'] = 47, ['ʃ'] = 48, ['ʊ'] = 49, ['ʌ'] = 50, ['ʒ'] = 51,
        ['ʤ'] = 52, ['ʧ'] = 53, ['ˈ'] = 54, ['ˌ'] = 55, ['θ'] = 56, ['ᵊ'] = 57, ['ᵻ'] = 58,
        ['—'] = 59, ['\u201C'] = 60, ['\u201D'] = 61
    };

    /* Misaki EspeakFallback E2M table for English (sorted longest-first, matches nano_frontend.py E2M) */
    private static readonly (string Old, string New)[] s_englishE2m =
    [
        ("ʔˌn\u0329", "ʔn"),
        ("ʔn\u0329", "ʔn"),
        ("a^ɪ", "I"),
        ("a^ʊ", "W"),
        ("d^ʒ", "ʤ"),
        ("e^ɪ", "A"),
        ("t^ʃ", "ʧ"),
        ("ɔ^ɪ", "Y"),
        ("ə^l", "ᵊl"),
        ("ʲo", "jo"),
        ("ʲə", "jə"),
        ("e", "A"),
        ("ʲ", ""),
        ("ɚ", "əɹ"),
        ("r", "ɹ"),
        ("x", "k"),
        ("ç", "k"),
        ("ɐ", "ə"),
        ("ɬ", "l"),
        ("\u0303", "")
    ];

    /* Initializes bundled libespeak-ng once using the co-located espeak-ng-data directory */
    public static void EnsureInitialized()
    {
        lock (s_espeakLock)
        {
            if (s_isInitialized)
                return;

            if (Interlocked.Exchange(ref s_resolverRegistered, 1) == 0)
                NativeLibrary.SetDllImportResolver(typeof(SanoPhonemizer).Assembly, ResolveLibrary);

            string baseDir = AppContext.BaseDirectory;
            string dataDir = Path.Combine(baseDir, "espeak-ng-data");
            string? pathArg = Directory.Exists(dataDir) ? baseDir : null;

            int rate = espeak_Initialize(AudioOutputSynchronous, 0, pathArg, 0);
            if (rate <= 0)
                throw new InvalidOperationException($"espeak_Initialize failed with code {rate} (dataDir='{dataDir}').");

            s_isInitialized = true;
        }
    }

    /* Converts English text into Heart Nano 62-symbol token IDs framed with BOS/EOS */
    public static int[] PhonemizeHeartNano(string text, int maxTokens = 256)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string raw;
        lock (s_espeakLock)
        {
            EnsureInitialized();
            SetEspeakVoiceIfNeeded("en-us");
            raw = PhonemizeRaw(text.Trim(), EspeakPhonemesIpaWithTie);
        }

        string normalized = ApplyMisakiE2m(raw);
        return MapHeartNanoTokens(normalized, maxTokens);
    }

    /* Converts text into Piper/Clean Studio Nano phoneme IDs framed with BOS/EOS */
    public static int[] PhonemizePiper(
        string text,
        SanoPiperPhonemeConfig config,
        string fallbackEspeakVoice,
        int maxTokens = 256)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string espeakVoice = !string.IsNullOrWhiteSpace(config.Espeak?.Voice)
            ? config.Espeak.Voice
            : fallbackEspeakVoice;

        if (string.IsNullOrWhiteSpace(espeakVoice))
            throw new InvalidOperationException("Piper phoneme config does not specify an espeak voice.");

        string raw;
        lock (s_espeakLock)
        {
            EnsureInitialized();
            SetEspeakVoiceIfNeeded(espeakVoice);
            raw = PhonemizeRaw(text.Trim(), EspeakPhonemesIpaNoTie);
        }

        return MapPiperPhonemesToIds(raw, config, maxTokens);
    }

    /* Applies Misaki EspeakFallback English symbol normalization (matches nano_frontend.py apply_e2m) */
    public static string ApplyMisakiE2m(string phonemes)
    {
        string ps = LanguageFlagRegex().Replace(phonemes, string.Empty)
            .Replace("\u0361", "^", StringComparison.Ordinal)
            .Trim();

        ps = ApplyReplacements(ps, s_englishE2m);
        ps = SyllabicRegex().Replace(ps, "ᵊ$1").Replace("\u0329", string.Empty, StringComparison.Ordinal);
        ps = ps
            .Replace("o^ʊ", "O", StringComparison.Ordinal)
            .Replace("ɜːɹ", "ɜɹ", StringComparison.Ordinal)
            .Replace("ɜː", "ɜɹ", StringComparison.Ordinal)
            .Replace("ɪə", "iə", StringComparison.Ordinal)
            .Replace("ː", string.Empty, StringComparison.Ordinal)
            .Replace("o", "ɔ", StringComparison.Ordinal)
            .Replace("ɾ", "T", StringComparison.Ordinal)
            .Replace("ʔ", "t", StringComparison.Ordinal)
            .Replace("^", string.Empty, StringComparison.Ordinal);

        return ps;
    }

    /* Maps Misaki-normalized IPA symbols to Heart Nano token IDs framed with BOS and EOS */
    public static int[] MapHeartNanoTokens(string normalizedPhonemes, int maxTokens = 256)
    {
        if (string.IsNullOrEmpty(normalizedPhonemes) || maxTokens < 3)
            return [];

        int maxBody = maxTokens - 2;
        var ids = new List<int>(Math.Min(normalizedPhonemes.Length + 2, maxTokens)) { BosId };

        foreach (char ch in normalizedPhonemes)
        {
            if (HeartNanoVocabulary.TryGetValue(ch, out int id))
            {
                ids.Add(id);
                if (ids.Count - 1 >= maxBody)
                    break;
            }
        }

        if (ids.Count <= 1)
            return [];

        ids.Add(EosId);
        return ids.ToArray();
    }

    /* Normalizes raw eSpeak IPA to NFD, merges configured vowel clusters, and maps to Piper phoneme IDs */
    public static int[] MapPiperPhonemesToIds(
        string rawIpa,
        SanoPiperPhonemeConfig config,
        int maxTokens = 256)
    {
        if (string.IsNullOrEmpty(rawIpa) || config.PhonemeIdMap.Count == 0 || maxTokens < 3)
            return [];

        string cleaned = LanguageFlagRegex().Replace(rawIpa, string.Empty).Trim();
        if (string.IsNullOrEmpty(cleaned))
            return [];

        string nfd = cleaned.Normalize(NormalizationForm.FormD);
        var rawTokens = new List<int>(nfd.Length);

        foreach (Rune rune in nfd.EnumerateRunes())
        {
            string key = rune.ToString();
            if (config.PhonemeIdMap.TryGetValue(key, out int[]? mapped) && mapped.Length > 0)
            {
                int id = mapped[0];
                if (id != PadId)
                    rawTokens.Add(id);
            }
        }

        if (rawTokens.Count == 0)
            return [];

        List<(int[] Parts, int Merged)> clusters = BuildClusterRules(config);
        int bos = config.PhonemeIdMap.TryGetValue("^", out int[]? bosArr) && bosArr.Length > 0 ? bosArr[0] : BosId;
        int eos = config.PhonemeIdMap.TryGetValue("$", out int[]? eosArr) && eosArr.Length > 0 ? eosArr[0] : EosId;

        int maxBody = maxTokens - 2;
        var result = new List<int>(Math.Min(rawTokens.Count + 2, maxTokens)) { bos };

        int i = 0;
        while (i < rawTokens.Count && result.Count - 1 < maxBody)
        {
            bool matched = false;
            foreach ((int[] parts, int mergedId) in clusters)
            {
                if (i + parts.Length > rawTokens.Count)
                    continue;

                bool allEqual = true;
                for (int j = 0; j < parts.Length; j++)
                {
                    if (rawTokens[i + j] != parts[j])
                    {
                        allEqual = false;
                        break;
                    }
                }

                if (allEqual)
                {
                    if (mergedId != PadId)
                        result.Add(mergedId);
                    i += parts.Length;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                result.Add(rawTokens[i]);
                i++;
            }
        }

        if (result.Count <= 1)
            return [];

        result.Add(eos);
        return result.ToArray();
    }

    /* Compiles NFD-normalized vowel cluster replacement rules sorted longest-first */
    private static List<(int[] Parts, int Merged)> BuildClusterRules(SanoPiperPhonemeConfig config)
    {
        var rules = new List<(int[] Parts, int Merged)>();
        if (config.VowelClusters == null || config.VowelClusters.Count == 0)
            return rules;

        foreach (string[] cluster in config.VowelClusters)
        {
            if (cluster == null || cluster.Length < 2)
                continue;

            var partIds = new List<int>(cluster.Length);
            var joinedBuilder = new StringBuilder();
            bool valid = true;

            foreach (string rawPart in cluster)
            {
                string partNfd = rawPart.Normalize(NormalizationForm.FormD);
                joinedBuilder.Append(partNfd);
                if (!config.PhonemeIdMap.TryGetValue(partNfd, out int[]? ids) || ids.Length == 0)
                {
                    valid = false;
                    break;
                }

                partIds.Add(ids[0]);
            }

            string joinedKey = joinedBuilder.ToString();
            if (valid
                && config.PhonemeIdMap.TryGetValue(joinedKey, out int[]? mergedArr)
                && mergedArr.Length > 0)
            {
                rules.Add((partIds.ToArray(), mergedArr[0]));
            }
        }

        rules.Sort((a, b) => b.Parts.Length.CompareTo(a.Parts.Length));
        return rules;
    }

    /* Switches the active libespeak-ng voice only when the target language changes */
    private static void SetEspeakVoiceIfNeeded(string espeakVoice)
    {
        if (string.Equals(s_activeEspeakVoice, espeakVoice, StringComparison.OrdinalIgnoreCase))
            return;

        int err = espeak_SetVoiceByName(espeakVoice);
        if (err != 0)
            throw new InvalidOperationException($"espeak_SetVoiceByName('{espeakVoice}') failed with code {err}.");

        s_activeEspeakVoice = espeakVoice;
    }

    /* Phonemizes text clause-by-clause while preserving punctuation and whitespace */
    private static string PhonemizeRaw(string text, int phonemeMode)
    {
        var sb = new StringBuilder(text.Length * 2);
        MatchCollection matches = ClauseOrTokenRegex().Matches(text);

        foreach (Match match in matches)
        {
            string token = match.Value;
            if (char.IsLetterOrDigit(token[0]))
            {
                PhonemizeClause(token, phonemeMode, sb);
            }
            else
            {
                sb.Append(token);
            }
        }

        return sb.ToString();
    }

    /* Invokes libespeak-ng on a contiguous word clause to preserve sentence stress and heteronym context */
    private static void PhonemizeClause(string clause, int phonemeMode, StringBuilder sb)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(clause + "\0");
        bool appendedAny = false;
        fixed (byte* pUtf8 = utf8)
        {
            byte* cur = pUtf8;
            while (cur != null && *cur != 0)
            {
                byte* ph = espeak_TextToPhonemes(&cur, EspeakCharsUtf8, phonemeMode);
                if (ph == null)
                    break;

                string? segment = Marshal.PtrToStringUTF8((IntPtr)ph);
                if (!string.IsNullOrEmpty(segment))
                {
                    if (appendedAny && !char.IsWhiteSpace(sb[^1]) && !char.IsWhiteSpace(segment[0]))
                        sb.Append(' ');

                    sb.Append(segment);
                    appendedAny = true;
                }
            }
        }
    }

    /* Sequentially applies a static replacement table to a phoneme string */
    private static string ApplyReplacements(string input, (string Old, string New)[] replacements)
    {
        string result = input;
        foreach ((string oldVal, string newVal) in replacements)
        {
            if (result.Contains(oldVal, StringComparison.Ordinal))
                result = result.Replace(oldVal, newVal, StringComparison.Ordinal);
        }

        return result;
    }

    /* Matches contiguous alphanumeric clauses (including combining marks), whitespace runs, or individual punctuation symbols */
    [GeneratedRegex(@"(?:[\p{L}\p{N}\p{M}][\p{L}\p{N}\p{M}'’]*(?:[^\S\r\n]+[\p{L}\p{N}\p{M}][\p{L}\p{N}\p{M}'’]*)*)|\s+|[^\p{L}\p{N}\p{M}\s]")]
    private static partial Regex ClauseOrTokenRegex();

    /* Matches a non-whitespace character followed by the combining syllabic mark (U+0329) */
    [GeneratedRegex(@"(\S)\u0329")]
    private static partial Regex SyllabicRegex();

    /* Matches inline eSpeak language-switch annotations such as (en) or (fr) */
    [GeneratedRegex(@"\([^)]+\)")]
    private static partial Regex LanguageFlagRegex();

    /* Resolves bundled or system libespeak-ng library across platforms */
    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
            return IntPtr.Zero;

        string baseDir = AppContext.BaseDirectory;
        (string rid, string fileName) = OperatingSystem.IsWindows()
            ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64", "libespeak-ng.dll")
            : OperatingSystem.IsMacOS()
                ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64", "libespeak-ng.dylib")
                : (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64", "libespeak-ng.so");

        string[] candidates =
        [
            Path.Combine(baseDir, "runtimes", rid, "native", fileName),
            Path.Combine(baseDir, fileName)
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out IntPtr handle))
                return handle;
        }

        return IntPtr.Zero;
    }

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int espeak_Initialize(int output, int buflength, string? path, int options);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int espeak_SetVoiceByName(string name);

    [LibraryImport(LibraryName)]
    private static partial byte* espeak_TextToPhonemes(byte** textptr, int textmode, int phonememode);
}
