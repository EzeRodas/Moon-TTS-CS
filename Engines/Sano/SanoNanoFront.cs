using System.Buffers.Binary;

namespace MoonTTS.Engine.Sano;

/* File Structure:
        - SanoResidualBlock (Sealed Class)
        - SanoFrontPlan (Sealed Class)
        - SanoAcousticPlan (Sealed Class)
        - SanoFrontWeights (Sealed Class)
            - VocabSize
            - DurHidden
            - DurDepth
            - DurKernel
            - DurMaxTokens
            - DurMaxDuration
            - AcHidden
            - AcTokenDepth
            - AcDepth
            - AcKernel
            - Mels
            - IsLocal
            - AcousticHaloFrames
            - SanoFrontWeights(byte[] frontBlob, IReadOnlyDictionary<string, int> meta)
            - GetPlan() : SanoFrontPlan
            - PredictDurations(ReadOnlySpan<int> ids, float lengthScale) : int[]
            - BuildAcousticPlan(ReadOnlySpan<int> ids, ReadOnlySpan<int> durations) : SanoAcousticPlan
            - ComputeAcousticFrames(SanoAcousticPlan plan, int lo, int hi) : float[]
            - ReadFrontQ8(string name, int outCh, int inFlat) : (float[] Weight, float[] Bias)
            - ReadFrontF32(string name, int count) : float[]
            - ReadF32Slice(int offset, int count) : float[]
            - NeedMeta(string key) : int
            - BuildPlan() : SanoFrontPlan
            - LoadBlocks(string prefix, int depth, int hidden, int kernel) : SanoResidualBlock[]
            - FoldEmbeddingTable(float[] projWeight, int cols, float[] emb, int hidden, int vocab) : float[]
            - SliceColumns(float[] matrix, int nIn, int from, int count, int rows) : float[]
            - Conv1dSame(float[] x, int cin, int t, float[] w, float[] b, int kernel) : float[]
            - SiluTanh(float[] x) : float[]
            - ResidualStack(float[] x, int c, int t, SanoResidualBlock[] blocks, int kernel) : float[]
            - BuildUnitRamp(int n) : float[]
            - ValidateIds(ReadOnlySpan<int> ids) : void
*/

/* Pre-folded residual Conv1D block weights for the sanoTTS nano front-end */
internal sealed class SanoResidualBlock
{
    public required float[] W0 { get; init; }
    public required float[] B0 { get; init; }
    public required float[] W1 { get; init; }
    public required float[] B1 { get; init; }
}

/* Constant-folded weight tables built once per loaded sanoTTS voice */
internal sealed class SanoFrontPlan
{
    public required float[] DurEmb { get; init; }
    public required float[] DurFeat { get; init; }
    public required float[] DurBias { get; init; }
    public required SanoResidualBlock[] DurBlocks { get; init; }
    public required float[] DurOutW { get; init; }
    public required float DurOutB { get; init; }

    public required float[] TokEmb { get; init; }
    public required float[] TokFeat { get; init; }
    public required float[] TokBias { get; init; }
    public required SanoResidualBlock[] TokBlocks { get; init; }

    public required float[] FrFeat { get; init; }
    public required float[] FrTok { get; init; }
    public required float[] FrBias { get; init; }
    public required SanoResidualBlock[] FrBlocks { get; init; }

    public required float[] OutW { get; init; }
    public required float[] OutB { get; init; }
}

/* Precomputed token-stage features and per-frame alignment plan for streaming mel synthesis */
public sealed class SanoAcousticPlan
{
    public required int TokenCount { get; init; }
    public required int Frames { get; init; }
    public required int[] FrameToken { get; init; }
    public required float[] FrameFeats { get; init; }
    public required float[] TokenF { get; init; }
}

/* Duration + acoustic front-end of sanoTTS nano voices (front_q8.bin + nano_q8_meta.h -> mel-100) */
public sealed class SanoFrontWeights
{
    private readonly byte[] _front;
    private readonly IReadOnlyDictionary<string, int> _meta;
    private readonly int _weightFormat;
    private SanoFrontPlan? _plan;

    public int VocabSize { get; }
    public int DurHidden { get; }
    public int DurDepth { get; }
    public int DurKernel { get; }
    public int DurMaxTokens { get; }
    public int DurMaxDuration { get; }
    public int AcHidden { get; }
    public int AcTokenDepth { get; }
    public int AcDepth { get; }
    public int AcKernel { get; }
    public int Mels { get; }
    public bool IsLocal { get; }

    /* Context frames required on each side for exact windowed acoustic inference */
    public int AcousticHaloFrames => AcDepth * 2 * (AcKernel / 2);

    /* Validates front_q8.bin length against nano_q8_meta.h and stores parsed dimensions */
    public SanoFrontWeights(byte[] frontBlob, IReadOnlyDictionary<string, int> meta)
    {
        ArgumentNullException.ThrowIfNull(frontBlob);
        ArgumentNullException.ThrowIfNull(meta);

        _front = frontBlob;
        _meta = meta;

        int expectedBytes = NeedMeta("NANO_FRONT_BYTES");
        if (frontBlob.Length != expectedBytes)
            throw new InvalidDataException($"sanoTTS front blob is {frontBlob.Length} bytes, header expects {expectedBytes}.");

        VocabSize = NeedMeta("NANO_VOCAB");
        DurHidden = NeedMeta("NANO_DUR_HIDDEN");
        DurDepth = NeedMeta("NANO_DUR_DEPTH");
        DurKernel = NeedMeta("NANO_DUR_KERNEL");
        DurMaxTokens = NeedMeta("NANO_DUR_MAX_TOKENS");
        DurMaxDuration = NeedMeta("NANO_DUR_MAX_DURATION");
        AcHidden = NeedMeta("NANO_AC_HIDDEN");
        AcTokenDepth = NeedMeta("NANO_AC_TOKEN_DEPTH");
        AcDepth = NeedMeta("NANO_AC_DEPTH");
        AcKernel = NeedMeta("NANO_AC_KERNEL");
        Mels = NeedMeta("NANO_MELS");
        IsLocal = meta.TryGetValue("NANO_LOCAL_FEATURES", out int localFlag) && localFlag == 1;
        _weightFormat = meta.TryGetValue("NANO_WEIGHT_FORMAT", out int fmt) ? fmt : 0;
    }

    /* Lazily folds and caches dequantized front-end weights */
    internal SanoFrontPlan GetPlan() => _plan ??= BuildPlan();

    /* Predicts per-phoneme frame durations scaled by lengthScale (inverse of speech speed) */
    public int[] PredictDurations(ReadOnlySpan<int> ids, float lengthScale = 1.0f)
    {
        ValidateIds(ids);

        SanoFrontPlan p = GetPlan();
        int n = ids.Length;
        int hDim = DurHidden;
        int v = VocabSize;
        var x = new float[hDim * n];

        for (int h = 0; h < hDim; h++)
        {
            int embRow = h * v;
            int outRow = h * n;
            for (int t = 0; t < n; t++)
                x[outRow + t] = p.DurEmb[embRow + ids[t]];
        }

        if (IsLocal)
        {
            for (int h = 0; h < hDim; h++)
            {
                float c = p.DurFeat[h * 3 + 2] + p.DurBias[h];
                int row = h * n;
                for (int t = 0; t < n; t++)
                    x[row + t] += c;
            }
        }
        else
        {
            float[] ramp = BuildUnitRamp(n);
            float lh = (float)(Math.Log(1.0 + Math.Max(n, 1)) / Math.Log(1.0 + DurMaxTokens));
            for (int h = 0; h < hDim; h++)
            {
                float f0 = p.DurFeat[h * 3];
                float c = ((p.DurFeat[h * 3 + 1] * lh) + p.DurFeat[h * 3 + 2]) + p.DurBias[h];
                int row = h * n;
                for (int t = 0; t < n; t++)
                    x[row + t] = (x[row + t] + (f0 * ramp[t])) + c;
            }
        }

        float[] y = ResidualStack(x, hDim, n, p.DurBlocks, DurKernel);
        var durations = new int[n];

        for (int t = 0; t < n; t++)
        {
            double s = 0.0;
            for (int h = 0; h < hDim; h++)
                s += p.DurOutW[h] * y[h * n + t];

            float logd = (float)s + p.DurOutB;
            float scaled = MathF.Max(MathF.Exp(logd), 1.0f) * lengthScale;
            int d = (int)MathF.Round(scaled, MidpointRounding.ToEven);
            durations[t] = Math.Clamp(d, 1, DurMaxDuration);
        }

        return durations;
    }

    /* Runs the token-level acoustic stage and constructs per-frame alignment indices and features */
    public SanoAcousticPlan BuildAcousticPlan(ReadOnlySpan<int> ids, ReadOnlySpan<int> durations)
    {
        ValidateIds(ids);
        if (durations.Length != ids.Length)
            throw new ArgumentException("Durations length must match phoneme IDs length.", nameof(durations));

        SanoFrontPlan p = GetPlan();
        int n = ids.Length;
        int hDim = AcHidden;
        int v = VocabSize;

        float maxDur = DurMaxDuration;
        if (!IsLocal)
        {
            maxDur = 1.0f;
            for (int i = 0; i < n; i++)
                maxDur = MathF.Max(maxDur, durations[i]);
        }

        double lmax = Math.Log(1.0 + maxDur);
        var hint = new float[n];
        for (int t = 0; t < n; t++)
            hint[t] = (float)((float)Math.Log(1.0 + (float)durations[t]) / lmax);

        var x = new float[hDim * n];
        float[]? ramp = IsLocal ? null : BuildUnitRamp(n);

        for (int h = 0; h < hDim; h++)
        {
            int embRow = h * v;
            int outRow = h * n;
            float f0 = p.TokFeat[h * 2];
            float f1 = p.TokFeat[h * 2 + 1];
            float bias = p.TokBias[h];

            for (int t = 0; t < n; t++)
            {
                float val = p.TokEmb[embRow + ids[t]];
                if (ramp != null)
                    val += f0 * ramp[t];
                val += f1 * hint[t];
                x[outRow + t] = val + bias;
            }
        }

        float[] tokenX = ResidualStack(x, hDim, n, p.TokBlocks, AcKernel);

        int frames = 0;
        for (int i = 0; i < n; i++)
        {
            if (durations[i] < 0)
                throw new ArgumentOutOfRangeException(nameof(durations), $"Invalid negative duration {durations[i]}.");
            frames += durations[i];
        }

        var frameToken = new int[frames];
        var feats = new float[3 * frames];
        float[]? frRamp = IsLocal ? null : BuildUnitRamp(frames);
        float tokenCount = MathF.Max(n - 1, 1);

        int fIdx = 0;
        for (int t = 0; t < n; t++)
        {
            int d = durations[t];
            float span = d - 1;
            for (int j = 0; j < d; j++, fIdx++)
            {
                frameToken[fIdx] = t;
                if (frRamp != null)
                {
                    feats[fIdx] = frRamp[fIdx];
                    feats[frames + fIdx] = t / tokenCount;
                }
                feats[2 * frames + fIdx] = span > 0.0f ? j / span : 0.0f;
            }
        }

        var tokenF = new float[hDim * n];
        for (int h = 0; h < hDim; h++)
        {
            int wRow = h * hDim;
            float bias = p.FrBias[h];
            for (int t = 0; t < n; t++)
            {
                double s = 0.0;
                for (int k = 0; k < hDim; k++)
                    s += p.FrTok[wRow + k] * tokenX[k * n + t];
                tokenF[h * n + t] = (float)s + bias;
            }
        }

        return new SanoAcousticPlan
        {
            TokenCount = n,
            Frames = frames,
            FrameToken = frameToken,
            FrameFeats = feats,
            TokenF = tokenF
        };
    }

    /* Evaluates the frame-level acoustic network over [lo, hi) and returns channel-major [100, hi - lo] mel features */
    public float[] ComputeAcousticFrames(SanoAcousticPlan plan, int lo, int hi)
    {
        if (lo < 0 || lo > hi || hi > plan.Frames)
            throw new ArgumentOutOfRangeException(nameof(lo), $"Frame range [{lo}, {hi}) is outside [0, {plan.Frames}).");

        SanoFrontPlan p = GetPlan();
        int hDim = AcHidden;
        int n = plan.TokenCount;
        int t = hi - lo;
        int totalFrames = plan.Frames;
        var x = new float[hDim * t];
        float[] ff = plan.FrameFeats;

        for (int h = 0; h < hDim; h++)
        {
            float f0 = p.FrFeat[h * 3];
            float f1 = p.FrFeat[h * 3 + 1];
            float f2 = p.FrFeat[h * 3 + 2];
            int tokRow = h * n;
            int outRow = h * t;

            for (int s = 0; s < t; s++)
            {
                int f = lo + s;
                float proj = (float)((double)f0 * ff[f] + (double)f1 * ff[totalFrames + f] + (double)f2 * ff[2 * totalFrames + f]);
                x[outRow + s] = plan.TokenF[tokRow + plan.FrameToken[f]] + proj;
            }
        }

        float[] y = ResidualStack(x, hDim, t, p.FrBlocks, AcKernel);
        var melOut = new float[Mels * t];
        var acc = new double[t];

        for (int c = 0; c < Mels; c++)
        {
            Array.Clear(acc);
            int wRow = c * hDim;
            for (int h = 0; h < hDim; h++)
            {
                float wv = p.OutW[wRow + h];
                int yRow = h * t;
                for (int s = 0; s < t; s++)
                    acc[s] += wv * y[yRow + s];
            }

            int oRow = c * t;
            float bias = p.OutB[c];
            for (int s = 0; s < t; s++)
                melOut[oRow + s] = (float)acc[s] + bias;
        }

        return melOut;
    }

    /* Dequantizes an int8 or float32 weight matrix and its float32 bias from front_q8.bin */
    private (float[] Weight, float[] Bias) ReadFrontQ8(string name, int outCh, int inFlat)
    {
        int offW = NeedMeta($"NOFF_{name}_W8");
        int offS = NeedMeta($"NOFF_{name}_SCALE");
        int offB = NeedMeta($"NOFF_{name}_BIAS");
        int n16 = NeedMeta($"NANO_{name}_N16");

        var weight = new float[outCh * inFlat];
        if (_weightFormat == 1)
        {
            for (int o = 0; o < outCh; o++)
            {
                for (int i = 0; i < inFlat; i++)
                {
                    int pos = offW + 4 * (o * n16 + i);
                    weight[o * inFlat + i] = BinaryPrimitives.ReadSingleLittleEndian(_front.AsSpan(pos, 4));
                }
            }
        }
        else
        {
            if (offW + outCh * n16 > _front.Length)
                throw new InvalidDataException($"sanoTTS front blob truncated at layer '{name}'.");

            float[] scale = ReadF32Slice(offS, outCh);
            for (int o = 0; o < outCh; o++)
            {
                float sc = scale[o];
                int srcRow = offW + o * n16;
                int dstRow = o * inFlat;
                for (int i = 0; i < inFlat; i++)
                    weight[dstRow + i] = (sbyte)_front[srcRow + i] * sc;
            }
        }

        return (weight, ReadF32Slice(offB, outCh));
    }

    /* Reads a named float32 array from front_q8.bin */
    private float[] ReadFrontF32(string name, int count) => ReadF32Slice(NeedMeta($"NOFF_{name}_F32"), count);

    /* Reads `count` little-endian float32 scalars starting at `offset` */
    private float[] ReadF32Slice(int offset, int count)
    {
        if (offset < 0 || offset + 4 * count > _front.Length)
            throw new InvalidDataException($"sanoTTS float32 region [{offset}, {offset + 4 * count}) exceeds blob length {_front.Length}.");

        var result = new float[count];
        for (int i = 0; i < count; i++)
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(_front.AsSpan(offset + 4 * i, 4));

        return result;
    }

    /* Looks up a required macro constant from nano_q8_meta.h */
    private int NeedMeta(string key)
    {
        if (!_meta.TryGetValue(key, out int value))
            throw new InvalidDataException($"sanoTTS meta header is missing required key '{key}'.");
        return value;
    }

    /* Pre-folds embeddings and residual block scales once per loaded voice */
    private SanoFrontPlan BuildPlan()
    {
        float[] durEmbRaw = ReadFrontF32("DUR_EMB", VocabSize * DurHidden);
        float[] acEmbRaw = ReadFrontF32("AC_EMB", VocabSize * AcHidden);

        (float[] durProjW, float[] durProjB) = ReadFrontQ8("DUR_PROJ", DurHidden, DurHidden + 3);
        (float[] tokProjW, float[] tokProjB) = ReadFrontQ8("AC_TPROJ", AcHidden, AcHidden + 2);
        (float[] frProjW, float[] frProjB) = ReadFrontQ8("AC_FPROJ", AcHidden, AcHidden + 3);
        (float[] durOutW, float[] durOutB) = ReadFrontQ8("DUR_OUT", 1, DurHidden);
        (float[] acOutW, float[] acOutB) = ReadFrontQ8("AC_OUT", Mels, AcHidden);

        return new SanoFrontPlan
        {
            DurEmb = FoldEmbeddingTable(durProjW, DurHidden + 3, durEmbRaw, DurHidden, VocabSize),
            DurFeat = SliceColumns(durProjW, DurHidden + 3, DurHidden, 3, DurHidden),
            DurBias = durProjB,
            DurBlocks = LoadBlocks("DUR_B", DurDepth, DurHidden, DurKernel),
            DurOutW = durOutW,
            DurOutB = durOutB[0],
            TokEmb = FoldEmbeddingTable(tokProjW, AcHidden + 2, acEmbRaw, AcHidden, VocabSize),
            TokFeat = SliceColumns(tokProjW, AcHidden + 2, AcHidden, 2, AcHidden),
            TokBias = tokProjB,
            TokBlocks = LoadBlocks("AC_TB", AcTokenDepth, AcHidden, AcKernel),
            FrTok = SliceColumns(frProjW, AcHidden + 3, 0, AcHidden, AcHidden),
            FrFeat = SliceColumns(frProjW, AcHidden + 3, AcHidden, 3, AcHidden),
            FrBias = frProjB,
            FrBlocks = LoadBlocks("AC_FB", AcDepth, AcHidden, AcKernel),
            OutW = acOutW,
            OutB = acOutB
        };
    }

    /* Loads residual blocks and folds per-block scalar residual multipliers into C1 weights and biases */
    private SanoResidualBlock[] LoadBlocks(string prefix, int depth, int hidden, int kernel)
    {
        var blocks = new SanoResidualBlock[depth];
        int flat = hidden * kernel;

        for (int b = 0; b < depth; b++)
        {
            (float[] w0, float[] b0) = ReadFrontQ8($"{prefix}{b}_C0", hidden, flat);
            (float[] w1Raw, float[] b1Raw) = ReadFrontQ8($"{prefix}{b}_C1", hidden, flat);
            double scale = ReadFrontF32($"{prefix}{b}_SCALE", 1)[0];

            var w1 = new float[w1Raw.Length];
            var b1 = new float[hidden];
            for (int i = 0; i < w1.Length; i++)
                w1[i] = (float)(w1Raw[i] * scale);
            for (int i = 0; i < hidden; i++)
                b1[i] = (float)(b1Raw[i] * scale);

            blocks[b] = new SanoResidualBlock { W0 = w0, B0 = b0, W1 = w1, B1 = b1 };
        }

        return blocks;
    }

    /* Folds projection matrix columns [:H] against the token embedding table [V, H] into [H, V] */
    private static float[] FoldEmbeddingTable(float[] projWeight, int cols, float[] emb, int hidden, int vocab)
    {
        var table = new float[hidden * vocab];
        for (int h = 0; h < hidden; h++)
        {
            int pRow = h * cols;
            int outRow = h * vocab;
            for (int t = 0; t < vocab; t++)
            {
                double s = 0.0;
                int eRow = t * hidden;
                for (int k = 0; k < hidden; k++)
                    s += (double)projWeight[pRow + k] * emb[eRow + k];
                table[outRow + t] = (float)s;
            }
        }

        return table;
    }

    /* Extracts a contiguous column slice [rows, count] from a [rows, nIn] matrix */
    private static float[] SliceColumns(float[] matrix, int nIn, int from, int count, int rows)
    {
        var sliced = new float[rows * count];
        for (int r = 0; r < rows; r++)
        {
            int src = r * nIn + from;
            int dst = r * count;
            for (int j = 0; j < count; j++)
                sliced[dst + j] = matrix[src + j];
        }

        return sliced;
    }

    /* Same-padded 1D convolution over channel-major x [cin, t] with kernel w [cout, cin * k] */
    private static float[] Conv1dSame(float[] x, int cin, int t, float[] w, float[] b, int kernel)
    {
        int cout = b.Length;
        int pad = kernel >> 1;
        var output = new float[cout * t];
        var acc = new double[t];

        for (int co = 0; co < cout; co++)
        {
            Array.Clear(acc);
            for (int ci = 0; ci < cin; ci++)
            {
                int xRow = ci * t;
                int wBase = (co * cin + ci) * kernel;
                for (int k = 0; k < kernel; k++)
                {
                    double wv = w[wBase + k];
                    int shift = k - pad;
                    int s0 = Math.Max(0, -shift);
                    int s1 = Math.Min(t, t - shift);
                    for (int s = s0; s < s1; s++)
                        acc[s] += wv * x[xRow + s + shift];
                }
            }

            int outRow = co * t;
            float bv = b[co];
            for (int s = 0; s < t; s++)
                output[outRow + s] = (float)acc[s] + bv;
        }

        return output;
    }

    /* Evaluates SiLU as x * (1 + tanh(x / 2)) / 2 in float32 matching upstream nano.py */
    private static float[] SiluTanh(float[] x)
    {
        var h = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            float xv = x[i];
            float v = MathF.Tanh(xv * 0.5f);
            v = (v + 1.0f) * xv;
            h[i] = v * 0.5f;
        }

        return h;
    }

    /* Runs a sequence of folded residual Conv1D blocks */
    private static float[] ResidualStack(float[] x, int c, int t, SanoResidualBlock[] blocks, int kernel)
    {
        foreach (SanoResidualBlock block in blocks)
        {
            float[] mid = SiluTanh(Conv1dSame(x, c, t, block.W0, block.B0, kernel));
            float[] h = Conv1dSame(mid, c, t, block.W1, block.B1, kernel);
            for (int i = 0; i < h.Length; i++)
                h[i] += x[i];
            x = h;
        }

        return x;
    }

    /* Builds a float32 unit ramp in [0, 1] (single zero when n == 1) */
    private static float[] BuildUnitRamp(int n)
    {
        var ramp = new float[n];
        if (n > 1)
        {
            double step = 1.0 / (n - 1);
            for (int i = 0; i < n - 1; i++)
                ramp[i] = (float)(i * step);
            ramp[n - 1] = 1.0f;
        }

        return ramp;
    }

    /* Validates non-empty phoneme ID sequences against vocabulary bounds */
    private void ValidateIds(ReadOnlySpan<int> ids)
    {
        if (ids.IsEmpty)
            throw new ArgumentException("Phoneme ID sequence is empty.", nameof(ids));

        for (int i = 0; i < ids.Length; i++)
        {
            int id = ids[i];
            if (id < 0 || id >= VocabSize)
                throw new ArgumentOutOfRangeException(nameof(ids), $"Phoneme ID {id} is outside vocabulary [0, {VocabSize}).");
        }
    }
}
