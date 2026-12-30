using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Infrastructure.Audio.Linux;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - LinuxAudioAdaptersTests (Class)
            - ParsePactlSinks_WithMultipleSinks_ParsesRealNamesAndDescriptions()
            - ParsePactlSinks_WhenDescriptionMissing_FallsBackToRealName()
            - ParsePactlSinks_WithEmptyOrWhitespaceInput_ReturnsEmptyList(string input)
            - ParseWpctlSinks_WithTreeGlyphsDefaultMarkerAndVolume_ParsesCleanIdsAndDescriptions()
            - ParseWpctlSinks_WhenSinksSectionMissing_ReturnsEmptyList(string input)
            - ParseWpctlSinks_WhenSinkDescriptionContainsSourcesColon_DoesNotTruncateSinkName()
            - ParseWpctlSinks_WhenSinkDescriptionEndsWithColon_DoesNotTreatAsSectionHeader()
            - ParseWpctlSinks_WhenSinkDescriptionIsWhitespaceOnly_FallsBackToId()
            - GetSinks_WhenPactlReturnsSinks_UsesPactlWithoutCallingWpctl()
            - GetSinks_WhenPactlFailsOrReturnsEmpty_FallsBackToWpctl(bool pactlSuccess, string pactlOutput)
            - GetSinks_WhenPactlReturnsNullValue_FallsThroughToWpctl()
            - GetSinks_WhenWpctlReturnsWhitespaceNullOrEmptySinksSection_ReturnsEmptyList(string? wpctlOutput)
            - GetSinks_WhenBothPactlAndWpctlFail_ReturnsEmptyList()
            - Exists_WhenPactlListsVirtualSinkCaseInsensitively_ReturnsTrueWithoutCallingWpctl(string sinkEntry)
            - Exists_WhenPactlMissesOrFailsAndWpctlContainsSink_ReturnsTrue(bool pactlSuccess, string pactlOutput)
            - Exists_WhenPactlOrWpctlReturnsNullSuccessValue_ReturnsFalseWithoutThrowing(bool pactlReturnsNull)
            - Exists_WhenAbsentInBothOrBothFail_ReturnsFalse()
            - EnsureCreated_WhenAlreadyExists_ShortCircuitsWithoutLoadingModules()
            - EnsureCreated_WhenAbsentAndPactlSucceeds_LoadsNullSinkAndRemapSource()
            - EnsureCreated_WhenPactlRemapSourceFails_ReturnsFailureWithoutPwCliFallback()
            - EnsureCreated_WhenPactlNullSinkFails_FallsBackToPwCli()
            - EnsureCreated_WhenBothPactlAndPwCliFail_ReturnsFailureWithErrorMessage()
            - EnsureCreated_CommandArguments_DoNotContainLiteralShellSingleQuotes(bool pactlNullSinkSucceeds)
            - GetAvailableDevices_IncludesDefaultVirtualMicAndDeduplicatedNativeSinks()
            - GetAvailableDevices_WhenVirtualMicCreationFails_OmitsVirtualMicAndReturnsDefaultAndNativeSinks()
            - GetAvailableDevices_WhenCommandRunnerThrows_ReturnsFailureWithExceptionDetails()
            - OpenSinkSession_NormalizesDefaultSinkIds_OmitsTargetFlag(string? targetSinkId)
            - OpenSinkSession_WithExplicitSinkId_PassesTargetFlag()
            - StartSinkSession_WithNumericWirePlumberSinkId_PrefersPwPlayAndFallsBackToPaplay()
            - StartSinkSession_MapsBitDepthToExpectedFormatIdentifiers(short bitDepth, string expectedPaplayFormat, string expectedPwFormat)
            - StartSinkSession_WhenSampleRateAndChannelsBelowMinimum_ClampsToMinimums()
            - StartSinkSession_WhenPaplayFails_FallsBackToPwPlay()
            - StartSinkSession_WhenPaplayReturnsNullSession_FallsBackToPwPlay()
            - StartSinkSession_WhenPwPlayReturnsNullSession_ReturnsFailure()
            - StartSinkSession_WhenBothPaplayAndPwPlayFail_ReturnsCombinedErrorMessage()
            - StartSinkSession_WhenTargetSinkContainsDoubleQuotes_PassesLiteralArgumentUnescaped()
            - StartSinkSession_WhenTargetSinkContainsBackslash_PassesLiteralArgumentUnescaped()
            - FakeLinuxCommandRunner (Nested Class)
            - StubAudioSinkSession (Nested Class)
*/

/* Unit tests for LinuxDeviceEnumerator, LinuxVirtualMicService, and LinuxAudioStreamer adapters */
public sealed class LinuxAudioAdaptersTests
{
    /* Verifies ParsePactlSinks extracts Name and Description across multiple sink blocks */
    [Fact]
    public void ParsePactlSinks_WithMultipleSinks_ParsesRealNamesAndDescriptions()
    {
        // Arrange
        const string output = """
            Sink #42
                State: SUSPENDED
                Name: alsa_output.pci-0000_00_1f.3.analog-stereo
                Description: Built-in Audio Analog Stereo
                Driver: PipeWire

            Sink #55
                State: RUNNING
                Name: bluez_output.AA_BB_CC.1
                Description: Studio Headphones
                Sample Specification: s16le 2ch 48000Hz
            """;

        // Act
        var sinks = LinuxDeviceEnumerator.ParsePactlSinks(output);

        // Assert
        Assert.Equal(2, sinks.Count);
        Assert.Equal(new LinuxSink("alsa_output.pci-0000_00_1f.3.analog-stereo", "Built-in Audio Analog Stereo"), sinks[0]);
        Assert.Equal(new LinuxSink("bluez_output.AA_BB_CC.1", "Studio Headphones"), sinks[1]);
    }

    /* Verifies ParsePactlSinks falls back to Name when Description is missing */
    [Fact]
    public void ParsePactlSinks_WhenDescriptionMissing_FallsBackToRealName()
    {
        // Arrange
        const string output = """
            Sink #7
                State: IDLE
                Name: raw_sink.no_desc
            """;

        // Act
        var sinks = LinuxDeviceEnumerator.ParsePactlSinks(output);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("raw_sink.no_desc", "raw_sink.no_desc"), sinks[0]);
    }

    /* Verifies ParsePactlSinks returns an empty list for empty or whitespace inputs */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\r\n")]
    public void ParsePactlSinks_WithEmptyOrWhitespaceInput_ReturnsEmptyList(string input)
    {
        // Arrange & Act
        var sinks = LinuxDeviceEnumerator.ParsePactlSinks(input);

        // Assert
        Assert.Empty(sinks);
    }

    /* Verifies ParseWpctlSinks strips tree glyphs, default markers, and volume suffixes and stops at Sources */
    [Fact]
    public void ParseWpctlSinks_WithTreeGlyphsDefaultMarkerAndVolume_ParsesCleanIdsAndDescriptions()
    {
        // Arrange
        const string output = """
            Audio
             ├─ Devices:
             │      40. Built-in Audio [alsa]
             │
             ├─ Sinks:
             │  *   46. Built-in Audio Analog Stereo [vol: 0.85]
             │      51. PCM2902 Audio Codec [vol: 1.00 MUTED]
             └──    58. Moon-TTS Virtual Sink
             │
             ├─ Sources:
             │  *   62. Built-in Microphone [vol: 0.90]
            """;

        // Act
        var sinks = LinuxDeviceEnumerator.ParseWpctlSinks(output);

        // Assert
        Assert.Equal(3, sinks.Count);
        Assert.Equal(new LinuxSink("46", "Built-in Audio Analog Stereo"), sinks[0]);
        Assert.Equal(new LinuxSink("51", "PCM2902 Audio Codec"), sinks[1]);
        Assert.Equal(new LinuxSink("58", "Moon-TTS Virtual Sink"), sinks[2]);
    }

    /* Verifies ParseWpctlSinks returns an empty list when the Sinks section is absent */
    [Theory]
    [InlineData("")]
    [InlineData("Audio\n ├─ Sources:\n │  * 50. Built-in Mic [vol: 1.00]")]
    public void ParseWpctlSinks_WhenSinksSectionMissing_ReturnsEmptyList(string input)
    {
        // Arrange & Act
        var sinks = LinuxDeviceEnumerator.ParseWpctlSinks(input);

        // Assert
        Assert.Empty(sinks);
    }

    /* Verifies ParseWpctlSinks parses lines section-by-section without truncating descriptions containing "Sources:" */
    [Fact]
    public void ParseWpctlSinks_WhenSinkDescriptionContainsSourcesColon_DoesNotTruncateSinkName()
    {
        // Arrange
        const string output = """
            Audio
             ├─ Sinks:
             │  *   46. Audio Sources: Analog [vol: 0.85]
             │
             ├─ Sources:
             │  *   62. Built-in Microphone [vol: 0.90]
            """;

        // Act
        var sinks = LinuxDeviceEnumerator.ParseWpctlSinks(output);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("46", "Audio Sources: Analog"), sinks[0]);
    }

    /* Verifies ParseWpctlSinks does not treat a sink entry whose description ends with ':' as a section header */
    [Fact]
    public void ParseWpctlSinks_WhenSinkDescriptionEndsWithColon_DoesNotTreatAsSectionHeader()
    {
        // Arrange
        const string output = """
            Audio
             ├─ Sinks:
             │  *   45. Studio Monitor:
             │      46. Desk Speakers [vol: 0.90]
             │
             ├─ Sources:
             │  *   62. Built-in Microphone [vol: 0.90]
            """;

        // Act
        var sinks = LinuxDeviceEnumerator.ParseWpctlSinks(output);

        // Assert
        Assert.Equal(2, sinks.Count);
        Assert.Equal(new LinuxSink("45", "Studio Monitor:"), sinks[0]);
        Assert.Equal(new LinuxSink("46", "Desk Speakers"), sinks[1]);
    }

    /* Verifies ParseWpctlSinks falls back to the sink ID when the matched description trims to empty */
    [Fact]
    public void ParseWpctlSinks_WhenSinkDescriptionIsWhitespaceOnly_FallsBackToId()
    {
        // Arrange - two trailing spaces after '.' allow WpctlSinkLineRegex to match group 2 as a single space
        const string output = "Audio\n ├─ Sinks:\n │  45.  \n ├─ Sources:\n │  *   62. Built-in Microphone [vol: 0.90]";

        // Act
        var sinks = LinuxDeviceEnumerator.ParseWpctlSinks(output);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("45", "45"), sinks[0]);
    }

    /* Verifies GetSinks prefers pactl output and avoids invoking wpctl when pactl succeeds */
    [Fact]
    public void GetSinks_WhenPactlReturnsSinks_UsesPactlWithoutCallingWpctl()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) => file == "pactl" && string.Join(' ', args) == "list sinks"
                ? Result<string>.Success("Sink #1\nName: sink.one\nDescription: Sink One")
                : Result<string>.Failure("unexpected command")
        };

        // Act
        var sinks = LinuxDeviceEnumerator.GetSinks(runner);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("sink.one", "Sink One"), sinks[0]);
        Assert.Equal(new[] { ("pactl", "list sinks") }, runner.JoinedCommandCalls());
    }

    /* Verifies GetSinks falls back to wpctl when pactl fails, returns empty, or yields no sinks */
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "   ")]
    [InlineData(true, "no sink blocks here")]
    public void GetSinks_WhenPactlFailsOrReturnsEmpty_FallsBackToWpctl(bool pactlSuccess, string pactlOutput)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => pactlSuccess
                    ? Result<string>.Success(pactlOutput)
                    : Result<string>.Failure("pactl missing"),
                "wpctl" => Result<string>.Success("Sinks:\n * 42. Fallback Speaker [vol: 0.75]\nSources:"),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        var sinks = LinuxDeviceEnumerator.GetSinks(runner);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("42", "Fallback Speaker"), sinks[0]);
        Assert.Equal(new[] { ("pactl", "list sinks"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies GetSinks falls through to wpctl without throwing when pactl returns a null success value */
    [Fact]
    public void GetSinks_WhenPactlReturnsNullValue_FallsThroughToWpctl()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => Result<string>.Success(null!),
                "wpctl" => Result<string>.Success("Sinks:\n * 42. Fallback Speaker [vol: 0.75]\nSources:"),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        var sinks = LinuxDeviceEnumerator.GetSinks(runner);

        // Assert
        Assert.Single(sinks);
        Assert.Equal(new LinuxSink("42", "Fallback Speaker"), sinks[0]);
        Assert.Equal(new[] { ("pactl", "list sinks"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies GetSinks returns an empty list cleanly when wpctl returns whitespace, null, or an empty Sinks section */
    [Theory]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Audio\n ├─ Sinks:\n ├─ Sources:\n")]
    public void GetSinks_WhenWpctlReturnsWhitespaceNullOrEmptySinksSection_ReturnsEmptyList(string? wpctlOutput)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => Result<string>.Failure("pactl missing"),
                "wpctl" => Result<string>.Success(wpctlOutput!),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        var sinks = LinuxDeviceEnumerator.GetSinks(runner);

        // Assert
        Assert.Empty(sinks);
        Assert.Equal(new[] { ("pactl", "list sinks"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies GetSinks returns an empty list when both pactl and wpctl fail */
    [Fact]
    public void GetSinks_WhenBothPactlAndWpctlFail_ReturnsEmptyList()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (_, _, _) => Result<string>.Failure("command unavailable")
        };

        // Act
        var sinks = LinuxDeviceEnumerator.GetSinks(runner);

        // Assert
        Assert.Empty(sinks);
        Assert.Equal(new[] { ("pactl", "list sinks"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies Exists detects Moon-TTS_Sink case-insensitively via pactl without calling wpctl */
    [Theory]
    [InlineData("42\tMoon-TTS_Sink\tPipeWire\tfloat32le")]
    [InlineData("42\tmoon-tts_sink\tPipeWire\tfloat32le")]
    [InlineData("42\tMOON-TTS_SINK\tPipeWire\tfloat32le")]
    public void Exists_WhenPactlListsVirtualSinkCaseInsensitively_ReturnsTrueWithoutCallingWpctl(string sinkEntry)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) => file == "pactl" && string.Join(' ', args) == "list sinks short"
                ? Result<string>.Success(sinkEntry)
                : Result<string>.Failure("unexpected")
        };

        // Act
        bool exists = LinuxVirtualMicService.Exists(runner);

        // Assert
        Assert.True(exists);
        Assert.Equal(new[] { ("pactl", "list sinks short") }, runner.JoinedCommandCalls());
    }

    /* Verifies Exists falls back to wpctl status when pactl fails or does not list the virtual sink */
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "10\talsa_output.default\tPipeWire")]
    public void Exists_WhenPactlMissesOrFailsAndWpctlContainsSink_ReturnsTrue(bool pactlSuccess, string pactlOutput)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => pactlSuccess
                    ? Result<string>.Success(pactlOutput)
                    : Result<string>.Failure("pactl failed"),
                "wpctl" => Result<string>.Success("Sinks:\n 55. moon-tts_sink [vol: 1.00]"),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        bool exists = LinuxVirtualMicService.Exists(runner);

        // Assert
        Assert.True(exists);
        Assert.Equal(new[] { ("pactl", "list sinks short"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies Exists returns false without throwing when pactl or wpctl returns a null success value */
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exists_WhenPactlOrWpctlReturnsNullSuccessValue_ReturnsFalseWithoutThrowing(bool pactlReturnsNull)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => pactlReturnsNull
                    ? Result<string>.Success(null!)
                    : Result<string>.Failure("pactl unavailable"),
                "wpctl" => Result<string>.Success(null!),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        bool exists = LinuxVirtualMicService.Exists(runner);

        // Assert
        Assert.False(exists);
        Assert.Equal(new[] { ("pactl", "list sinks short"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies Exists returns false when the virtual sink is absent from both pactl and wpctl */
    [Fact]
    public void Exists_WhenAbsentInBothOrBothFail_ReturnsFalse()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pactl" => Result<string>.Success("1\talsa_output.pci"),
                "wpctl" => Result<string>.Success("Sinks:\n * 46. Built-in Audio"),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        bool exists = LinuxVirtualMicService.Exists(runner);

        // Assert
        Assert.False(exists);
        Assert.Equal(new[] { ("pactl", "list sinks short"), ("wpctl", "status") }, runner.JoinedCommandCalls());
    }

    /* Verifies EnsureCreated short-circuits when Exists returns true without loading modules */
    [Fact]
    public void EnsureCreated_WhenAlreadyExists_ShortCircuitsWithoutLoadingModules()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) => file == "pactl" && string.Join(' ', args) == "list sinks short"
                ? Result<string>.Success("99\tMoon-TTS_Sink\tPipeWire")
                : Result<string>.Failure("should not load modules")
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { ("pactl", "list sinks short") }, runner.JoinedCommandCalls());
    }

    /* Verifies EnsureCreated loads null-sink and remap-source via pactl when absent */
    [Fact]
    public void EnsureCreated_WhenAbsentAndPactlSucceeds_LoadsNullSinkAndRemapSource()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) =>
            {
                string joined = string.Join(' ', args);
                if (file == "pactl" && joined == "list sinks short")
                    return Result<string>.Success("1\talsa_output");
                if (file == "wpctl" && joined == "status")
                    return Result<string>.Success("Sinks:\n 1. Speaker");
                if (file == "pactl" && joined.StartsWith("load-module", StringComparison.Ordinal))
                    return Result<string>.Success("42");
                return Result<string>.Failure("unexpected");
            }
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(4, runner.CommandCalls.Count);
        Assert.Equal("pactl", runner.CommandCalls[2].FileName);
        Assert.Contains("module-null-sink", runner.CommandCalls[2].Arguments);
        Assert.Contains($"sink_name={LinuxVirtualMicService.SinkName}", runner.CommandCalls[2].Arguments);
        Assert.Equal("pactl", runner.CommandCalls[3].FileName);
        Assert.Contains("module-remap-source", runner.CommandCalls[3].Arguments);
        Assert.Contains($"master={LinuxVirtualMicService.SinkName}.monitor", runner.CommandCalls[3].Arguments);
        Assert.Contains($"source_name={LinuxVirtualMicService.SourceName}", runner.CommandCalls[3].Arguments);
    }

    /* Verifies EnsureCreated returns failure without calling pw-cli when remap-source fails */
    [Fact]
    public void EnsureCreated_WhenPactlRemapSourceFails_ReturnsFailureWithoutPwCliFallback()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) =>
            {
                string joined = string.Join(' ', args);
                if (file == "pactl" && joined == "list sinks short")
                    return Result<string>.Success("");
                if (file == "wpctl")
                    return Result<string>.Success("");
                if (file == "pactl" && joined.Contains("module-null-sink", StringComparison.Ordinal))
                    return Result<string>.Success("10");
                if (file == "pactl" && joined.Contains("module-remap-source", StringComparison.Ordinal))
                    return Result<string>.Failure("remap denied");
                return Result<string>.Failure("unexpected");
            }
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("remap denied", result.ErrorMessage);
        Assert.DoesNotContain(runner.CommandCalls, c => c.FileName == "pw-cli");
    }

    /* Verifies EnsureCreated falls back to pw-cli when pactl module-null-sink fails */
    [Fact]
    public void EnsureCreated_WhenPactlNullSinkFails_FallsBackToPwCli()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) => file switch
            {
                "pactl" => Result<string>.Failure("pactl refused"),
                "wpctl" => Result<string>.Failure("wpctl refused"),
                "pw-cli" when string.Join(' ', args).StartsWith("create-node adapter", StringComparison.Ordinal) =>
                    Result<string>.Success("id 77"),
                _ => Result<string>.Failure("unexpected")
            }
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Contains(runner.CommandCalls, c =>
            c.FileName == "pw-cli" &&
            string.Join(' ', c.Arguments).Contains($"node.name=\"{LinuxVirtualMicService.SinkName}\"", StringComparison.Ordinal));
    }

    /* Verifies EnsureCreated returns failure containing the pw-cli error when both tools fail */
    [Fact]
    public void EnsureCreated_WhenBothPactlAndPwCliFail_ReturnsFailureWithErrorMessage()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, _, _) => file switch
            {
                "pw-cli" => Result<string>.Failure("pw-cli socket error"),
                _ => Result<string>.Failure("unavailable")
            }
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("pactl and pw-cli", result.ErrorMessage);
        Assert.Contains("pw-cli socket error", result.ErrorMessage);
    }

    /* Verifies EnsureCreated omits literal shell single-quote wrappers from pactl and pw-cli arguments */
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureCreated_CommandArguments_DoNotContainLiteralShellSingleQuotes(bool pactlNullSinkSucceeds)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) =>
            {
                string joined = string.Join(' ', args);
                if (file == "pactl" && joined == "list sinks short")
                    return Result<string>.Success("");
                if (file == "wpctl")
                    return Result<string>.Success("");
                if (file == "pactl" && joined.StartsWith("load-module", StringComparison.Ordinal))
                    return pactlNullSinkSucceeds
                        ? Result<string>.Success("1")
                        : Result<string>.Failure("pactl load failed");
                if (file == "pw-cli")
                    return Result<string>.Success("id 10");
                return Result<string>.Failure("unexpected");
            }
        };

        // Act
        var result = LinuxVirtualMicService.EnsureCreated(runner);

        // Assert
        Assert.True(result.IsSuccess);
        var creationCalls = runner.CommandCalls
            .Where(c => c.Arguments.FirstOrDefault() == "load-module" || c.FileName == "pw-cli")
            .ToList();
        Assert.NotEmpty(creationCalls);
        Assert.All(creationCalls, call => Assert.DoesNotContain("'", string.Join(' ', call.Arguments)));
    }

    /* Verifies GetAvailableDevices returns Default, Virtual Mic, and deduplicated native sinks */
    [Fact]
    public void GetAvailableDevices_IncludesDefaultVirtualMicAndDeduplicatedNativeSinks()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) =>
            {
                string joined = string.Join(' ', args);
                if (file == "pactl" && joined == "list sinks short")
                    return Result<string>.Success($"10\t{LinuxVirtualMicService.SinkName}\tPipeWire");
                if (file == "pactl" && joined == "list sinks")
                    return Result<string>.Success($"""
                        Sink #10
                            Name: {LinuxVirtualMicService.SinkName}
                            Description: Duplicate Virtual Sink
                        Sink #11
                            Name: alsa_output.speakers
                            Description: Desk Speakers
                        """);
                return Result<string>.Failure("unexpected");
            }
        };
        var streamer = new LinuxAudioStreamer(runner);

        // Act
        var result = streamer.GetAvailableDevices();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(3, result.Value.Count);
        Assert.Equal("-1", result.Value[0].DeviceId);
        Assert.Equal("Default system device", result.Value[0].DeviceName);
        Assert.Equal(LinuxVirtualMicService.SinkName, result.Value[1].DeviceId);
        Assert.Equal("Moon-TTS Virtual Microphone", result.Value[1].DeviceName);
        Assert.Equal("alsa_output.speakers", result.Value[2].DeviceId);
        Assert.Equal("Desk Speakers", result.Value[2].DeviceName);
    }

    /* Verifies GetAvailableDevices omits the virtual mic when creation fails and still returns default and native sinks */
    [Fact]
    public void GetAvailableDevices_WhenVirtualMicCreationFails_OmitsVirtualMicAndReturnsDefaultAndNativeSinks()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (file, args, _) =>
            {
                if (file == "pactl" && string.Join(' ', args) == "list sinks")
                    return Result<string>.Success("Sink #5\nName: sink.usb\nDescription: USB DAC");
                return Result<string>.Failure("virtual mic unsupported");
            }
        };
        var streamer = new LinuxAudioStreamer(runner);

        // Act
        var result = streamer.GetAvailableDevices();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(2, result.Value.Count);
        Assert.Equal("-1", result.Value[0].DeviceId);
        Assert.Equal("sink.usb", result.Value[1].DeviceId);
        Assert.Equal("USB DAC", result.Value[1].DeviceName);
    }

    /* Verifies GetAvailableDevices catches unexpected command runner exceptions and returns a descriptive failure */
    [Fact]
    public void GetAvailableDevices_WhenCommandRunnerThrows_ReturnsFailureWithExceptionDetails()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            RunCommandHandler = (_, _, _) => throw new InvalidOperationException("runner crashed")
        };
        var streamer = new LinuxAudioStreamer(runner);

        // Act
        var result = streamer.GetAvailableDevices();

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Failed to retrieve audio devices:", result.ErrorMessage);
        Assert.Contains("runner crashed", result.ErrorMessage);
        Assert.IsType<InvalidOperationException>(result.Exception);
    }

    /* Verifies null, empty, whitespace, and "-1" sink IDs omit target flags for paplay and pw-play */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-1")]
    public void OpenSinkSession_NormalizesDefaultSinkIds_OmitsTargetFlag(string? targetSinkId)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("paplay unavailable")
                : Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };
        var streamer = new LinuxAudioStreamer(runner);

        // Act
        var result = streamer.OpenSinkSession(targetSinkId, new AudioFormat(24000, 1, 16));

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        Assert.DoesNotContain("-d", runner.StreamingCalls[0].Arguments);
        Assert.Equal("pw-play", runner.StreamingCalls[1].FileName);
        Assert.DoesNotContain("--target", runner.StreamingCalls[1].Arguments);
    }

    /* Verifies explicit sink IDs pass -d to paplay and --target to pw-play as discrete ArgumentList entries */
    [Fact]
    public void OpenSinkSession_WithExplicitSinkId_PassesTargetFlag()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("paplay failed")
                : Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };
        var streamer = new LinuxAudioStreamer(runner);

        // Act
        var result = streamer.OpenSinkSession("my.custom.sink", new AudioFormat(24000, 2, 16));

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Contains("-d", runner.StreamingCalls[0].Arguments);
        Assert.Contains("my.custom.sink", runner.StreamingCalls[0].Arguments);
        Assert.Contains("--target", runner.StreamingCalls[1].Arguments);
        Assert.Contains("my.custom.sink", runner.StreamingCalls[1].Arguments);
    }

    /* Verifies numeric WirePlumber sink IDs prefer pw-play first and fall back to paplay */
    [Fact]
    public void StartSinkSession_WithNumericWirePlumberSinkId_PrefersPwPlayAndFallsBackToPaplay()
    {
        // Arrange
        var paplaySession = new StubAudioSinkSession();
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "pw-play"
                ? Result<IAudioSinkSession>.Failure("pw-play unavailable")
                : Result<IAudioSinkSession>.Success(paplaySession)
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession("46", new AudioFormat(24000, 1, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(paplaySession, result.Value);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("pw-play", runner.StreamingCalls[0].FileName);
        Assert.Contains("46", runner.StreamingCalls[0].Arguments);
        Assert.Equal("paplay", runner.StreamingCalls[1].FileName);
        Assert.Contains("46", runner.StreamingCalls[1].Arguments);
    }

    /* Verifies AudioFormat.BitDepth maps to expected paplay and pw-play sample format flags */
    [Theory]
    [InlineData(8, "u8", "u8")]
    [InlineData(16, "s16le", "s16")]
    [InlineData(24, "s24le", "s24")]
    [InlineData(32, "s32le", "s32")]
    [InlineData(0, "s16le", "s16")]
    public void StartSinkSession_MapsBitDepthToExpectedFormatIdentifiers(
        short bitDepth,
        string expectedPaplayFormat,
        string expectedPwFormat)
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("force fallback")
                : Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession(null, new AudioFormat(16000, 1, bitDepth), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Contains($"--format={expectedPaplayFormat}", runner.StreamingCalls[0].Arguments);
        Assert.Contains("--format", runner.StreamingCalls[1].Arguments);
        Assert.Contains(expectedPwFormat, runner.StreamingCalls[1].Arguments);
    }

    /* Verifies StartSinkSession clamps sample rates below 8000 Hz and channel counts below 1 to safe minimums */
    [Fact]
    public void StartSinkSession_WhenSampleRateAndChannelsBelowMinimum_ClampsToMinimums()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("force fallback")
                : Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession(null, new AudioFormat(1000, 0, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Contains("--rate=8000", runner.StreamingCalls[0].Arguments);
        Assert.Contains("--channels=1", runner.StreamingCalls[0].Arguments);
        Assert.Contains("8000", runner.StreamingCalls[1].Arguments);
        Assert.Contains("1", runner.StreamingCalls[1].Arguments);
    }

    /* Verifies StartSinkSession falls back to pw-play and returns its session when paplay fails */
    [Fact]
    public void StartSinkSession_WhenPaplayFails_FallsBackToPwPlay()
    {
        // Arrange
        var pwSession = new StubAudioSinkSession();
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("paplay not found")
                : Result<IAudioSinkSession>.Success(pwSession)
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession("target.sink", new AudioFormat(44100, 2, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(pwSession, result.Value);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        Assert.Equal("pw-play", runner.StreamingCalls[1].FileName);
    }

    /* Verifies StartSinkSession falls back to pw-play when paplay succeeds with a null session value */
    [Fact]
    public void StartSinkSession_WhenPaplayReturnsNullSession_FallsBackToPwPlay()
    {
        // Arrange
        var pwSession = new StubAudioSinkSession();
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Success(null!)
                : Result<IAudioSinkSession>.Success(pwSession)
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession("target.sink", new AudioFormat(24000, 1, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(pwSession, result.Value);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        Assert.Equal("pw-play", runner.StreamingCalls[1].FileName);
    }

    /* Verifies StartSinkSession returns failure when pw-play succeeds with a null session value */
    [Fact]
    public void StartSinkSession_WhenPwPlayReturnsNullSession_ReturnsFailure()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("paplay unavailable")
                : Result<IAudioSinkSession>.Success(null!)
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession(null, new AudioFormat(24000, 1, 16), runner);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Failed to start audio playback", result.ErrorMessage);
        Assert.Contains("paplay: paplay unavailable", result.ErrorMessage);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        Assert.Equal("pw-play", runner.StreamingCalls[1].FileName);
    }

    /* Verifies StartSinkSession returns a combined failure message when both paplay and pw-play fail */
    [Fact]
    public void StartSinkSession_WhenBothPaplayAndPwPlayFail_ReturnsCombinedErrorMessage()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) =>
                Result<IAudioSinkSession>.Failure($"{file} exploded")
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession(null, new AudioFormat(16000, 1, 16), runner);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("paplay: paplay exploded", result.ErrorMessage);
        Assert.Contains("pw-play: pw-play exploded", result.ErrorMessage);
    }

    /* Verifies StartSinkSession passes targetSink containing double quotes literally via ArgumentList */
    [Fact]
    public void StartSinkSession_WhenTargetSinkContainsDoubleQuotes_PassesLiteralArgumentUnescaped()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession("bad\"sink", new AudioFormat(16000, 1, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Single(runner.StreamingCalls);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        int flagIdx = runner.StreamingCalls[0].Arguments.ToList().IndexOf("-d");
        Assert.True(flagIdx >= 0);
        Assert.Equal("bad\"sink", runner.StreamingCalls[0].Arguments[flagIdx + 1]);
    }

    /* Verifies StartSinkSession passes targetSink containing backslashes literally via ArgumentList */
    [Fact]
    public void StartSinkSession_WhenTargetSinkContainsBackslash_PassesLiteralArgumentUnescaped()
    {
        // Arrange
        var runner = new FakeLinuxCommandRunner
        {
            StartStreamingSessionHandler = (file, _) => file == "paplay"
                ? Result<IAudioSinkSession>.Failure("force fallback")
                : Result<IAudioSinkSession>.Success(new StubAudioSinkSession())
        };

        // Act
        var result = LinuxAudioStreamer.StartSinkSession("bad\\sink", new AudioFormat(16000, 1, 16), runner);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, runner.StreamingCalls.Count);
        Assert.Equal("paplay", runner.StreamingCalls[0].FileName);
        int paplayFlag = runner.StreamingCalls[0].Arguments.ToList().IndexOf("-d");
        Assert.Equal("bad\\sink", runner.StreamingCalls[0].Arguments[paplayFlag + 1]);
        Assert.Equal("pw-play", runner.StreamingCalls[1].FileName);
        int pwFlag = runner.StreamingCalls[1].Arguments.ToList().IndexOf("--target");
        Assert.Equal("bad\\sink", runner.StreamingCalls[1].Arguments[pwFlag + 1]);
    }

    /* Fake ILinuxCommandRunner capturing all CLI and streaming invocations */
    private sealed class FakeLinuxCommandRunner : ILinuxCommandRunner
    {
        /* Records every synchronous CLI command invocation in call order */
        public List<(string FileName, IReadOnlyList<string> Arguments)> CommandCalls { get; } = new();

        /* Records every streaming subprocess invocation in call order */
        public List<(string FileName, IReadOnlyList<string> Arguments)> StreamingCalls { get; } = new();

        /* Optional handler supplying results for RunCommand */
        public Func<string, IReadOnlyList<string>, int, Result<string>>? RunCommandHandler { get; set; }

        /* Optional handler supplying results for StartStreamingSession */
        public Func<string, IReadOnlyList<string>, Result<IAudioSinkSession>>? StartStreamingSessionHandler { get; set; }

        /* Returns captured command calls with space-joined argument text for concise equality checks */
        public IEnumerable<(string FileName, string Arguments)> JoinedCommandCalls() =>
            CommandCalls.Select(c => (c.FileName, string.Join(' ', c.Arguments)));

        /* Records the command call and returns the configured result */
        public Result<string> RunCommand(string fileName, IReadOnlyList<string> arguments, int timeoutMs = 1000)
        {
            CommandCalls.Add((fileName, arguments));
            if (RunCommandHandler != null)
                return RunCommandHandler(fileName, arguments, timeoutMs);

            return Result<string>.Failure("unconfigured command");
        }

        /* Records the streaming call and returns the configured session result */
        public Result<IAudioSinkSession> StartStreamingSession(string fileName, IReadOnlyList<string> arguments)
        {
            StreamingCalls.Add((fileName, arguments));
            if (StartStreamingSessionHandler != null)
                return StartStreamingSessionHandler(fileName, arguments);

            return Result<IAudioSinkSession>.Success(new StubAudioSinkSession());
        }
    }

    /* Minimal IAudioSinkSession stub for LinuxAudioStreamer unit tests */
    private sealed class StubAudioSinkSession : IAudioSinkSession
    {
        /* Always reports active until disposed */
        public bool IsActive { get; private set; } = true;

        /* Succeeds immediately without storing bytes */
        public Task<Result> WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());

        /* Completes immediately with success */
        public Task<Result> CompleteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());

        /* Returns success for pause */
        public Result Pause() => Result.Success();

        /* Returns success for resume */
        public Result Resume() => Result.Success();

        /* Marks the stub session inactive */
        public void Dispose() => IsActive = false;
    }
}
