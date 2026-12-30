using Microsoft.Extensions.DependencyInjection;
using MoonTTS.Core.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.Persistence;
using MoonTTS.Infrastructure.Tts;

namespace MoonTTS.Infrastructure;

/* File Structure:
        - ServiceCollectionExtensions (Class)
            - AddMoonTtsCoreServices(this IServiceCollection services) : IServiceCollection
*/

/* Shared DI registration for Domain, Core, and Infrastructure services used by both CLI and Avalonia hosts */
public static class ServiceCollectionExtensions
{
    /* Registers configuration persistence, managers, HTTP client, audio player, engine catalog, and speech pipeline */
    public static IServiceCollection AddMoonTtsCoreServices(this IServiceCollection services)
    {
        services.AddSingleton<IPathProvider, PlatformPathProvider>();
        services.AddSingleton<IConfigurationRepository, JsonConfigurationRepository>();
        services.AddSingleton<SettingsManager>();
        services.AddSingleton<DictionaryManager>();
        services.AddSingleton<HistoryManager>();
        services.AddSingleton<ProfileManager>();
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        });
        services.AddSingleton<IModelRegistry, EngineCatalog>();
        services.AddSingleton<EngineVoiceStore>();
        services.AddSingleton<IModelDownloader, HttpModelDownloader>();
        services.AddSingleton<DownloadManager>();
        services.AddSingleton<IAudioPlayer>(_ => AudioPlayerManager.Create());
        services.AddSingleton<ITtsEngineFactory, TtsEngineFactory>();
        services.AddSingleton<ITtsEngineProvider, TtsEngineProvider>();
        services.AddSingleton<TtsEngineProvider>(sp => (TtsEngineProvider)sp.GetRequiredService<ITtsEngineProvider>());
        services.AddSingleton<ISpeechPipeline, SpeechPipeline>();
        services.AddSingleton<HotkeyManager>();
        return services;
    }
}
