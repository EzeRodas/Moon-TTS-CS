# MoonTTS.Engine.Protocol

> **Project / Scope:** `MoonTTS.Engine.Protocol` ([`MoonTTS.Engine.Protocol.csproj`](../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj)) — dependency-free binary IPC contract, on-disk engine manifest DTOs, AOT JSON serialization context, shared worker host (`EngineWorkerBase` / `EngineWorkerRunner`), and PCM DSP utilities.
> **Target Doc:** `docs/modules/engine-protocol.md`
> **Inbound Consumers:** Host engine process/adapter layer ([`infrastructure/engine-host.md`](infrastructure/engine-host.md)), out-of-process C# engine workers ([`engines/kokoro.md`](engines/kokoro.md), [`engines/mbrola.md`](engines/mbrola.md), [`engines/kitten.md`](engines/kitten.md)), and protocol unit tests ([`../testing.md`](../testing.md)).
> **Outbound Dependencies:** None (`.NET 10.0` BCL only; zero `ProjectReference`s and zero NuGet `PackageReference`s).

---

## 1. Purpose & Boundaries

### Owns
- **Binary IPC framing (`EngineIpcProtocol`, `EngineFrame`, `EngineOpcode`):** 8-byte header encoding/decoding over arbitrary `Stream` instances, magic-byte synchronization, 32 MiB payload guard, and source-generated UTF-8 JSON control-frame helpers.
- **Wire & manifest schemas (`Messages.cs`, `Manifests.cs`):** All JSON control-frame DTOs (`EngineMetadataMessage`, `EngineAudioFormat`, `LoadModelRequest`, `VoicesResponse`, `VoiceEntry`, `SynthesizeRequest`, `EngineErrorMessage`) and on-disk engine folder schemas (`engine.json` → `EngineManifest` / `EngineModelManifest`, `voices.json` → `VoiceCatalogFile`).
- **AOT JSON metadata (`EngineProtocolJsonContext`):** Single `JsonSerializerContext` registering all wire messages and manifest types with camelCase serialization and tolerant JSON reading.
- **C# worker host runtime (`EngineWorkerBase`, `WorkerErrorException`, `EngineWorkerRunner`):** Standard stdin/stdout frame loop, `Console.Out` redirection to stderr, serialized stdout frame writes, single-slot background synthesis execution, cooperative cancellation, and structured error reporting.
- **Shared worker DSP (`AudioDsp`):** Channel-aware in-place 3 ms / 5 ms PCM16 de-clicking and SIMD-accelerated `float32` → `int16` PCM conversion.

### Does NOT Own
- **Domain entities, `Result` / `Result<T>`, or `ITtsEngine` abstractions:** Owned by [`MoonTTS.Domain`](domain.md). `MoonTTS.Engine.Protocol` intentionally avoids referencing the domain layer so standalone workers stay decoupled from host internals.
- **Host-side child process spawning, discovery, model downloading, or `ITtsEngine` bridging (`EngineProcess`, `ExternalTtsEngine`, `EngineCatalog`):** Owned by [`infrastructure/engine-host.md`](infrastructure/engine-host.md).
- **Daemon-to-CLI binary IPC (`DaemonIpcProtocol` / `DaemonOpcode`):** Separate protocol owned by the CLI/Infrastructure host layers.
- **Model inference, ONNX Runtime, eSpeak NG / MBROLA bindings, or voice catalogs:** Owned by each standalone worker ([`engines/kokoro.md`](engines/kokoro.md), [`engines/mbrola.md`](engines/mbrola.md), [`engines/kitten.md`](engines/kitten.md)).

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Types / Members | Responsibility |
| --- | --- | --- |
| [`MoonTTS.Engine.Protocol.csproj`](../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj) | `net10.0`, `IsAotCompatible=true` | Dependency-free library project shared by host and C# workers. |
| [`EngineOpcode.cs`](../../MoonTTS.Engine.Protocol/EngineOpcode.cs) | `EngineOpcode : byte` | Protocol command/response opcodes (`0x01`–`0xFF`). |
| [`EngineFrame.cs`](../../MoonTTS.Engine.Protocol/EngineFrame.cs) | `readonly record struct EngineFrame` | Decoded frame (`Opcode`, `Flags`, `ReadOnlyMemory<byte> Payload`). |
| [`EngineIpcProtocol.cs`](../../MoonTTS.Engine.Protocol/EngineIpcProtocol.cs) | `EngineIpcProtocol` (`WriteFrameAsync`, `WriteJsonFrameAsync<T>`, `ReadFrameAsync`, `ReadJson<T>`) | 8-byte binary framing, 32 MiB size guard, and JSON payload helpers. |
| [`Messages.cs`](../../MoonTTS.Engine.Protocol/Messages.cs) | `EngineMetadataMessage`, `EngineAudioFormat`, `LoadModelRequest`, `VoicesResponse`, `VoiceEntry`, `SynthesizeRequest`, `EngineErrorMessage` | Control-frame JSON DTOs (camelCase on the wire). |
| [`Manifests.cs`](../../MoonTTS.Engine.Protocol/Manifests.cs) | `EngineManifest` (`engine.json`), `EngineModelManifest`, `VoiceCatalogFile` (`voices.json`) | On-disk engine directory manifest and cached voice catalog models. |
| [`EngineProtocolJsonContext.cs`](../../MoonTTS.Engine.Protocol/EngineProtocolJsonContext.cs) | `EngineProtocolJsonContext : JsonSerializerContext` | Source-generated AOT JSON serialization metadata for all 7 root types. |
| [`EngineWorkerBase.cs`](../../MoonTTS.Engine.Protocol/EngineWorkerBase.cs) | `EngineWorkerBase`, `WorkerErrorException`, `EngineWorkerRunner.RunAsync<TWorker>` | Abstract C# worker base class, frame dispatcher, stdout serializer, and stdin/stdout runner. |
| [`AudioDsp.cs`](../../MoonTTS.Engine.Protocol/AudioDsp.cs) | `AudioDsp.ApplyDeClickingInPlace`, `AudioDsp.ConvertFloatToPcm16` | Shared PCM16 de-clicking fade filter and SIMD `float32` → PCM16 converter. |

---

## 3. Data & Control Flow

### Binary Wire Format
Every message on stdin/stdout uses an 8-byte header followed by `PayloadLength` raw bytes:

```text
Offset:  0       1       2            3          4..7
       +-------+-------+------------+----------+-------------------------+--------------------+
       | 'M'   | 'T'   | Opcode     | Flags    | PayloadLength (uint32)  | Payload (N bytes)  |
       | 0x4D  | 0x54  | (1 byte)   | (1 byte) | Big-Endian (<= 32 MiB)  | UTF-8 JSON or PCM  |
       +-------+-------+------------+----------+-------------------------+--------------------+
```

`WriteFrameAsync` always sets `Flags = 0`. For frames up to `CoalesceWriteThreshold` (`65536` bytes), it rents a single buffer from `ArrayPool<byte>.Shared` to coalesce header + payload into one stream write; larger payloads write the 8-byte header followed by the payload directly, then flush immediately. `EngineWorkerBase.SendAudioChunkAsync` slices outgoing PCM payloads into frame-aligned chunks capped at `MaxAudioChunkBytes` (`64 * 1024` bytes).

### Opcode Exchange Table

| Direction | Opcode | Hex | Payload | Reply / Effect |
| --- | --- | --- | --- | --- |
| Host → Worker | `Ping` | `0x01` | Empty | `Pong` (`0x02`, empty) |
| Worker → Host | `Pong` | `0x02` | Empty | Liveness reply |
| Host → Worker | `GetMetadata` | `0x10` | Empty | `MetadataResponse` (`0x11`, `EngineMetadataMessage`) |
| Worker → Host | `MetadataResponse` | `0x11` | JSON | Engine identity, capabilities, and `EngineAudioFormat` |
| Host → Worker | `ListVoices` | `0x12` | Empty | `VoicesResponse` (`0x13`, `VoicesResponse`) |
| Worker → Host | `VoicesResponse` | `0x13` | JSON | `List<VoiceEntry>` for the currently loaded model |
| Host → Worker | `LoadModel` | `0x14` | JSON (`LoadModelRequest`) | `ModelLoaded` (`0x15`, empty) or `Error` (`0xFE`) |
| Worker → Host | `ModelLoaded` | `0x15` | Empty | Confirms model load succeeded |
| Host → Worker | `Synthesize` | `0x20` | JSON (`SynthesizeRequest`) | 0..N `AudioChunk` (`0x21`, raw PCM) + `EndOfStream` (`0x22`, empty) or `Error` (`0xFE`) |
| Worker → Host | `AudioChunk` | `0x21` | Raw PCM bytes | Streamed audio chunk (empty chunks skipped by `SendAudioChunkAsync`) |
| Worker → Host | `EndOfStream` | `0x22` | Empty | Terminal frame for completed or cancelled synthesis |
| Host → Worker | `Cancel` | `0x23` | Empty | No direct reply; cancels active synthesis so it terminates with `EndOfStream` |
| Worker → Host | `Error` | `0xFE` | JSON (`EngineErrorMessage`) | Terminal failure reply (`code`, `message`) |
| Host → Worker | `Shutdown` | `0xFF` | Empty | No reply; `HandleAsync` returns `false` and the worker exits |

### Worker Dispatch Loop & `EngineWorkerRunner.RunAsync`
1. `EngineWorkerRunner.RunAsync<TWorker>(factory)` opens raw `Console.OpenStandardInput()` / `Console.OpenStandardOutput()` and redirects `Console.SetOut(Console.Error)` so stray library stdout writes cannot corrupt the binary protocol.
2. It loops on `EngineIpcProtocol.ReadFrameAsync(input)` until clean EOF (`null`) or `worker.HandleAsync(frame)` returns `false` (`Shutdown`).
3. `Ping`, `GetMetadata`, `LoadModel`, `ListVoices`, `Cancel`, and unknown opcodes execute inline on the read loop; `Synthesize` spawns `RunSynthesisAsync` on the thread pool via `Task.Run` so the read loop remains free to receive `Cancel`, `Ping`, or `Shutdown`.
4. In `finally`, `RunAsync` calls `await worker.WaitForIdleAsync()`, then disposes `worker` and returns exit code `0`.

See [Cross-Cutting IPC Architecture](../architecture/ipc-protocols.md) and [`IPC-engine-model.md`](../IPC-engine-model.md) for the end-to-end host ↔ worker sequence diagrams.

### `AudioDsp` Processing
- **`ApplyDeClickingInPlace(Span<byte> pcmBytes, int sampleRate, int channels = 1)`:** Casts `pcmBytes` to `Span<short>` via `MemoryMarshal.Cast`, then applies linear ramps across all interleaved channels: a 3 ms fade-in (`min(sampleRate * 3 / 1000, totalFrames / 2)`) and a 5 ms fade-out (`min(sampleRate * 5 / 1000, totalFrames / 2)`). No-ops when `sampleRate <= 0`, `pcmBytes.Length < 4 * ch`, or `totalFrames < 2`.
- **`ConvertFloatToPcm16(ReadOnlySpan<float> floatSamples, Span<byte> destinationPcmBytes)`:** Converts `min(floatSamples.Length, pcmSamples.Length)` normalized `[-1.0, 1.0]` floats to signed 16-bit PCM (`* 32767.0f`, midpoint rounded away from zero). Replaces `NaN` with `0` (silence). Uses `System.Numerics.Vector<float>` / `Vector<short>` SIMD narrowing when `Vector.IsHardwareAccelerated` and falls through to a scalar tail with identical rounding semantics.

---

## 4. Domain & Technical Invariants

- **Raw Binary PCM Streaming:** Audio payloads in `AudioChunk` (`0x21`) frames are raw PCM bytes — never Base64-encoded or embedded in JSON. Control frames carry UTF-8 JSON.
- **Framing Safety Guards:** `EngineIpcProtocol` enforces exact magic bytes (`0x4D`, `0x54`) and a hard `MaxPayloadSize` of `32 * 1024 * 1024` bytes (32 MiB) on both write and read to prevent corrupted streams from allocating unbounded memory. `Flags` is reserved and always written as `0`.
- **Native AOT & Zero Reflection:** Project sets `<IsAotCompatible>true</IsAotCompatible>`. All JSON serialization/deserialization requires an explicit `JsonTypeInfo<T>` from `EngineProtocolJsonContext`. `EngineProtocolJsonContext` configures `CamelCase`, `PropertyNameCaseInsensitive = true`, `DefaultIgnoreCondition = WhenWritingNull`, `ReadCommentHandling = Skip`, `AllowTrailingCommas = true`, and `WriteIndented = true`. *(Note: `WriteIndented = true` applies to both manifest files and IPC control frames.)*
- **Dynamic Audio Geometry:** The protocol never hardcodes sample rate, channel count, or bit depth. Workers declare their output geometry in `EngineMetadataMessage.AudioFormat` (`SampleRate`, `Channels`, `BitDepth`, `Encoding = "PCM_SIGNED"`). `AudioDsp.ApplyDeClickingInPlace` takes `sampleRate` and `channels` dynamically, though both `AudioDsp` methods operate on host-endian 16-bit signed PCM (`short`).
- **`WorkerErrorException` vs `Result<T>`:** Because this assembly has no dependency on `MoonTTS.Domain`, C# worker subclasses signal expected operational failures (e.g., missing model file, unknown voice) by throwing `WorkerErrorException(code, message)`. `EngineWorkerBase` catches it at the protocol boundary and translates it into a terminal `Error` (`0xFE`) frame rather than letting exceptions crash the worker process.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

| Field in `EngineWorkerBase` | Type | Purpose |
| --- | --- | --- |
| `_output` | `Stream` | Bound stdout protocol stream. |
| `_writeLock` | `SemaphoreSlim(1, 1)` | Serializes all `EngineIpcProtocol.WriteFrameAsync` calls across the read loop and background synthesis task so frames never interleave. |
| `_ctsLock` | `System.Threading.Lock` | Synchronizes reads/writes/cancellation of `_activeCts` between `StartSynthesis`, `Cancel`, `WaitForIdleAsync`, `RunSynthesisAsync` (`finally`), and `Dispose`. |
| `_activeSynthesis` | `Task?` | Tracks the single in-flight background synthesis job (read/written only on the single-threaded frame read loop and `WaitForIdleAsync`). |
| `_activeCts` | `CancellationTokenSource?` | Cancellation source for the active synthesis job; owned and disposed by `RunSynthesisAsync`'s `finally` block. |
| `_disposed` | `bool` | Guards `Dispose()` against double disposal. |

### Concurrency & Lifecycle Semantics
- **Single-flight synthesis & model reload:** Both `StartSynthesis` and `HandleLoadModelFrameAsync` check `if (_activeSynthesis is { IsCompleted: false })` and immediately reply with `Error("busy", ...)` without interrupting the running job.
- **Cancellation:** `EngineOpcode.Cancel` calls `_activeCts?.Cancel()` under `_ctsLock` and returns immediately without sending a frame. `RunSynthesisAsync` catches `OperationCanceledException` and emits `EndOfStream` (`0x22`).
- **Graceful drain (`WaitForIdleAsync`):** Cancels `_activeCts` under `_ctsLock` and awaits `_activeSynthesis` if non-null so the terminal frame is flushed before shutdown.
- **CTS disposal safety:** `RunSynthesisAsync`'s `finally` block clears `_activeCts = null` (if `ReferenceEquals`) inside `_ctsLock` before calling `cts.Dispose()`, preventing `Cancel` or `Dispose` from calling `Cancel()` on an already-disposed CTS.
- **Safe `Dispose()` drain:** `EngineWorkerBase.Dispose()` marks `_disposed = true`, cancels `_activeCts`, waits up to `500 ms` (best-effort) for `_activeSynthesis` to settle before calling `DisposeResources()` and `_writeLock.Dispose()`. `SendAsync` guards against `_disposed` and `ObjectDisposedException` so late writes during teardown never fault.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior & Recovery |
| --- | --- | --- |
| Clean stdin EOF between frames | `ReadFrameAsync` reads `0` header bytes | Returns `null`; `EngineWorkerRunner.RunAsync` exits loop cleanly, awaits `WaitForIdleAsync()`, returns `0`. |
| Truncated header or payload | `0 < headerRead < 8` or `ReadExactlyAsync` hits EOF | Throws `EndOfStreamException` (subclass of `IOException`); caught by `RunAsync`, logged to `Console.Error`, drains via `WaitForIdleAsync()`, exits `0`. |
| Stream desync / bad magic bytes | `header[0] != 0x4D \|\| header[1] != 0x54` | Throws `InvalidDataException`; caught by `RunAsync`, logged to `Console.Error`, drains and exits `0`. |
| Oversized payload (> 32 MiB) | `payload.Length > MaxPayloadSize` (write) or `payloadLength > MaxPayloadSize` (read) | Throws `InvalidOperationException` on write or `InvalidDataException` on read. |
| Malformed or null JSON in `LoadModel` / `Synthesize` | `EngineIpcProtocol.ReadJson` throws `JsonException` or `InvalidDataException` | Caught in `HandleLoadModelFrameAsync` / `StartSynthesis`; replies with `Error("invalid_request", ex.Message)` and keeps worker alive. |
| Overlapping `Synthesize` or `LoadModel` request | `_activeSynthesis is { IsCompleted: false }` | Replies with `Error("busy", ...)`; active job continues unaffected. |
| Unknown / unsupported opcode | `HandleAsync` `default` branch | Replies with `Error("unsupported_opcode", ...)` and keeps worker alive. |
| Expected worker domain error | `LoadModelAsync` or `SynthesizeAsync` throws `WorkerErrorException` | Replies with `Error(ex.Code, ex.Message)`. |
| Unexpected worker exception in `LoadModel` / `Synthesize` | Any other `Exception` in `LoadModelAsync` or `SynthesizeAsync` | `LoadModel` replies `Error("model_load_failed", ex.Message)`. `Synthesize` logs full exception to `Console.Error` and replies `Error("synthesis_failed", ex.Message)`. |
| Exception in `GetMetadata()` or `ListVoices()` | Derived override throws inside `HandleAsync` | **Not caught** by `HandleAsync` or `RunAsync` (unless `IOException`/`InvalidDataException`); propagates out of `RunAsync` and terminates the worker process. |
| Broken stdout pipe during background synthesis | `SendAsync` throws `IOException` inside `RunSynthesisAsync` | Faults `_activeSynthesis`; rethrown when `RunAsync`'s `finally` awaits `WaitForIdleAsync()`, terminating the worker with an unhandled exception. |
| Synthesis cancellation | `EngineOpcode.Cancel` or `WaitForIdleAsync()` cancels `_activeCts` | `RunSynthesisAsync` catches `OperationCanceledException` and emits `EndOfStream` (`0x22`). |

---

## 7. External & OS Dependencies

- **Target Framework:** `net10.0` (verified in [`MoonTTS.Engine.Protocol.csproj`](../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj)).
- **Third-Party NuGet Packages:** None. Uses only BCL namespaces (`System.Buffers`, `System.Buffers.Binary`, `System.Numerics`, `System.Runtime.InteropServices`, `System.Text.Json`, `System.Text.Json.Serialization`, `System.Text.Json.Serialization.Metadata`).
- **OS / Runtime Assumptions:**
  - **Binary stdio pipes:** `EngineWorkerRunner.RunAsync` assumes `stdin` and `stdout` are raw binary streams dedicated exclusively to protocol frames, with `stderr` reserved for diagnostics.
  - **Endianness:** Frame header length is explicitly big-endian (`BinaryPrimitives`), whereas `AudioDsp` uses `MemoryMarshal.Cast<byte, short>`, which assumes host little-endian byte order matching `PCM_SIGNED` little-endian audio.
  - **Windows executable convention:** `EngineManifest.Executable` documents that `.exe` is appended on Windows when missing (resolved by the host, not this assembly).

---

## 8. Notes & Cross-References

- **Protocol specification:** Full wire-format specification lives in [`IPC-engine-model.md`](../IPC-engine-model.md) and [Cross-Cutting IPC Architecture](../architecture/ipc-protocols.md) (referenced by [`MoonTTS.Engine.Protocol.csproj`](../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj)).
- **No-reply opcodes:** `Cancel` (`0x23`) and `Shutdown` (`0xFF`) produce no direct reply (`Cancel` causes the in-flight `Synthesize` job to emit `EndOfStream`, and `Shutdown` exits the loop).
- **Shared JSON context formatting:** `EngineProtocolJsonContext` sets `WriteIndented = true` for both on-disk manifests (`engine.json`, `voices.json`) and IPC JSON control frames; `EngineProcess` parses frames via `System.Text.Json` regardless of whitespace.
- **`GetMetadata()` / `ListVoices()` exceptions:** Derived workers return static metadata and in-memory voice lists; throwing unexpectedly from those overrides terminates `RunAsync`.
- **`EngineFrame.Flags`:** Reserved byte, always written as `0` and ignored by current host/worker implementations.
