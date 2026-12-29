using System.Numerics;
using System.Runtime.InteropServices;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - ScaleVolumeInPlace(Span<byte> pcmBytes, float volume, short bitDepth = 16) : void
        - ScalePcm8InPlace(Span<byte> pcmBytes, float clampedVol) : void
        - ScalePcm16InPlace(Span<byte> pcmBytes, float clampedVol) : void
        - ScalePcm24InPlace(Span<byte> pcmBytes, float clampedVol) : void
        - ScalePcm32InPlace(Span<byte> pcmBytes, float clampedVol) : void
*/

/* Audio digital signal processing routines operating directly on raw PCM memory spans */
public static class SimdAudioProcessor
{
    /* Scales raw PCM samples in-place according to bit depth (8u, 16s SIMD, 24s LE, 32s LE) */
    public static void ScaleVolumeInPlace(Span<byte> pcmBytes, float volume, short bitDepth = 16)
    {
        if (pcmBytes.IsEmpty || Math.Abs(volume - 1.0f) < 0.001f)
            return;

        float clampedVol = Math.Clamp(volume, 0f, 2.0f);

        switch (bitDepth)
        {
            case 8:
                ScalePcm8InPlace(pcmBytes, clampedVol);
                break;
            case 16:
                ScalePcm16InPlace(pcmBytes, clampedVol);
                break;
            case 24:
                ScalePcm24InPlace(pcmBytes, clampedVol);
                break;
            case 32:
                ScalePcm32InPlace(pcmBytes, clampedVol);
                break;
        }
    }

    /* Scales unsigned 8-bit PCM samples centered at 128 in-place */
    private static void ScalePcm8InPlace(Span<byte> pcmBytes, float clampedVol)
    {
        for (int i = 0; i < pcmBytes.Length; i++)
        {
            pcmBytes[i] = (byte)Math.Clamp((int)MathF.Round((pcmBytes[i] - 128) * clampedVol) + 128, 0, 255);
        }
    }

    /* Scales signed 16-bit PCM samples in-place using hardware SIMD vectors when available */
    private static void ScalePcm16InPlace(Span<byte> pcmBytes, float clampedVol)
    {
        Span<short> samples = MemoryMarshal.Cast<byte, short>(pcmBytes);
        int i = 0;

        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<short>.Count)
        {
            int vecSize = Vector<short>.Count;
            int q15Scale = (int)MathF.Round(clampedVol * 32768.0f);
            var scaleVec = new Vector<int>(q15Scale);
            var minShort = new Vector<int>(short.MinValue);
            var maxShort = new Vector<int>(short.MaxValue);

            int limit = samples.Length - vecSize;
            for (; i <= limit; i += vecSize)
            {
                var vec = new Vector<short>(samples.Slice(i, vecSize));
                Vector.Widen(vec, out Vector<int> low, out Vector<int> high);

                low = Vector.Min(Vector.Max(Vector.ShiftRightArithmetic(low * scaleVec, 15), minShort), maxShort);
                high = Vector.Min(Vector.Max(Vector.ShiftRightArithmetic(high * scaleVec, 15), minShort), maxShort);

                Vector<short> narrowed = Vector.Narrow(low, high);
                narrowed.CopyTo(samples.Slice(i, vecSize));
            }
        }

        for (; i < samples.Length; i++)
        {
            samples[i] = (short)Math.Clamp((int)(samples[i] * clampedVol), short.MinValue, short.MaxValue);
        }
    }

    /* Scales signed 24-bit little-endian PCM samples in-place */
    private static void ScalePcm24InPlace(Span<byte> pcmBytes, float clampedVol)
    {
        int sampleCount = pcmBytes.Length / 3;
        for (int i = 0; i < sampleCount; i++)
        {
            int offset = i * 3;
            int sample = pcmBytes[offset] | (pcmBytes[offset + 1] << 8) | (pcmBytes[offset + 2] << 16);
            if ((sample & 0x800000) != 0)
                sample |= unchecked((int)0xFF000000);

            int scaled = Math.Clamp((int)MathF.Round(sample * clampedVol), -8388608, 8388607);
            pcmBytes[offset] = (byte)(scaled & 0xFF);
            pcmBytes[offset + 1] = (byte)((scaled >> 8) & 0xFF);
            pcmBytes[offset + 2] = (byte)((scaled >> 16) & 0xFF);
        }
    }

    /* Scales signed 32-bit little-endian PCM samples in-place */
    private static void ScalePcm32InPlace(Span<byte> pcmBytes, float clampedVol)
    {
        Span<int> samples = MemoryMarshal.Cast<byte, int>(pcmBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            double scaled = Math.Round(samples[i] * (double)clampedVol);
            samples[i] = (int)Math.Clamp(scaled, int.MinValue, int.MaxValue);
        }
    }
}