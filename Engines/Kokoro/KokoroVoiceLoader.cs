using System.Buffers.Binary;
using System.IO.Compression;

namespace MoonTTS.Engine.Kokoro;

/* File Structure:
        - LoadArchive(string archivePath) : Dictionary<string, float[]>
        - LoadNpyFile(string npyPath) : float[]?
        - ParseNpyFloat32(ReadOnlySpan<byte> buffer) : float[]?
        - LoadFromDirectoryAndManifest(string modelDirectory, IReadOnlyList<string> manifestFiles) : Dictionary<string, float[]>
        - GetStyleVectorMemory(IReadOnlyDictionary<string, float[]> voices, string voiceId, int phonemeTokenCount) : ReadOnlyMemory<float>
*/

/* Zero-dependency loader for Kokoro NumPy (.npy) and ZIP archive (.bin/.npz) speaker style embeddings */
public static class KokoroVoiceLoader
{
    public const int EmbeddingDim = 256;
    private static readonly float[] s_zeroEmbedding = new float[EmbeddingDim];

    /* Parses all float32 .npy matrices inside a Kokoro .bin or .npz ZIP archive */
    public static Dictionary<string, float[]> LoadArchive(string archivePath)
    {
        var result = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(archivePath))
            throw new FileNotFoundException($"Voices archive not found at '{archivePath}'.", archivePath);

        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            if (!entry.Name.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
                continue;

            if (entry.Length <= 0 || entry.Length > int.MaxValue)
                continue;

            using var stream = entry.Open();
            byte[] buffer = new byte[(int)entry.Length];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                    break;
                totalRead += read;
            }

            if (totalRead != buffer.Length)
                continue;

            float[]? matrix = ParseNpyFloat32(buffer);
            if (matrix == null || matrix.Length < EmbeddingDim)
                continue;

            string key = Path.GetFileNameWithoutExtension(entry.Name);
            result[key] = matrix;
        }

        return result;
    }

    /* Loads a single standalone .npy float32 voice embedding file, returning null when invalid */
    public static float[]? LoadNpyFile(string npyPath)
    {
        if (!File.Exists(npyPath))
            return null;

        byte[] buffer = File.ReadAllBytes(npyPath);
        return ParseNpyFloat32(buffer);
    }

    /* Parses a NumPy v1 or v2 .npy buffer containing contiguous float32 data into a flat float array */
    public static float[]? ParseNpyFloat32(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 10
            || buffer[0] != 0x93
            || buffer[1] != (byte)'N'
            || buffer[2] != (byte)'U'
            || buffer[3] != (byte)'M'
            || buffer[4] != (byte)'P'
            || buffer[5] != (byte)'Y')
        {
            return null;
        }

        byte major = buffer[6];
        long dataOffset;
        if (major == 1)
        {
            ushort headerLen = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(8, 2));
            dataOffset = 10L + headerLen;
        }
        else if (major >= 2)
        {
            if (buffer.Length < 12)
                return null;

            uint headerLen = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(8, 4));
            dataOffset = 12L + headerLen;
        }
        else
        {
            return null;
        }

        if (dataOffset < 0 || dataOffset > buffer.Length)
            return null;

        ReadOnlySpan<byte> payload = buffer.Slice((int)dataOffset);
        int floatCount = payload.Length / sizeof(float);
        if (floatCount <= 0)
            return null;

        float[] floats = new float[floatCount];
        for (int i = 0; i < floatCount; i++)
        {
            floats[i] = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(i * sizeof(float), sizeof(float)));
        }

        return floats;
    }

    /* Loads voice style matrices from manifest archives (.bin/.npz), manifest .npy entries, or local voices/ folders */
    public static Dictionary<string, float[]> LoadFromDirectoryAndManifest(
        string modelDirectory,
        IReadOnlyList<string> manifestFiles)
    {
        var result = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in manifestFiles)
        {
            if (string.IsNullOrWhiteSpace(file))
                continue;

            string fullPath = Path.Combine(modelDirectory, file);
            if (!File.Exists(fullPath))
                continue;

            if (file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".npz", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var kv in LoadArchive(fullPath))
                    result[kv.Key] = kv.Value;
            }
            else if (file.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
            {
                float[]? matrix = LoadNpyFile(fullPath);
                if (matrix != null && matrix.Length >= EmbeddingDim)
                    result[Path.GetFileNameWithoutExtension(file)] = matrix;
            }
        }

        if (result.Count > 0)
            return result;

        /* Fallback to standalone .npy files placed beside the model or under the worker's voices directory */
        string[] candidateDirs =
        [
            modelDirectory,
            Path.Combine(modelDirectory, "voices"),
            Path.Combine(AppContext.BaseDirectory, "voices")
        ];

        foreach (string dir in candidateDirs)
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (string npy in Directory.EnumerateFiles(dir, "*.npy", SearchOption.AllDirectories))
            {
                string key = Path.GetFileNameWithoutExtension(npy);
                if (result.ContainsKey(key))
                    continue;

                float[]? matrix = LoadNpyFile(npy);
                if (matrix != null && matrix.Length >= EmbeddingDim)
                    result[key] = matrix;
            }

            if (result.Count > 0)
                break;
        }

        return result;
    }

    /* Returns a zero-copy 256-float style slice at Clamp(phonemeTokenCount - 1, 0, packRows - 1) */
    public static ReadOnlyMemory<float> GetStyleVectorMemory(
        IReadOnlyDictionary<string, float[]> voices,
        string voiceId,
        int phonemeTokenCount)
    {
        if (!voices.TryGetValue(voiceId, out float[]? matrix) || matrix == null || matrix.Length < EmbeddingDim)
            return s_zeroEmbedding;

        int maxIndex = (matrix.Length / EmbeddingDim) - 1;
        int rowIndex = phonemeTokenCount <= 1 ? 0 : Math.Min(phonemeTokenCount - 1, maxIndex);
        return matrix.AsMemory(rowIndex * EmbeddingDim, EmbeddingDim);
    }
}
