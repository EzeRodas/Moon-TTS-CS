# Speech Synthesis & Audio Streaming Pipeline

> **Scope:** End-to-end speech synthesis, queueing, WAV replay, dynamic audio geometry, SIMD scaling, and dual-sink output routing  
> **Module References:** [Speech & Engine Core](../modules/core/speech-and-engine.md) · [Core Managers](../modules/core/managers-and-utilities.md) · [Audio Subsystem](../modules/infrastructure/audio.md) · [Engine Host](../modules/infrastructure/engine-host.md) · [Avalonia ViewModels](../modules/avalonia/viewmodels.md)

---

## 1. End-to-End Speech & Dual-Sink Streaming Flow

All interactive desktop speech (HUD input, hotkey soundboard phrases, and history replays) flows through `ISpeechPipeline` (`SpeechPipeline`) so cancellation, pause/resume, history caching, and HUD state indicators stay synchronized.

```mermaid
sequenceDiagram
    autonumber
    actor User
    participant VM as MainViewModel
    participant Pipe as SpeechPipeline
    participant Dict as DictionaryManager
    participant Split as TextSplitter
    participant Eng as ExternalTtsEngine
    participant Worker as Engine Worker (Process)
    participant Player as IAudioPlayer (Linux/WASAPI/CoreAudio)
    participant Hist as HistoryManager

    User->>VM: Enter text / trigger hotkey
    VM->>Pipe: SpeakAsync(rawText, options)
    Pipe->>Dict: ReplaceText(rawText)
    Dict-->>Pipe: processedText (lock-free snapshot)

    alt Cached history entry matches raw + processed + model + voice + speed
        Pipe->>Hist: FindMatchingEntry(...) / GetEntryWavPath(id)
        Pipe->>Player: PlayPcmAsync(pcm, FormatReader format)
        Player-->>Pipe: Result
        Pipe-->>VM: SpeechResult (instant replay)
    else Synthesize live
        Pipe->>Split: SplitIntoSentences(processedText)
        Split-->>Pipe: sentences (<= 180 chars, merged >= 25 chars)

        par Producer Task (BoundedChannel cap=2)
            loop Each sentence
                Pipe->>Eng: SynthesizeStreamAsync(sentence, speed, sessionToken)
                Eng->>Worker: Synthesize frame (JSON)
                Worker-->>Eng: AudioChunk frames (raw PCM, de-clicked) + EndOfStream
                Eng-->>Pipe: yield ReadOnlyMemory<byte>
                Pipe->>Pipe: channel.Writer.WriteAsync(chunk)
            end
        and Consumer Stream + Optional WAV Capture
            Pipe->>Player: StreamPcmAsync(ReadAndCaptureStream(), engine.OutputFormat)
            loop Each PCM chunk
                Pipe->>Pipe: Append to pcmAccumulator (if history/export needed)
                Player->>Player: SimdAudioProcessor.ScaleVolumeInPlace(slice, vol, bitDepth)
                Player-->>Player: Route to Primary sink + Monitor/Virtual Mic sink
            end
        end

        opt SaveHistory or ExportPath
            Pipe->>Pipe: WavWriter.WriteWavHeader(pre-allocated 44B header)
            Pipe->>Hist: AddEntry(rawText, wavMemory, model, voice, processedText, speed)
        end
        Pipe-->>VM: Result<SpeechResult> (Duration, TimeToFirstSound, TotalPcmBytes)
    end
```

### Key Pipeline Properties
1. **Unconditional Sentence Pipelining:** `TextSplitter.SplitIntoSentences` runs on every utterance using AOT `[GeneratedRegex]` boundary rules (protecting lowercase continuations, multi-dot ellipses, initials/acronyms, and honorific titles), merging short fragments (`< 25` chars), splitting long clauses (`> 100` chars), and hard-splitting punctuation-free run-ons (`<= 180` chars).
2. **Bounded Backpressure (`Capacity = 2`):** A single-writer/single-reader `Channel<ReadOnlyMemory<byte>>` keeps at most two synthesized chunks buffered ahead of playback. If `StreamPcmAsync` fails or returns early, `SpeechPipeline` cancels/drains the producer task so it can never deadlock on a full channel.
3. **Conditional Single-Copy WAV Accumulation:** `pcmAccumulator` (`MemoryStream`) is allocated **only** when `needHistory || needExport`. It pre-allocates 44 zero bytes at offset 0 and backfills the RIFF/WAVE header in place via `WavWriter.WriteWavHeader` before handing `ReadOnlyMemory<byte>` to `HistoryManager.AddEntry` or atomic `.tmp` WAV export.
4. **History Replay Short-Circuit:** Before invoking the TTS engine, interactive playback snapshots `ActiveModel` and `engine.ActiveVoice` and checks `HistoryManager.FindMatchingEntry(rawText, processedText, activeModel, activeVoice, effectiveSpeed)`. If all five match, the cached WAV is streamed in 64 KiB frame-aligned chunks via `FormatReader.TryReadWavMetadata` + `StreamPcmAsync` without neural inference.

---

## 2. Unified Playback State Machine, Queueing & Cancellation

`SpeechPipeline` owns `_sessionLock`, `_queueLock` (`SemaphoreSlim(1, 1)`), `_activeCts`, and `_queueCts`, raising `PlaybackStateChanged` strictly outside `_sessionLock`.

```mermaid
stateDiagram-v2
    [*] --> Idle

    Idle --> Speaking: SpeakAsync / PlayWavFileWithInfoAsync
    Speaking --> QueuedWait: SpeakAsync (QueueSpeech=true & EnablePlayback=true)
    QueuedWait --> Speaking: _queueLock acquired
    QueuedWait --> Idle: Stop() / Caller Cancelled (_queueCts)

    Speaking --> Speaking: Superseding SpeakAsync (QueueSpeech=false or Pre-render)\nor PlayWavFileWithInfoAsync (always interrupts)
    Speaking --> Paused: Pause() -> IAudioPlayer.Pause()
    Paused --> Speaking: Resume() -> IAudioPlayer.Resume()

    Speaking --> Idle: Stream completes / Error / Stop()
    Paused --> Idle: Stop() -> _queueCts swap + _audioPlayer.Stop()
```

### Concurrency & Session-Ownership Rules
- **Session-Owned CTS:** Interrupting calls only invoke `_activeCts?.Cancel()`. Each session disposes its own `sessionCts` in `finally` and clears `_activeCts`, `IsSpeaking`, and `IsPaused` only when `ReferenceEquals(_activeCts, sessionCts)`.
- **Queue-Safe Linking:** When `QueueSpeech` is enabled, `SpeakAsync` creates its linked `waitCts` *inside* `_sessionLock` while `_queueCts` is live, preventing a concurrent `Stop()` from disposing `_queueCts` before linking.
- **Session-Safe Voice Override:** When `SpeechOptions.Voice` overrides `engine.ActiveVoice` (e.g., during hotkey pre-rendering), `finally` restores `previousVoice` only when `_activeCts == null || ReferenceEquals(_activeCts, sessionCts)`, preventing a cancelled session from clobbering an incoming session's voice.
- **Session-Scoped Player Stop:** `StopPlayerIfSessionActive(sessionCts)` stops `IAudioPlayer` only if `sessionCts` is still `_activeCts`, so a cancelled predecessor never kills a newer session's audio.
- **WAV Replays Interrupt Immediately:** `PlayWavFileWithInfoAsync` (used by `HotkeyManager` and `HistorySettingsViewModel`) intentionally bypasses `_queueLock` so soundboard triggers play with zero queue delay.
- **HUD Control Sync:** `MainViewModel` keeps `CanPlay` active while speaking (so Enter can queue or supersede based on `QueueSpeech`) and marshals `PlaybackStateChanged` onto Avalonia's `Dispatcher.UIThread`.

---

## 3. Dynamic Audio Geometry & SIMD Conditioning

Moon-TTS **never hardcodes sample rates, channel counts, bit depths, or WAV header offsets**:

| Stage | Mechanism |
| :--- | :--- |
| **Worker Declaration** | Workers report `sampleRate`, `channels`, `bitDepth`, and `encoding` in `MetadataResponse`; `ExternalTtsEngine` validates positive values and byte-aligned `bitDepth` (`bitDepth % 8 == 0`). |
| **Worker De-Clicking & Float Conversion** | Shared `AudioDsp.ApplyDeClickingInPlace` applies a 3 ms fade-in and 5 ms fade-out across interleaved channels; `AudioDsp.ConvertFloatToPcm16` converts normalized `[-1.0, 1.0]` floats to PCM16 using SIMD `Vector<float>` / `Vector<short>` with `NaN` → `0` masking. |
| **WAV Inspection** | `FormatReader` validates `RIFF`/`WAVE` magic bytes and walks arbitrary subchunks (`JUNK`, `LIST`, etc.) to extract `fmt ` parameters and locate exact `data` payload bounds via `TryGetDataChunk` and streaming `TryReadWavMetadata` (falling back to `24000 Hz / 1 ch / 16-bit` only on malformed headers). |
| **In-Place Volume Scaling** | `SimdAudioProcessor.ScaleVolumeInPlace(Span<byte>, float, short bitDepth)` mutates raw PCM buffers with zero heap allocation, supporting 8-bit unsigned (centered at `128`), 16-bit signed (Q15 `Vector<short>`/`Vector<int>` SIMD + scalar tail), 24-bit signed little-endian, and 32-bit signed little-endian, bypassing work at unity gain (`|vol - 1.0f| < 0.001f`). |

---

## 4. Cross-Platform Dual-Sink Output & Virtual Microphone

All `IAudioPlayer` implementations inherit `IDisposable` and build on `DualSinkAudioPlayer` + platform `IAudioBackend` adapters supporting simultaneous **Primary** (user headphones/speakers) and **Monitor** (e.g., virtual microphone) targets with pooled `ArrayPool<byte>.Shared` buffers, `Volatile` live volume attenuation, concurrent sink writes/drains, and per-sink error isolation (playback fails only if **all** active sinks fail):

| Platform | Implementation | Mechanism | Virtual Microphone |
| :--- | :--- | :--- | :--- |
| **Linux** | `LinuxAudioPlayer` (`DualSinkAudioPlayer`) + `LinuxAudioStreamer` + `LinuxProcessRunner` | Streams frame-aligned ~50 ms slices via `ProcessStartInfo.ArgumentList` over stdin to `paplay` (or `pw-play` preferred for numeric WirePlumber IDs); pauses via `[LibraryImport]` POSIX `kill` (`SIGSTOP`/`SIGCONT`); enumerates sinks via `pactl` / `wpctl`. | Managed natively by `LinuxVirtualMicService` (`pactl load-module module-null-sink` + `module-remap-source` creating `Moon-TTS_Sink` / `Moon-TTS_Mic`, with `pw-cli create-node` fallback). |
| **Windows** | `WindowsAudioPlayer` (`DualSinkAudioPlayer`) | Dedicated MTA thread owning COM init/uninit and direct AOT-safe WASAPI COM vtables (`IMMDeviceEnumerator`, `IAudioClient`, `IAudioRenderClient`) with `AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM`, `EVENTCALLBACK` (`WaitHandle.WaitAny` pump), `[LibraryImport]` `ole32.dll`, and in-place SIMD scaling across 8/16/24/32-bit PCM. | External virtual cable (e.g., VB-Cable) selected as Primary or Monitor endpoint. |
| **macOS** | `MacAudioPlayer` (`DualSinkAudioPlayer`) + `MacCoreAudioApi` | `[LibraryImport]` + `delegate* unmanaged[Cdecl]` CoreAudio `AudioQueue` using a 4-buffer zero-copy `MacAudioQueueSinkSession`, dynamic `AudioStreamBasicDescription` (unsigned packed for 8-bit, signed packed for 16/24/32-bit), synchronous stop/dispose before `GCHandle.Free`, and native `AudioQueueSetParameter` volume control. | External loopback driver (e.g., BlackHole) selected as output device. |
