using MoonTTS.Engine.Protocol;

namespace MoonTTS.Engine.Sano;

/* File Structure:
        - SanoFrontendKind (Enum)
        - SanoVoiceSpec (Record)
        - SanoVoices (Static Class)
            - HeartNanoModelId
            - StudioCoreModelId
            - HeartNanoSpec
            - StudioCoreSpecs
            - BuildCatalog(string modelId, string modelDirectory) : List<SanoVoiceSpec>
            - Describe(IReadOnlyList<SanoVoiceSpec> catalog) : List<VoiceEntry>
            - ResolveVoice(IReadOnlyList<SanoVoiceSpec> catalog, string? voiceId) : SanoVoiceSpec?
            - GetVoiceFilePath(SanoVoiceSpec voice, string modelDirectory, string fileName) : string
            - HasRequiredFiles(SanoVoiceSpec voice, string modelDirectory) : bool
*/

/* Selects which G2P pipeline translates UTF-8 text into sanoTTS phoneme IDs */
public enum SanoFrontendKind
{
    MisakiEspeak = 0,
    PiperEspeak = 1
}

/* Static metadata describing one downloadable sanoTTS voice package inside a model bundle */
public sealed record SanoVoiceSpec(
    string Id,
    string DisplayName,
    string LanguageTag,
    string PackagePrefix,
    string DefaultEspeakVoice,
    SanoFrontendKind FrontendKind);

/* Curated catalog and voice resolution logic for Heart Nano and Core Clean Studio Nano packs */
public static class SanoVoices
{
    public const string HeartNanoModelId = "sano-heart-nano";
    public const string StudioCoreModelId = "sano-studio-core";

    /* Standalone ultra-compact English voice distilled from Kokoro af_heart */
    public static readonly SanoVoiceSpec HeartNanoSpec = new(
        Id: "heart-nano",
        DisplayName: "Heart Nano (English US)",
        LanguageTag: "en-US",
        PackagePrefix: "heartnano-f16",
        DefaultEspeakVoice: "en-us",
        FrontendKind: SanoFrontendKind.MisakiEspeak);

    /* Curated 22 Clean Studio Nano voices across 20 languages backed by Moon-TTS's bundled espeak-ng-data */
    public static readonly IReadOnlyList<SanoVoiceSpec> StudioCoreSpecs =
    [
        new("en_amy", "Amy (English US)", "en-US", "en-amy-nano", "en-us", SanoFrontendKind.PiperEspeak),
        new("en_hfc", "HFC (English US)", "en-US", "en-hfc-nano", "en-us", SanoFrontendKind.PiperEspeak),
        new("en_kristin", "Kristin (English US)", "en-US", "en-kristin-nano", "en", SanoFrontendKind.PiperEspeak),
        new("es_davefx", "DaveFX (Spanish)", "es-ES", "es-davefx-nano", "es", SanoFrontendKind.PiperEspeak),
        new("fr_siwis", "Siwis (French)", "fr-FR", "fr-siwis-nano", "fr", SanoFrontendKind.PiperEspeak),
        new("de_thorsten", "Thorsten (German)", "de-DE", "de-thorsten-nano", "de", SanoFrontendKind.PiperEspeak),
        new("it_serena", "Serena (Italian)", "it-IT", "it-serena-nano", "it", SanoFrontendKind.PiperEspeak),
        new("pt_cadu", "Cadu (Portuguese BR)", "pt-BR", "pt-cadu-nano", "pt-br", SanoFrontendKind.PiperEspeak),
        new("ru_irina", "Irina (Russian)", "ru-RU", "ru-irina-nano", "ru", SanoFrontendKind.PiperEspeak),
        new("hi_pratham", "Pratham (Hindi)", "hi-IN", "hi-pratham-nano", "hi", SanoFrontendKind.PiperEspeak),
        new("nl_pim", "Pim (Dutch)", "nl-NL", "nl-pim-nano", "nl", SanoFrontendKind.PiperEspeak),
        new("pl_gosia", "Gosia (Polish)", "pl-PL", "pl-gosia-nano", "pl", SanoFrontendKind.PiperEspeak),
        new("tr_dfki", "DFKI (Turkish)", "tr-TR", "tr-dfki-nano", "tr", SanoFrontendKind.PiperEspeak),
        new("cs_jirka", "Jirka (Czech)", "cs-CZ", "cs-jirka-nano", "cs", SanoFrontendKind.PiperEspeak),
        new("ro_mihai", "Mihai (Romanian)", "ro-RO", "ro-mihai-nano", "ro", SanoFrontendKind.PiperEspeak),
        new("sv_nst", "NST (Swedish)", "sv-SE", "sv-nst-nano", "sv", SanoFrontendKind.PiperEspeak),
        new("id_newstts", "NewsTTS (Indonesian)", "id-ID", "id-newstts-nano", "id", SanoFrontendKind.PiperEspeak),
        new("el_rapunzelina", "Rapunzelina (Greek)", "el-GR", "el-rapunzelina-nano", "el", SanoFrontendKind.PiperEspeak),
        new("hu_anna", "Anna (Hungarian)", "hu-HU", "hu-anna-nano", "hu", SanoFrontendKind.PiperEspeak),
        new("fi_harri", "Harri (Finnish)", "fi-FI", "fi-harri-nano", "fi", SanoFrontendKind.PiperEspeak),
        new("da_talesyntese", "Talesyntese (Danish)", "da-DK", "da-talesyntese-nano", "da", SanoFrontendKind.PiperEspeak),
        new("ko_kss", "KSS (Korean)", "ko-KR", "ko-kss-nano", "ko", SanoFrontendKind.PiperEspeak)
    ];

    /* Discovers all available voices for the requested model whose weight files exist in modelDirectory */
    public static List<SanoVoiceSpec> BuildCatalog(string modelId, string modelDirectory)
    {
        IEnumerable<SanoVoiceSpec> candidates = string.Equals(modelId, HeartNanoModelId, StringComparison.OrdinalIgnoreCase)
            ? [HeartNanoSpec]
            : string.Equals(modelId, StudioCoreModelId, StringComparison.OrdinalIgnoreCase)
                ? StudioCoreSpecs
                : [HeartNanoSpec, .. StudioCoreSpecs];

        var available = new List<SanoVoiceSpec>();
        foreach (SanoVoiceSpec spec in candidates)
        {
            if (HasRequiredFiles(spec, modelDirectory))
                available.Add(spec);
        }

        return available;
    }

    /* Maps discovered SanoVoiceSpec items to protocol VoiceEntry records */
    public static List<VoiceEntry> Describe(IReadOnlyList<SanoVoiceSpec> catalog)
    {
        var entries = new List<VoiceEntry>(catalog.Count);
        foreach (SanoVoiceSpec spec in catalog)
        {
            entries.Add(new VoiceEntry
            {
                Id = spec.Id,
                Name = spec.DisplayName,
                Language = spec.LanguageTag
            });
        }

        return entries;
    }

    /* Resolves a voice by ID, package prefix, or display name, falling back to the first catalog voice */
    public static SanoVoiceSpec? ResolveVoice(IReadOnlyList<SanoVoiceSpec> catalog, string? voiceId)
    {
        if (catalog.Count == 0)
            return null;

        if (string.IsNullOrWhiteSpace(voiceId))
            return catalog[0];

        string trimmed = voiceId.Trim();

        foreach (SanoVoiceSpec spec in catalog)
        {
            if (string.Equals(spec.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                return spec;
        }

        foreach (SanoVoiceSpec spec in catalog)
        {
            if (string.Equals(spec.PackagePrefix, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(spec.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return spec;
            }
        }

        return catalog[0];
    }

    /* Resolves a voice asset file path, supporting both flat prefixed files (<pkg>__<file>) and nested <pkg>/<file> layouts */
    public static string GetVoiceFilePath(SanoVoiceSpec voice, string modelDirectory, string fileName)
    {
        string flatPath = Path.Combine(modelDirectory, $"{voice.PackagePrefix}__{fileName}");
        if (File.Exists(flatPath))
            return flatPath;

        string nestedPath = Path.Combine(modelDirectory, voice.PackagePrefix, fileName);
        if (File.Exists(nestedPath))
            return nestedPath;

        string directPath = Path.Combine(modelDirectory, fileName);
        return File.Exists(directPath) ? directPath : flatPath;
    }

    /* Checks whether all mandatory weight, header, and frontend files for a voice exist on disk */
    public static bool HasRequiredFiles(SanoVoiceSpec voice, string modelDirectory)
    {
        if (!File.Exists(GetVoiceFilePath(voice, modelDirectory, "meta.json"))
            || !File.Exists(GetVoiceFilePath(voice, modelDirectory, "nano_q8_meta.h"))
            || !File.Exists(GetVoiceFilePath(voice, modelDirectory, "front_q8.bin"))
            || !File.Exists(GetVoiceFilePath(voice, modelDirectory, "dsp_decoder.npz")))
        {
            return false;
        }

        if (voice.FrontendKind == SanoFrontendKind.PiperEspeak
            && !File.Exists(GetVoiceFilePath(voice, modelDirectory, "piper-phoneme-config.json")))
        {
            return false;
        }

        return true;
    }
}
