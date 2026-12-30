using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Daemon.DTOs;
using MoonTTS.Infrastructure.Persistence;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - DaemonIpcProtocolTests (Class)
            - PipeNames_IncludeCurrentUserName()
            - SanitizePipeUserSegment_StripsUnsafeCharactersAndFallsBackToUser(...)
            - WriteAndReadFrameAsync_WithEmptyPayloadOpcodes_RoundTripsHeaderAndEmptyPayload(DaemonOpcode opcode)
            - WriteAndReadFrameAsync_WithAudioChunk_TransfersRawBinaryPcmWithoutBase64OrJsonWrapping()
            - WriteAndReadFrameAsync_WithExactMaxPayloadSize_RoundTripsSuccessfully()
            - WriteAndReadFrameAsync_WithJsonRequestAndResponse_RoundTripsViaAppJsonContext()
            - WriteFrameAsync_WithPayloadExceedingMaxPayloadSize_ThrowsInvalidOperationException()
            - ReadFrameAsync_OnEmptyOrTruncatedHeader_ThrowsEndOfStreamException(int byteCount)
            - ReadFrameAsync_WithTruncatedPayload_ThrowsEndOfStreamException()
            - ReadFrameAsync_WithInvalidPayloadLengthInHeader_ThrowsInvalidOperationException(int claimedLength)
            - AppJsonContext_RoundTripsAppConfig_PreservesAllProperties()
            - AppJsonContext_RoundTripsEngineConfig_PreservesAllProperties()
            - AppJsonContext_RoundTripsDictionaryEntries_PreservesAllProperties()
            - AppJsonContext_RoundTripsProfileDataStore_PreservesAllProperties()
            - AppJsonContext_RoundTripsHotkeyEntries_PreservesAllProperties()
            - AppJsonContext_RoundTripsHistoryEntries_PreservesAllProperties()
            - AppJsonContext_RoundTripsDaemonContractsAndAudioFormat_PreservesAllProperties()
            - AppJsonContext_RoundTripsUiStrings_PreservesAllProperties()
            - ModelIdJsonConverter_Write_WritesCanonicalStringOrNull()
            - ModelIdJsonConverter_Read_WithValidString_ReturnsParsedModelId()
            - ModelIdJsonConverter_Read_WithNullEmptyInvalidOrLegacyValues_ReturnsUnselected(string rawJson)
            - AppJsonContext_DeserializingAppConfigWithLegacyActiveModel_PreservesOtherSettings()
*/

/* Unit tests for DaemonIpcProtocol binary framing, AppJsonContext AOT serialization, and ModelIdJsonConverter */
public sealed class DaemonIpcProtocolTests
{
    /* Verifies daemon and playback control pipe names include the sanitized OS username */
    [Fact]
    public void PipeNames_IncludeCurrentUserName()
    {
        // Assert
        string user = DaemonIpcProtocol.SanitizePipeUserSegment(Environment.UserName);
        Assert.Equal($"Moon-TTS_Daemon_{user}", DaemonIpcProtocol.PipeName);
        Assert.Equal($"Moon-TTS_Playback_{user}", DaemonIpcProtocol.PlaybackControlPipeName);
    }

    /* Verifies pipe username sanitization removes separators, spaces, and unsafe characters */
    [Theory]
    [InlineData(null, "user")]
    [InlineData("", "user")]
    [InlineData("   ", "user")]
    [InlineData("alice", "alice")]
    [InlineData("../evil user/name", "evilusername")]
    [InlineData("...", "user")]
    [InlineData("bob_1-test.x", "bob_1-test.x")]
    public void SanitizePipeUserSegment_StripsUnsafeCharactersAndFallsBackToUser(string? raw, string expected)
    {
        Assert.Equal(expected, DaemonIpcProtocol.SanitizePipeUserSegment(raw));
    }

    /* Verifies empty-payload daemon opcodes write the exact 5-byte header, return Array.Empty<byte>(), and leave stream position exact */
    [Theory]
    [InlineData(DaemonOpcode.AudioEnd)]
    [InlineData(DaemonOpcode.Error)]
    public async Task WriteAndReadFrameAsync_WithEmptyPayloadOpcodes_RoundTripsHeaderAndEmptyPayload(DaemonOpcode opcode)
    {
        // Arrange
        using var stream = new MemoryStream();

        // Act
        await DaemonIpcProtocol.WriteFrameAsync(stream, opcode, ReadOnlyMemory<byte>.Empty);
        byte[] wire = stream.ToArray();
        stream.WriteByte(0xAB);
        stream.Position = 0;
        (DaemonOpcode actualOpcode, byte[] payload) = await DaemonIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(DaemonIpcProtocol.HeaderSize, wire.Length);
        Assert.Equal((byte)opcode, wire[0]);
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(wire.AsSpan(1, 4)));
        Assert.Equal(DaemonIpcProtocol.HeaderSize, stream.Position);
        Assert.Equal(opcode, actualOpcode);
        Assert.Empty(payload);
        Assert.Same(Array.Empty<byte>(), payload);
    }

    /* Verifies AudioChunk frames write raw PCM bytes directly after the 5-byte header without Base64 or JSON */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithAudioChunk_TransfersRawBinaryPcmWithoutBase64OrJsonWrapping()
    {
        // Arrange
        byte[] rawPcm = [0x00, 0xFF, 0x80, 0x7F, 0x01, 0xFE, 0x7B, 0x22, 0xDE, 0xAD, 0xBE, 0xEF];
        using var stream = new MemoryStream();

        // Act
        await DaemonIpcProtocol.WriteFrameAsync(stream, DaemonOpcode.AudioChunk, rawPcm);
        byte[] wire = stream.ToArray();
        stream.Position = 0;
        (DaemonOpcode actualOpcode, byte[] actualPayload) = await DaemonIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(DaemonIpcProtocol.HeaderSize + rawPcm.Length, wire.Length);
        Assert.Equal((byte)DaemonOpcode.AudioChunk, wire[0]);
        Assert.Equal(rawPcm.Length, BinaryPrimitives.ReadInt32BigEndian(wire.AsSpan(1, 4)));
        Assert.Equal(rawPcm, wire[DaemonIpcProtocol.HeaderSize..]);
        Assert.Equal(DaemonOpcode.AudioChunk, actualOpcode);
        Assert.Equal(rawPcm, actualPayload);
    }

    /* Verifies WriteFrameAsync and ReadFrameAsync accept and round-trip a payload of exact MaxPayloadSize bytes */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithExactMaxPayloadSize_RoundTripsSuccessfully()
    {
        // Arrange
        int maxSize = DaemonIpcProtocol.MaxPayloadSize;
        byte[] maxPayload = new byte[maxSize];
        maxPayload[0] = 0x11;
        maxPayload[maxSize / 2] = 0x55;
        maxPayload[^1] = 0xEE;
        using var stream = new MemoryStream(DaemonIpcProtocol.HeaderSize + maxSize);

        // Act
        await DaemonIpcProtocol.WriteFrameAsync(stream, DaemonOpcode.AudioChunk, maxPayload);
        stream.Position = 0;
        (DaemonOpcode actualOpcode, byte[] actualPayload) = await DaemonIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(DaemonOpcode.AudioChunk, actualOpcode);
        Assert.Equal(maxSize, actualPayload.Length);
        Assert.True(actualPayload.AsSpan().SequenceEqual(maxPayload));
        Assert.Equal(DaemonIpcProtocol.HeaderSize + maxSize, stream.Position);
    }

    /* Verifies Request and Response JSON frames round-trip sequentially through DaemonIpcProtocol and AppJsonContext */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithJsonRequestAndResponse_RoundTripsViaAppJsonContext()
    {
        // Arrange
        var request = new DaemonRequest
        {
            Action = DaemonIpcProtocol.ActionSynthesize,
            Text = "Hello daemon",
            Speed = 1.15f
        };
        var response = new DaemonResponse
        {
            Success = true,
            ActiveModel = "kokoro/v1",
            IdleSecondsRemaining = 295,
            Format = new AudioFormat(24000, 1, 16)
        };
        using var stream = new MemoryStream();

        byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(request, AppJsonContext.Default.DaemonRequest);
        byte[] responseBytes = JsonSerializer.SerializeToUtf8Bytes(response, AppJsonContext.Default.DaemonResponse);

        // Act
        await DaemonIpcProtocol.WriteFrameAsync(stream, DaemonOpcode.Request, requestBytes);
        await DaemonIpcProtocol.WriteFrameAsync(stream, DaemonOpcode.Response, responseBytes);
        stream.Position = 0;

        (DaemonOpcode reqOpcode, byte[] reqPayload) = await DaemonIpcProtocol.ReadFrameAsync(stream);
        (DaemonOpcode respOpcode, byte[] respPayload) = await DaemonIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(DaemonOpcode.Request, reqOpcode);
        DaemonRequest? actualRequest = JsonSerializer.Deserialize(reqPayload, AppJsonContext.Default.DaemonRequest);
        Assert.NotNull(actualRequest);
        Assert.Equal(request.Action, actualRequest.Action);
        Assert.Equal(request.Text, actualRequest.Text);
        Assert.Equal(request.Speed, actualRequest.Speed);

        Assert.Equal(DaemonOpcode.Response, respOpcode);
        DaemonResponse? actualResponse = JsonSerializer.Deserialize(respPayload, AppJsonContext.Default.DaemonResponse);
        Assert.NotNull(actualResponse);
        Assert.True(actualResponse.Success);
        Assert.Equal("kokoro/v1", actualResponse.ActiveModel);
        Assert.Equal(295, actualResponse.IdleSecondsRemaining);
        Assert.True(actualResponse.Format.HasValue);
        Assert.Equal(new AudioFormat(24000, 1, 16), actualResponse.Format.Value);
    }

    /* Verifies ReadFrameAsync throws EndOfStreamException on 0-byte EOF or truncated 5-byte frame headers */
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task ReadFrameAsync_OnEmptyOrTruncatedHeader_ThrowsEndOfStreamException(int byteCount)
    {
        // Arrange
        byte[] headerPrefix = [(byte)DaemonOpcode.Request, 0, 0, 0, 4];
        using var stream = new MemoryStream(headerPrefix[..byteCount]);

        // Act & Assert
        await Assert.ThrowsAsync<EndOfStreamException>(() => DaemonIpcProtocol.ReadFrameAsync(stream).AsTask());
    }

    /* Verifies ReadFrameAsync throws EndOfStreamException when the stream ends before the declared payload finishes */
    [Fact]
    public async Task ReadFrameAsync_WithTruncatedPayload_ThrowsEndOfStreamException()
    {
        // Arrange
        byte[] bytes = new byte[DaemonIpcProtocol.HeaderSize + 6];
        bytes[0] = (byte)DaemonOpcode.AudioChunk;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(1, 4), 16);
        using var stream = new MemoryStream(bytes);

        // Act & Assert
        await Assert.ThrowsAsync<EndOfStreamException>(() => DaemonIpcProtocol.ReadFrameAsync(stream).AsTask());
    }

    /* Verifies ReadFrameAsync throws InvalidOperationException with the claimed byte count on negative or oversized header lengths */
    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(DaemonIpcProtocol.MaxPayloadSize + 1)]
    public async Task ReadFrameAsync_WithInvalidPayloadLengthInHeader_ThrowsInvalidOperationException(int claimedLength)
    {
        // Arrange
        byte[] header = new byte[DaemonIpcProtocol.HeaderSize];
        header[0] = (byte)DaemonOpcode.AudioChunk;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), claimedLength);
        using var stream = new MemoryStream(header);

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DaemonIpcProtocol.ReadFrameAsync(stream).AsTask());

        // Assert
        Assert.False(string.IsNullOrEmpty(ex.Message));
        Assert.Contains(claimedLength.ToString(), ex.Message, StringComparison.Ordinal);
    }

    /* Verifies AppJsonContext round-trips AppConfig including ModelId converter integration */
    [Fact]
    public void AppJsonContext_RoundTripsAppConfig_PreservesAllProperties()
    {
        // Arrange
        var original = new AppConfig
        {
            CustomModelsDirectory = "/custom/models",
            ActiveModel = new ModelId("kokoro", "v1-fp16"),
            AlwaysOnTop = false,
            HideOnSynth = true,
            QueueSpeech = true,
            OpenOnStartup = true,
            DefaultMonitor = 2,
            RememberPosition = true,
            PosX = 320,
            PosY = 240,
            ToggleAppHotkey = "Ctrl+Shift+T",
            CreateMicOnStartup = true,
            EnablePrimaryPlayback = false,
            PrimaryAudioDeviceId = "alsa_output.pci",
            PrimaryVolume = 85,
            EnableMonitorPlayback = true,
            MonitorAudioDeviceId = "MoonTTS_VirtualMic",
            MonitorVolume = 60,
            SaveHistory = false,
            Language = "es"
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.AppConfig);
        AppConfig? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfig);

        // Assert
        Assert.Contains("\"ActiveModel\": \"kokoro/v1-fp16\"", json, StringComparison.Ordinal);
        Assert.NotNull(actual);
        Assert.Equal(original.CustomModelsDirectory, actual.CustomModelsDirectory);
        Assert.Equal(original.ActiveModel, actual.ActiveModel);
        Assert.Equal(original.AlwaysOnTop, actual.AlwaysOnTop);
        Assert.Equal(original.HideOnSynth, actual.HideOnSynth);
        Assert.Equal(original.QueueSpeech, actual.QueueSpeech);
        Assert.Equal(original.OpenOnStartup, actual.OpenOnStartup);
        Assert.Equal(original.DefaultMonitor, actual.DefaultMonitor);
        Assert.Equal(original.RememberPosition, actual.RememberPosition);
        Assert.Equal(original.PosX, actual.PosX);
        Assert.Equal(original.PosY, actual.PosY);
        Assert.Equal(original.ToggleAppHotkey, actual.ToggleAppHotkey);
        Assert.Equal(original.CreateMicOnStartup, actual.CreateMicOnStartup);
        Assert.Equal(original.EnablePrimaryPlayback, actual.EnablePrimaryPlayback);
        Assert.Equal(original.PrimaryAudioDeviceId, actual.PrimaryAudioDeviceId);
        Assert.Equal(original.PrimaryVolume, actual.PrimaryVolume);
        Assert.Equal(original.EnableMonitorPlayback, actual.EnableMonitorPlayback);
        Assert.Equal(original.MonitorAudioDeviceId, actual.MonitorAudioDeviceId);
        Assert.Equal(original.MonitorVolume, actual.MonitorVolume);
        Assert.Equal(original.SaveHistory, actual.SaveHistory);
        Assert.Equal(original.Language, actual.Language);
    }

    /* Verifies AppJsonContext round-trips EngineConfig */
    [Fact]
    public void AppJsonContext_RoundTripsEngineConfig_PreservesAllProperties()
    {
        // Arrange
        var original = new EngineConfig { VoiceId = "af_bella", Speed = 1.35f };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.EngineConfig);
        EngineConfig? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.EngineConfig);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(original.VoiceId, actual.VoiceId);
        Assert.Equal(original.Speed, actual.Speed);
    }

    /* Verifies AppJsonContext round-trips List<DictionaryEntry> */
    [Fact]
    public void AppJsonContext_RoundTripsDictionaryEntries_PreservesAllProperties()
    {
        // Arrange
        var original = new List<DictionaryEntry>
        {
            new() { Id = Guid.NewGuid(), Original = "TTS", Spelling = "Text to Speech", CaseSensitive = true },
            new() { Id = Guid.NewGuid(), Original = "api", Spelling = "A P I", CaseSensitive = false }
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.ListDictionaryEntry);
        List<DictionaryEntry>? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListDictionaryEntry);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(2, actual.Count);
        for (int i = 0; i < original.Count; i++)
        {
            Assert.Equal(original[i].Id, actual[i].Id);
            Assert.Equal(original[i].Original, actual[i].Original);
            Assert.Equal(original[i].Spelling, actual[i].Spelling);
            Assert.Equal(original[i].CaseSensitive, actual[i].CaseSensitive);
        }
    }

    /* Verifies AppJsonContext round-trips ProfileDataStore and nested HotkeyProfile entries */
    [Fact]
    public void AppJsonContext_RoundTripsProfileDataStore_PreservesAllProperties()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        var original = new ProfileDataStore
        {
            ActiveProfileName = "Gaming",
            Profiles =
            [
                new HotkeyProfile
                {
                    Name = "Gaming",
                    FolderName = "Gaming_1",
                    Entries = [new HotkeyEntry { Id = entryId, Hotkey = "Ctrl+Alt+1", Text = "On my way" }]
                }
            ]
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.ProfileDataStore);
        ProfileDataStore? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.ProfileDataStore);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal("Gaming", actual.ActiveProfileName);
        HotkeyProfile profile = Assert.Single(actual.Profiles);
        Assert.Equal("Gaming", profile.Name);
        Assert.Equal("Gaming_1", profile.FolderName);
        HotkeyEntry entry = Assert.Single(profile.Entries);
        Assert.Equal(entryId, entry.Id);
        Assert.Equal("Ctrl+Alt+1", entry.Hotkey);
        Assert.Equal("On my way", entry.Text);
    }

    /* Verifies AppJsonContext round-trips List<HotkeyEntry> */
    [Fact]
    public void AppJsonContext_RoundTripsHotkeyEntries_PreservesAllProperties()
    {
        // Arrange
        var original = new List<HotkeyEntry>
        {
            new() { Id = Guid.NewGuid(), Hotkey = "Ctrl+Alt+H", Text = "Hello" },
            new() { Id = Guid.NewGuid(), Hotkey = "Ctrl+Shift+B", Text = "Bye" }
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.ListHotkeyEntry);
        List<HotkeyEntry>? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListHotkeyEntry);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(2, actual.Count);
        for (int i = 0; i < original.Count; i++)
        {
            Assert.Equal(original[i].Id, actual[i].Id);
            Assert.Equal(original[i].Hotkey, actual[i].Hotkey);
            Assert.Equal(original[i].Text, actual[i].Text);
        }
    }

    /* Verifies AppJsonContext round-trips List<HistoryEntry> including ModelId property */
    [Fact]
    public void AppJsonContext_RoundTripsHistoryEntries_PreservesAllProperties()
    {
        // Arrange
        var createdAt = new DateTime(2026, 6, 15, 12, 30, 45, DateTimeKind.Utc);
        var original = new List<HistoryEntry>
        {
            new()
            {
                Id = Guid.NewGuid(),
                Text = "Raw text",
                CreatedAt = createdAt,
                WavFileName = "sample.wav",
                Model = new ModelId("kitten", "nano"),
                Voice = "expr-voice-2",
                ProcessedText = "Processed text",
                Speed = 1.1f
            }
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.ListHistoryEntry);
        List<HistoryEntry>? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListHistoryEntry);

        // Assert
        Assert.NotNull(actual);
        HistoryEntry item = Assert.Single(actual);
        Assert.Equal(original[0].Id, item.Id);
        Assert.Equal(original[0].Text, item.Text);
        Assert.Equal(original[0].CreatedAt, item.CreatedAt);
        Assert.Equal(original[0].WavFileName, item.WavFileName);
        Assert.Equal(original[0].Model, item.Model);
        Assert.Equal(original[0].Voice, item.Voice);
        Assert.Equal(original[0].ProcessedText, item.ProcessedText);
        Assert.Equal(original[0].Speed, item.Speed);
    }

    /* Verifies AppJsonContext round-trips DaemonRequest, DaemonResponse, and AudioFormat */
    [Fact]
    public void AppJsonContext_RoundTripsDaemonContractsAndAudioFormat_PreservesAllProperties()
    {
        // Arrange
        var format = new AudioFormat(48000, 2, 16);
        var request = new DaemonRequest { Action = DaemonIpcProtocol.ActionStatus, Text = "ping", Speed = 0.9f };
        var response = new DaemonResponse
        {
            Success = false,
            ErrorMessage = "No model loaded",
            ActiveModel = null,
            IdleSecondsRemaining = 120,
            Format = format
        };

        // Act
        string formatJson = JsonSerializer.Serialize(format, AppJsonContext.Default.AudioFormat);
        AudioFormat actualFormat = JsonSerializer.Deserialize(formatJson, AppJsonContext.Default.AudioFormat);

        string reqJson = JsonSerializer.Serialize(request, AppJsonContext.Default.DaemonRequest);
        DaemonRequest? actualReq = JsonSerializer.Deserialize(reqJson, AppJsonContext.Default.DaemonRequest);

        string respJson = JsonSerializer.Serialize(response, AppJsonContext.Default.DaemonResponse);
        DaemonResponse? actualResp = JsonSerializer.Deserialize(respJson, AppJsonContext.Default.DaemonResponse);

        // Assert
        Assert.Equal(format, actualFormat);
        Assert.NotNull(actualReq);
        Assert.Equal(request.Action, actualReq.Action);
        Assert.Equal(request.Text, actualReq.Text);
        Assert.Equal(request.Speed, actualReq.Speed);

        Assert.NotNull(actualResp);
        Assert.Equal(response.Success, actualResp.Success);
        Assert.Equal(response.ErrorMessage, actualResp.ErrorMessage);
        Assert.Null(actualResp.ActiveModel);
        Assert.Equal(response.IdleSecondsRemaining, actualResp.IdleSecondsRemaining);
        Assert.True(actualResp.Format.HasValue);
        Assert.Equal(format, actualResp.Format.Value);
    }

    /* Verifies WriteFrameAsync throws InvalidOperationException with byte counts when payload exceeds MaxPayloadSize */
    [Fact]
    public async Task WriteFrameAsync_WithPayloadExceedingMaxPayloadSize_ThrowsInvalidOperationException()
    {
        // Arrange
        int oversizedLength = DaemonIpcProtocol.MaxPayloadSize + 1;
        byte[] oversizedPayload = new byte[oversizedLength];

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DaemonIpcProtocol.WriteFrameAsync(Stream.Null, DaemonOpcode.AudioChunk, oversizedPayload)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5)));

        // Assert
        Assert.False(string.IsNullOrEmpty(ex.Message));
        Assert.Contains(oversizedLength.ToString(), ex.Message, StringComparison.Ordinal);
        Assert.Contains(DaemonIpcProtocol.MaxPayloadSize.ToString(), ex.Message, StringComparison.Ordinal);
    }

    /* Verifies AppJsonContext round-trips UiStrings localization properties */
    [Fact]
    public void AppJsonContext_RoundTripsUiStrings_PreservesAllProperties()
    {
        // Arrange
        var original = new UiStrings
        {
            TrayOpen = "Abrir Moon-TTS",
            QuickSettingsTitle = "Ajustes rápidos",
            SpeakTextAria = "Hablar texto",
            ModelNotInstalled = "Modelo no instalado"
        };

        // Act
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.UiStrings);
        UiStrings? actual = JsonSerializer.Deserialize(json, AppJsonContext.Default.UiStrings);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(original.TrayOpen, actual.TrayOpen);
        Assert.Equal(original.QuickSettingsTitle, actual.QuickSettingsTitle);
        Assert.Equal(original.SpeakTextAria, actual.SpeakTextAria);
        Assert.Equal(original.ModelNotInstalled, actual.ModelNotInstalled);
        Assert.Equal(original.GeneralTab, actual.GeneralTab);
    }

    /* Verifies ModelIdJsonConverter writes canonical "<engine>/<model>" for valid ids and JSON null for Unselected */
    [Fact]
    public void ModelIdJsonConverter_Write_WritesCanonicalStringOrNull()
    {
        // Arrange
        var converter = new ModelIdJsonConverter();
        var options = new JsonSerializerOptions();

        // Act
        string validJson = WriteModelId(converter, new ModelId("kokoro", "v1"), options);
        string unselectedJson = WriteModelId(converter, ModelId.Unselected, options);

        // Assert
        Assert.Equal("\"kokoro/v1\"", validJson);
        Assert.Equal("null", unselectedJson);
    }

    /* Verifies ModelIdJsonConverter reads canonical "<engine>/<model>" strings back into ModelId */
    [Fact]
    public void ModelIdJsonConverter_Read_WithValidString_ReturnsParsedModelId()
    {
        // Arrange
        var converter = new ModelIdJsonConverter();
        var options = new JsonSerializerOptions();

        // Act
        ModelId actual = ReadModelId(converter, "\"kokoro/v1\"", options);

        // Assert
        Assert.False(actual.IsUnselected);
        Assert.Equal("kokoro", actual.EngineId);
        Assert.Equal("v1", actual.ModelName);
    }

    /* Verifies ModelIdJsonConverter maps null, empty, legacy numeric, malformed, and object tokens to Unselected */
    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("0")]
    [InlineData("42")]
    [InlineData("\"noslash\"")]
    [InlineData("\"kokoro/\"")]
    [InlineData("\"/v1\"")]
    [InlineData("{\"old\":1}")]
    [InlineData("[1,2]")]
    [InlineData("true")]
    public void ModelIdJsonConverter_Read_WithNullEmptyInvalidOrLegacyValues_ReturnsUnselected(string rawJson)
    {
        // Arrange
        var converter = new ModelIdJsonConverter();
        var options = new JsonSerializerOptions();

        // Act
        ModelId actual = ReadModelId(converter, rawJson, options);

        // Assert
        Assert.True(actual.IsUnselected);
        Assert.Equal(ModelId.Unselected, actual);
    }

    /* Verifies legacy or unexpected ActiveModel JSON values inside AppConfig leave surrounding settings intact */
    [Fact]
    public void AppJsonContext_DeserializingAppConfigWithLegacyActiveModel_PreservesOtherSettings()
    {
        // Arrange
        const string json = """
            {
              "ActiveModel": { "old": 1 },
              "PrimaryVolume": 65,
              "Language": "es"
            }
            """;

        // Act
        AppConfig? config = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfig);

        // Assert
        Assert.NotNull(config);
        Assert.Equal(ModelId.Unselected, config.ActiveModel);
        Assert.Equal(65, config.PrimaryVolume);
        Assert.Equal("es", config.Language);
    }

    /* Serializes a single ModelId token through ModelIdJsonConverter using Utf8JsonWriter */
    private static string WriteModelId(ModelIdJsonConverter converter, ModelId value, JsonSerializerOptions options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            converter.Write(writer, value, options);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /* Deserializes a single JSON token through ModelIdJsonConverter using Utf8JsonReader */
    private static ModelId ReadModelId(ModelIdJsonConverter converter, string rawJson, JsonSerializerOptions options)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(rawJson);
        var reader = new Utf8JsonReader(utf8);
        Assert.True(reader.Read());
        return converter.Read(ref reader, typeof(ModelId), options);
    }
}
