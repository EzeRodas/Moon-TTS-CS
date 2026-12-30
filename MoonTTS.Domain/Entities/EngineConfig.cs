namespace MoonTTS.Domain.Entities;

/* File Structure:
        - EngineConfig (Class)
            - Clone() : EngineConfig
*/

/* Per-model user preferences, persisted for each model id */
public class EngineConfig
{
    public string VoiceId { get; set; } = string.Empty;
    public float Speed { get; set; } = 1.0f;

    /* Creates a copy of this configuration so callers cannot mutate shared repository cache entries */
    public EngineConfig Clone() => new()
    {
        VoiceId = VoiceId,
        Speed = Speed
    };
}
