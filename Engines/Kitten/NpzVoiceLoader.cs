using System.Buffers.Binary;
using System.IO.Compression;

namespace MoonTTS.Engine.Kitten;

/* File Structure:
        - Load(string npzFilePath) : Dictionary<string, float[]>
        - GetStyleVectorMemory(Dictionary<string, float[]> voices, string voiceKey, int tokenCount) : ReadOnlyMemory<float>
        - GetStyleVector(Dictionary<string, float[]> voices, string voiceKey, int tokenCount) : float[]
*/

/* Reads NumPy .npz voice embedding archives into in-memory float arrays */
public static class NpzVoiceLoader
{
    private const int EmbeddingDim = 256;
    private static readonly float[] s_zeroEmbedding = new float[EmbeddingDim];

    /* Parses all (N, 256) .npy float matrices inside the .npz archive */
    public static Dictionary<string, float[]> Load(string npzFilePath)
    {
        var result = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(npzFilePath))
            throw new FileNotFoundException($"Voices NPZ file not found at '{npzFilePath}'.");

        using var zip = ZipFile.OpenRead(npzFilePath);
        foreach (var entry in zip.Entries)
        {
            if (!entry.Name.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
                continue;

            string key = Path.GetFileNameWithoutExtension(entry.Name);
            using var stream = entry.Open();

            byte[] buffer = new byte[entry.Length];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0) break;
                totalRead += read;
            }

            if (buffer.Length < 10
                || buffer[0] != 0x93
                || buffer[1] != (byte)'N'
                || buffer[2] != (byte)'U'
                || buffer[3] != (byte)'M'
                || buffer[4] != (byte)'P'
                || buffer[5] != (byte)'Y')
                continue;

            byte major = buffer[6];
            long dataOffset;
            if (major == 1)
            {
                ushort headerLen = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(8, 2));
                dataOffset = 10L + headerLen;
            }
            else if (major >= 2)
            {
                if (buffer.Length < 12)
                    continue;

                uint headerLen = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(8, 4));
                dataOffset = 12L + headerLen;
            }
            else
            {
                continue;
            }

            if (dataOffset < 0 || dataOffset > buffer.Length)
                continue;

            int offset = (int)dataOffset;
            int floatCount = (buffer.Length - offset) / sizeof(float);
            float[] floats = new float[floatCount];
            Buffer.BlockCopy(buffer, offset, floats, 0, floatCount * sizeof(float));

            result[key] = floats;
        }

        return result;
    }

    /* Returns a zero-copy 256-float style vector slice at Clamp(tokenCount - 1, 0, packRows - 1) matching KittenTTS 2.0 */
    public static ReadOnlyMemory<float> GetStyleVectorMemory(Dictionary<string, float[]> voices, string voiceKey, int tokenCount)
    {
        if (!voices.TryGetValue(voiceKey, out float[]? matrix) || matrix == null || matrix.Length < EmbeddingDim)
        {
            matrix = voices.Values.FirstOrDefault();
            if (matrix == null || matrix.Length < EmbeddingDim)
                return s_zeroEmbedding;
        }

        int maxIndex = (matrix.Length / EmbeddingDim) - 1;
        int rowIndex = tokenCount <= 1 ? 0 : Math.Min(tokenCount - 1, maxIndex);
        return matrix.AsMemory(rowIndex * EmbeddingDim, EmbeddingDim);
    }

    /* Slices a 256-dimensional style vector copy at Clamp(tokenCount - 1, 0, packRows - 1) matching KittenTTS 2.0 */
    public static float[] GetStyleVector(Dictionary<string, float[]> voices, string voiceKey, int tokenCount) =>
        GetStyleVectorMemory(voices, voiceKey, tokenCount).ToArray();
}
