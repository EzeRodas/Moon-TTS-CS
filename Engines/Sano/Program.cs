using MoonTTS.Engine.Protocol;
using MoonTTS.Engine.Sano;

/* Entry point of the sanoTTS Nano engine worker */
return await EngineWorkerRunner.RunAsync(output => new SanoWorker(output));
