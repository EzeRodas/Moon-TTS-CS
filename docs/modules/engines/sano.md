# Engine Worker — Sano (sanoTTS Nano Streaming Neural)

> - **Project / Scope:** `Engines/Sano` (`MoonTTS.Engine.Sano.csproj`, executable `sano-worker`, Native AOT, intentionally excluded from `MoonTTS.slnx`)
> - **Target Doc:** `docs/modules/engines/sano.md`
> - **Inbound Consumers:** Out-of-process host via `EngineWorkerRunner` / `ExternalTtsEngine` (see [engine-host.md](../infrastructure/engine-host.md)) and the binary IPC contract in [engine-protocol.md](../engine-protocol.md)
> - **Outbound Dependencies:** `MoonTTS.Engine.Protocol`, native `libespeak-ng` + `espeak-ng-data` (sourced at build time from `Engines/Native/espeak-ng`; see [mbrola.md](mbrola.md)), and sibling workers ([kokoro.md](kokoro.md), [kitten.md](kitten.md))

---

## 1. Purpose & Boundaries

`sano-worker` is an ultra-lightweight, zero-NuGet-dependency Native AOT out-of-process speech worker implementing the Moon-TTS engine protocol for **sanoTTS Nano** models (`heart-nano` and the curated 20-language `Clean Studio Nano` pack). It executes the quantized front-end (`front_q8.bin` + `nano_q8_meta.h`) and harmonic-plus-noise DSP decoder (`dsp_decoder.npz`) natively in pure C# to deliver true sub-10 ms frame-level streaming at **24 kHz** with ~15 MB RAM footprint.

### Owns
- Manifest declaration (`engine.json`) for the `sano` engine (`1.0.0`) with commit-pinned Hugging Face URLs (`ampixa/sanoTTS`) and verified SHA-256 `fileChecksums` for `sano-heart-nano` (1 MB) and `sano-studio-core` (5 MB, 20 languages / 22 voices).
- Zero-reflection AOT JSON parsing of `meta.json` and `piper-phoneme-config.json` (`SanoJsonContext`) plus `#define` offset parsing for `nano_q8_meta.h` (`SanoMetaHeaderParser`).
- Voice catalog discovery and resolution across flat prefixed (`<pkg>__<file>`) and nested layouts (`SanoVoices`).
- Native `libespeak-ng` G2P phonemization supporting both Heart Nano (Misaki E2M 62-symbol vocabulary) and Clean Studio Nano (Piper NFD decomposition + longest-first `vowel_clusters` merging) (`SanoPhonemizer`).
- Constant-folded duration and acoustic residual Conv1D front-end (`SanoFrontWeights`) supporting both INT8 quantized and FP32 blobs (`SanoNanoFront.cs`).
- Harmonic-plus-noise streaming DSP vocoder (`SanoDspWeights`, `SanoDspStream`, `SanoNanoDsp`) with `ZipArchive` `.npz`/`.npy` parsing, ConvNeXt-1D control network, exact-erf GELU, radix-2 real FFT/iFFT, minimum-phase Hilbert synthesis, SplitMix64 Box-Muller noise, Catmull-Rom wavetable oscillators, and Hann overlap-add iSTFT.
- Bounded 4-slot LRU voice cache, `speed` → `length_scale` clamping (`[0.5, 2.0]`), and seamless streaming boundary de-clicking (3 ms fade-in on utterance start, 5 ms held-back tail fade-out on utterance end) (`SanoWorker`).

### Does NOT Own
- Engine protocol wire framing, `EngineWorkerBase` dispatch loop, `EngineWorkerRunner`, or `AudioDsp` SIMD PCM16 conversion — owned by `MoonTTS.Engine.Protocol` ([engine-protocol.md](../engine-protocol.md)).
- Process lifecycle, resumable HTTP downloading, or audio playback — owned by host infrastructure ([engine-host.md](../infrastructure/engine-host.md)).
- Building or shipping `libespeak-ng` and `espeak-ng-data` — shared from `Engines/Native/espeak-ng` via `EspeakNativeAssets.targets`.

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Types / Entry Points | Role |
| :--- | :--- | :--- |
| [MoonTTS.Engine.Sano.csproj](../../../Engines/Sano/MoonTTS.Engine.Sano.csproj) | `sano-worker` (`net10.0`, `PublishAot=true`, zero third-party NuGet deps) | Configures Native AOT build, references `MoonTTS.Engine.Protocol`, copies `engine.json`, and imports `EspeakNativeAssets.targets`. |
| [engine.json](../../../Engines/Sano/engine.json) | Engine manifest (`id: "sano"`, `executable: "sano-worker"`) | Declares `sano-heart-nano` and `sano-studio-core` with commit-pinned Hugging Face URLs and SHA-256 checksums. |
| [Program.cs](../../../Engines/Sano/Program.cs) | Top-level entrypoint | Runs `EngineWorkerRunner.RunAsync(output => new SanoWorker(output))`. |
| [SanoModelConfig.cs](../../../Engines/Sano/SanoModelConfig.cs) | `SanoVoiceMeta`, `SanoPiperPhonemeConfig`, `SanoMetaHeaderParser`, `SanoJsonContext` | AOT JSON DTOs and `#define` macro header parser for `nano_q8_meta.h`. |
| [SanoVoices.cs](../../../Engines/Sano/SanoVoices.cs) | `SanoVoiceSpec`, `SanoVoices` (`BuildCatalog`, `Describe`, `ResolveVoice`, `GetVoiceFilePath`) | Static descriptors for Heart Nano and 22 Core Studio Nano voices across 20 languages. |
| [SanoPhonemizer.cs](../../../Engines/Sano/SanoPhonemizer.cs) | `SanoPhonemizer` (`EnsureInitialized`, `PhonemizeHeartNano`, `PhonemizePiper`, `ApplyMisakiE2m`, `MapHeartNanoTokens`, `MapPiperPhonemesToIds`) | `[LibraryImport("espeak-ng")]` wrapper implementing both Misaki E2M and Piper NFD + vowel-cluster tokenization. |
| [SanoNanoFront.cs](../../../Engines/Sano/SanoNanoFront.cs) | `SanoFrontWeights`, `SanoAcousticPlan` | Pre-folded duration predictor and windowed acoustic mel-100 network (`front_q8.bin`). |
| [SanoNanoDsp.cs](../../../Engines/Sano/SanoNanoDsp.cs) | `SanoDspWeights`, `SanoDspStream`, `SanoNanoDsp` (`StreamLocal`, `ParseNpz`, `Rfft`, `IrfftInto`, `SplitMix64`) | Streaming ConvNeXt-1D + harmonic-plus-noise 24 kHz vocoder (`dsp_decoder.npz`). |
| [SanoWorker.cs](../../../Engines/Sano/SanoWorker.cs) | `SanoWorker : EngineWorkerBase` | Implements `GetMetadata`, `ListVoices`, `LoadModelAsync`, `SynthesizeAsync`, 4-slot LRU voice cache, and click-free streaming chunk emission. |

---

## 3. Manifest & Models Summary

| Model ID | Display Name | Size | RAM | CPU | Languages | Voices |
| :--- | :--- | :---: | :---: | :---: | :--- | :---: |
| `sano-heart-nano` | `sanoTTS Heart Nano (EN - Ultra Fast)` | 1 MB (~187 KB) | 15 MB | `low` | English | 1 (`heart-nano`) |
| `sano-studio-core` | `sanoTTS Clean Studio Nano (20 Languages)` | 5 MB (~4.5 MB) | 15 MB | `low` | Czech, Danish, Dutch, English, Finnish, French, German, Greek, Hindi, Hungarian, Indonesian, Italian, Korean, Polish, Portuguese, Romanian, Russian, Spanish, Swedish, Turkish | 22 (`en_amy`, `en_hfc`, `en_kristin`, `es_davefx`, `fr_siwis`, `de_thorsten`, `it_serena`, `pt_cadu`, `ru_irina`, `hi_pratham`, `nl_pim`, `pl_gosia`, `tr_dfki`, `cs_jirka`, `ro_mihai`, `sv_nst`, `id_newstts`, `el_rapunzelina`, `hu_anna`, `fi_harri`, `da_talesyntese`, `ko_kss`) |

---

## 4. Streaming Synthesis Flow

1. `GetMetadata()` reports `EngineId = "sano"`, `SampleRate = 24000`, `Channels = 1`, `BitDepth = 16`, `SupportsStreaming = true`, `SupportsSpeedAdjustment = true`, and `SupportsPitchAdjustment = false`.
2. `LoadModelAsync` discovers available voice packages in `request.ModelDirectory`, initializes `libespeak-ng`, and preloads the first voice into the 4-slot LRU cache (`front_q8.bin` constant-folded + `dsp_decoder.npz` loaded).
3. `SynthesizeAsync` phonemizes the sentence using either `PhonemizeHeartNano` (Misaki E2M) or `PhonemizePiper` (Piper NFD + vowel clusters), clamps `speed` to `[0.5, 2.0]` (`lengthScale = 1 / speed`), and iterates `SanoNanoDsp.StreamLocal` (initial chunk = `4 + lookahead` frames, doubling up to `128` frames, checking `CancellationToken` before every chunk).
4. Emitted float32 chunks pass through a 3 ms utterance-start fade-in and a 5 ms held-back tail buffer so only the true utterance ending receives a 5 ms fade-out before `AudioDsp.ConvertFloatToPcm16` streams each `AudioChunk` frame to the host.
