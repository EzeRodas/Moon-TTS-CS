using System.CommandLine;
using System.IO.Pipes;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Infrastructure.Daemon;
using MoonTTS.Infrastructure.Daemon.DTOs;

namespace MoonTTS.CLI.Commands;

/* File Structure:
        - Build(IServiceProvider services) : Command
        - ResolveInputTextAsync(string? argumentText, CancellationToken cancellationToken) : Task<string>
        - ExecuteAsync(...) : Task<int>
        - ListenForControlCommandsAsync(...) : Task
*/

/* Synthesizes text from arguments or redirected stdin with default or custom parameters */
public static class PlayCommand
{
    /* Constructs the 'play' CLI command and binds playback options */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("play", "Synthesizes and plays the provided text.");

        /* Options */
        var textArg = new Argument<string?>("text")
        {
            Description = "Text to be synthesized (omit or pass '-' to read from stdin).",
            Arity = ArgumentArity.ZeroOrOne
        };
        var volOption = new Option<int?>("-v", "--volume") { Description = "Sets the volume level from 0 to 100." };
        var primaryVolOption = new Option<int?>("-p", "--primary-volume")
            { Description = "Sets the volume level for the main output" };
        var monitorVolOption = new Option<int?>("-m", "--monitor-volume")
            { Description = "Sets the volume level for the monitor output" };
        var speedOption = new Option<float?>("-s", "--speed")
            { Description = "Sets the audio speed from 0.0 to 2.0 if supported." };
        var outputOption = new Option<string?>("-o", "--output")
            { Description = "Optional file path to save generated .wav file." };
        
        command.Add(textArg);
        command.Add(volOption);
        command.Add(primaryVolOption);
        command.Add(monitorVolOption);
        command.Add(speedOption);
        command.Add(outputOption);
        
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            string? rawArg = parseResult.GetValue(textArg);
            string text = await ResolveInputTextAsync(rawArg, cancellationToken);
            if (string.IsNullOrWhiteSpace(text))
            {
                Terminal.Error("Error: No text provided. Pass text as an argument or pipe it via stdin.");
                return 1;
            }

            int? volume = parseResult.GetValue(volOption);
            int? primaryVol = parseResult.GetValue(primaryVolOption) ?? volume;
            int? monitorVol = parseResult.GetValue(monitorVolOption) ?? volume;
            float? speed = parseResult.GetValue(speedOption);
            string? output = parseResult.GetValue(outputOption);

            var pipeline = services.GetRequiredService<ISpeechPipeline>();
            var daemonClient = services.GetRequiredService<DaemonClient>();
            var audioPlayer = services.GetRequiredService<IAudioPlayer>();
            var settingsManager = services.GetRequiredService<SettingsManager>();
            
            return await ExecuteAsync(
                text, 
                primaryVol, 
                monitorVol, 
                speed, 
                output, 
                pipeline, 
                daemonClient, 
                audioPlayer, 
                settingsManager, 
                cancellationToken);
        });

        return command;
    }

    /* Reads text from the positional argument, or from stdin when '-' is passed or input is redirected */
    private static async Task<string> ResolveInputTextAsync(string? argumentText, CancellationToken cancellationToken)
    {
        bool explicitStdin = string.Equals(argumentText, "-", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(argumentText) && !explicitStdin)
            return argumentText;

        if (!explicitStdin && !Console.IsInputRedirected)
            return string.Empty;

        string piped = await Console.In.ReadToEndAsync(cancellationToken);
        return piped.Trim();
    }

    /* Executes synthesis via the background daemon when active, or in-process otherwise, exposing pause/stop IPC control */
    private static async Task<int> ExecuteAsync(
        string text,
        int? primaryVol,
        int? monitorVol,
        float? speed,
        string? output,
        ISpeechPipeline pipeline,
        DaemonClient daemonClient,
        IAudioPlayer audioPlayer,
        SettingsManager settingsManager,
        CancellationToken cancellationToken)
    {
        Terminal.Info($"Synthesizing: {text}");

        using var playbackCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var controlStopCts = new CancellationTokenSource();
        bool usingPipeline = false;

        Task controlListenerTask = ListenForControlCommandsAsync(
            () => usingPipeline,
            pipeline,
            audioPlayer,
            playbackCts,
            controlStopCts.Token);

        try
        {
            var config = settingsManager.CurrentAppConfig;
            bool hasEnabledOutput = config.EnablePrimaryPlayback || config.EnableMonitorPlayback;

            /* Checks if daemon active */
            if (await daemonClient.IsRunningAsync(150))
            {
                var daemonResult = await daemonClient.StreamSpeechAsync(text, speed, playbackCts.Token);
                if (daemonResult.IsSuccess)
                {
                    /* If active routes synthesis through it */
                    var (format, chunks) = daemonResult.Value;
                    bool needExport = !string.IsNullOrWhiteSpace(output);
                    using var pcmAccumulator = needExport ? new MemoryStream() : null;
                    long totalPcmBytes = 0;

                    if (hasEnabledOutput)
                    {
                        string? primaryId = config.EnablePrimaryPlayback ? config.PrimaryAudioDeviceId : null;
                        string? monitorId = config.EnableMonitorPlayback ? config.MonitorAudioDeviceId : null;

                        audioPlayer.SetOutputDevices(primaryId, monitorId);
                        audioPlayer.SetVolume(
                            primaryVol ?? config.PrimaryVolume,
                            monitorVol ?? config.MonitorVolume);

                        async IAsyncEnumerable<ReadOnlyMemory<byte>> CaptureAndStream()
                        {
                            await foreach (var chunk in chunks.WithCancellation(playbackCts.Token))
                            {
                                totalPcmBytes += chunk.Length;
                                pcmAccumulator?.Write(chunk.Span);
                                yield return chunk;
                            }
                        }

                        var playResult = await audioPlayer.StreamPcmAsync(CaptureAndStream(), format, playbackCts.Token);
                        if (playResult.IsFailure)
                        {
                            Terminal.Error($"Error: {playResult.ErrorMessage ?? "Daemon playback failed."}");
                            return 1;
                        }
                    }
                    else
                    {
                        /* Still drain synthesized PCM when both audio outputs are disabled so -o export succeeds */
                        await foreach (var chunk in chunks.WithCancellation(playbackCts.Token))
                        {
                            totalPcmBytes += chunk.Length;
                            pcmAccumulator?.Write(chunk.Span);
                        }
                    }

                    /* Writes to file atomically if specified */
                    if (needExport && pcmAccumulator != null && pcmAccumulator.Length > 0)
                    {
                        byte[] wav = WavWriter.CreateWav(pcmAccumulator.ToArray(), format);
                        await AtomicFileWriter.WriteAtomicAsync(output!, wav, playbackCts.Token);
                    }

                    var duration = format.GetDuration((int)totalPcmBytes);
                    Terminal.Success($"Speech synthesized via daemon successfully ({duration.TotalSeconds:F1}s)");
                    return 0;
                }
            }

            /* Fallback for when the daemon is disabled */
            usingPipeline = true;
            var options = new SpeechOptions
            {
                EnablePlayback = hasEnabledOutput,
                Speed = speed,
                PrimaryVolume = primaryVol,
                MonitorVolume = monitorVol,
                ExportPath = output
            };

            var result = await pipeline.SpeakAsync(text, options, playbackCts.Token);
            if (result.IsFailure)
            {
                Terminal.Error($"Error: {result.ErrorMessage ?? result.Exception?.Message ?? "Playback failed."}");
                return 1;
            }

            Terminal.Success($"Speech synthesized successfully ({result.Value?.AudioDuration.TotalSeconds ?? 0:F1}s)");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Terminal.Warning("Playback stopped.");
            return 0;
        }
        finally
        {
            controlStopCts.Cancel();
            try { await controlListenerTask; } catch { /* Shutdown race ignored */ }
        }
    }

    /* Listens on the user-scoped playback control pipe so concurrent 'pause' and 'stop' commands control active audio */
    private static async Task ListenForControlCommandsAsync(
        Func<bool> isUsingPipeline,
        ISpeechPipeline pipeline,
        IAudioPlayer audioPlayer,
        CancellationTokenSource playbackCts,
        CancellationToken listenerStopToken)
    {
        bool isPaused = false;
        int backoffMs = 50;

        while (!listenerStopToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    DaemonIpcProtocol.PlaybackControlPipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(listenerStopToken);
                backoffMs = 50;
                using var reader = new StreamReader(server);
                string? command = await reader.ReadLineAsync(listenerStopToken);

                if (string.Equals(command, "pause", StringComparison.OrdinalIgnoreCase))
                {
                    if (isUsingPipeline())
                    {
                        if (!pipeline.IsPaused) pipeline.Pause();
                        else pipeline.Resume();
                    }
                    else
                    {
                        isPaused = !isPaused;
                        if (isPaused) audioPlayer.Pause();
                        else audioPlayer.Resume();
                    }
                }
                else if (string.Equals(command, "stop", StringComparison.OrdinalIgnoreCase))
                {
                    if (isUsingPipeline())
                        pipeline.Stop();
                    else
                        audioPlayer.Stop();

                    playbackCts.Cancel();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLogger.Warning("PlayCommand", $"Playback control pipe error (retrying in {backoffMs}ms): {ex.Message}");
                try
                {
                    await Task.Delay(backoffMs, listenerStopToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                backoffMs = Math.Min(backoffMs * 2, 1000);
            }
        }
    }
}
