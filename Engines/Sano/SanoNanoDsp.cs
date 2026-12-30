using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonTTS.Engine.Sano;

/* File Structure:
        - SanoDspBlock (Sealed Class)
        - SanoDspWeights (Sealed Class)
            - SampleRate
            - Hop
            - NFft
            - NHarm
            - DefaultHarmBands
            - DefaultNoiseBands
            - TableSize
            - WhiteCacheFrames
            - Channels
            - InLeft
            - InRight
            - InKernel
            - MinPhase
            - MpNoClamp
            - HarmBands
            - NoiseBands
            - NoiseFft
            - LeftHalo
            - Lookahead
            - LoadFromNpz(string path) : SanoDspWeights
            - LoadFromNpzBytes(byte[] npzBytes) : SanoDspWeights
        - SanoDspStream (Sealed Class)
            - SanoDspStream(SanoDspWeights weights, ulong seed)
            - Push(ReadOnlySpan<float> melChannelMajor, int frameCount, bool isFinal) : float[]
            - ComputeControls() : void
            - ComputeHarmonic() : void
        - SanoNanoDsp (Static Class)
            - DefaultSeed
            - DefaultFirstChunkFrames
            - DefaultChunkFrames
            - StreamLocal(SanoFrontWeights front, SanoDspWeights dsp, ReadOnlySpan<int> ids, ulong seed, float lengthScale, int firstChunkFrames, int chunkFrames, CancellationToken cancellationToken) : IEnumerable<float[]>
            - ParseNpz(byte[] npzBytes) : Dictionary<string, NpyArray>
            - ParseNpy(byte[] npyBytes, string memberName) : NpyArray
            - ControlsFrameMajor(SanoDspWeights w, ReadOnlySpan<double> melFm, int n, bool atStart, bool atEnd) : (double[] Data, int Rows)
            - SplitMix64(ulong x) : ulong
            - GeluInPlace(double[] x) : void
            - LayerNorm(double[] x, int t, int c, double[] w, double[] b, double eps) : double[]
            - GetFftPlan(int n) : FftPlan
            - IrfftInto(int n, ReadOnlySpan<double> xr, ReadOnlySpan<double> xi, int off, double[] output, int outOff) : void
            - Rfft(int n, ReadOnlySpan<double> x, int xOff) : (double[] Re, double[] Im)
            - GetBandInterpMatrix(int bands, int nFft) : double[]
            - GetMinPhaseMatrix(int bands) : double[]
            - ComputeMinimumPhase(double[] logAmp, int rows) : double[]
            - HarmFromTables(float[] tab, int[] lo, int[] hi, double[] a, double[] phase) : double[]
            - Cubic32(float[] tab, int o, float f) : float
            - BuildSampleGrid(int n0, int n1, int t) : (int[] Lo, int[] Hi, double[] A)
            - ConcatDoubles(double[] a, double[] b) : double[]
*/

/* One ConvNeXt-1D residual block inside the sanoTTS harmonic-plus-noise DSP control network */
internal sealed class SanoDspBlock
{
    public required double[] DwW { get; init; }
    public required double[] DwB { get; init; }
    public required int DwKernel { get; init; }
    public required double[] NW { get; init; }
    public required double[] NB { get; init; }
    public required double[] P1T { get; init; }
    public required double[] P1B { get; init; }
    public required double[] P2T { get; init; }
    public required double[] P2B { get; init; }
    public required double[] Gamma { get; init; }
    public required int Left { get; init; }
    public required int Right { get; init; }
}

/* Parsed float64 weights and geometry of a sanoTTS dsp_decoder.npz harmonic-plus-noise vocoder */
public sealed class SanoDspWeights
{
    public const int SampleRate = 24000;
    public const int Hop = 256;
    public const int NFft = 1024;
    public const int NBins = (NFft >> 1) + 1;
    public const int NHarm = 80;
    public const int DefaultHarmBands = 40;
    public const int DefaultNoiseBands = 24;
    public const int TableSize = 1024;
    public const int WhiteCacheFrames = 4096;
    public const int NMel = 100;

    internal double[] InpWm { get; }
    internal double[] InpB { get; }
    public int Channels { get; }
    public int InKernel { get; }
    public int InLeft { get; }
    public int InRight { get; }
    internal SanoDspBlock[] Blocks { get; }
    internal double[] NormW { get; }
    internal double[] NormB { get; }
    internal double[] HeadT { get; }
    internal double[] HeadB { get; }
    internal double[] Theta { get; }
    public bool MinPhase { get; }
    public bool MpNoClamp { get; }
    public int HarmBands { get; }
    public int NoiseBands { get; }
    public int NoiseFft { get; }

    public int LeftHalo { get; }
    public int Lookahead { get; }

    /* Initializes pre-transposed weight layouts for the DSP control network */
    internal SanoDspWeights(
        double[] inpW,
        int[] inpShape,
        double[] inpB,
        int inLeft,
        int inRight,
        SanoDspBlock[] blocks,
        double[] normW,
        double[] normB,
        double[] headW,
        int[] headShape,
        double[] headB,
        double[] theta,
        bool minPhase,
        int harmBands,
        int noiseBands,
        int noiseFft,
        bool mpNoClamp)
    {
        if (inpShape.Length != 3)
            throw new InvalidDataException($"sanoTTS DSP inp_w must be 3D [C, Cin, K], got {inpShape.Length}D.");

        int c = inpShape[0];
        int cin = inpShape[1];
        int k = inpShape[2];
        Channels = c;
        InKernel = k;
        InLeft = inLeft;
        InRight = inRight;
        InpB = inpB;
        Blocks = blocks;
        NormW = normW;
        NormB = normB;
        HeadB = headB;
        Theta = theta;
        MinPhase = minPhase;
        HarmBands = harmBands;
        NoiseBands = noiseBands;
        NoiseFft = noiseFft;
        MpNoClamp = mpNoClamp;

        /* Tap-major [k * Cin, Cout] layout for fast valid convolution */
        InpWm = new double[k * cin * c];
        for (int co = 0; co < c; co++)
        {
            for (int ci = 0; ci < cin; ci++)
            {
                for (int j = 0; j < k; j++)
                    InpWm[(j * cin + ci) * c + co] = inpW[(co * cin + ci) * k + j];
            }
        }

        int nh = headShape[0];
        HeadT = new double[c * nh];
        for (int o = 0; o < nh; o++)
        {
            for (int i = 0; i < c; i++)
                HeadT[i * nh + o] = headW[o * c + i];
        }

        int leftHalo = inLeft;
        int lookahead = inRight;
        foreach (SanoDspBlock b in blocks)
        {
            leftHalo += b.Left;
            lookahead += b.Right;
        }
        LeftHalo = leftHalo;
        Lookahead = lookahead;
    }

    /* Loads a dsp_decoder.npz archive from disk */
    public static SanoDspWeights LoadFromNpz(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException($"sanoTTS DSP decoder archive not found: '{path}'.", path);

        return LoadFromNpzBytes(File.ReadAllBytes(path));
    }

    /* Parses an in-memory dsp_decoder.npz archive into SanoDspWeights */
    public static SanoDspWeights LoadFromNpzBytes(byte[] npzBytes)
    {
        Dictionary<string, NpyArray> arrays = SanoNanoDsp.ParseNpz(npzBytes);

        NpyArray Need(string key) => arrays.TryGetValue(key, out NpyArray? a)
            ? a
            : throw new InvalidDataException($"sanoTTS dsp_decoder.npz is missing required array '{key}'.");

        NpyArray NeedFloat(string key)
        {
            NpyArray a = Need(key);
            if (!a.IsFloat)
                throw new InvalidDataException($"sanoTTS dsp_decoder.npz array '{key}' must be floating-point.");
            return a;
        }

        long[] pads = Need("pads").IntData;
        if (pads.Length < 2 || pads.Length % 2 != 0)
            throw new InvalidDataException($"sanoTTS dsp_decoder.npz has invalid pads length {pads.Length}.");

        NpyArray inpW = NeedFloat("inp_w");
        NpyArray inpB = NeedFloat("inp_b");
        int c = inpW.Shape[0];
        int blockCount = (pads.Length - 2) / 2;
        var blocks = new SanoDspBlock[blockCount];

        for (int i = 0; i < blockCount; i++)
        {
            NpyArray dwW = NeedFloat($"b{i}_dw_w");
            NpyArray dwB = NeedFloat($"b{i}_dw_b");
            NpyArray nW = NeedFloat($"b{i}_n_w");
            NpyArray nB = NeedFloat($"b{i}_n_b");
            NpyArray p1W = NeedFloat($"b{i}_p1_w");
            NpyArray p1B = NeedFloat($"b{i}_p1_b");
            NpyArray p2W = NeedFloat($"b{i}_p2_w");
            NpyArray p2B = NeedFloat($"b{i}_p2_b");
            NpyArray gamma = NeedFloat($"b{i}_gamma");

            int c2 = p1W.Shape[0];
            var p1t = new double[c * c2];
            for (int o = 0; o < c2; o++)
            {
                for (int j = 0; j < c; j++)
                    p1t[j * c2 + o] = p1W.FloatData[o * c + j];
            }

            var p2t = new double[c2 * c];
            for (int o = 0; o < c; o++)
            {
                for (int j = 0; j < c2; j++)
                    p2t[j * c + o] = p2W.FloatData[o * c2 + j];
            }

            blocks[i] = new SanoDspBlock
            {
                DwW = dwW.FloatData,
                DwB = dwB.FloatData,
                DwKernel = dwW.Shape[2],
                NW = nW.FloatData,
                NB = nB.FloatData,
                P1T = p1t,
                P1B = p1B.FloatData,
                P2T = p2t,
                P2B = p2B.FloatData,
                Gamma = gamma.FloatData,
                Left = (int)pads[2 + 2 * i],
                Right = (int)pads[3 + 2 * i]
            };
        }

        int harmBands = DefaultHarmBands;
        int noiseBands = DefaultNoiseBands;
        if (arrays.TryGetValue("bands", out NpyArray? bandsArr) && bandsArr.IntData.Length >= 2)
        {
            harmBands = (int)bandsArr.IntData[0];
            noiseBands = (int)bandsArr.IntData[1];
        }

        bool minPhase = arrays.TryGetValue("minphase", out NpyArray? mpArr) && mpArr.IntData.Length > 0 && mpArr.IntData[0] != 0;
        bool mpNoClamp = arrays.TryGetValue("mp_noclamp", out NpyArray? ncArr) && ncArr.IntData.Length > 0 && ncArr.IntData[0] != 0;
        int noiseFft = arrays.TryGetValue("noise_fft", out NpyArray? nfArr) && nfArr.IntData.Length > 0 ? (int)nfArr.IntData[0] : NFft;

        NpyArray headW = NeedFloat("head_w");
        return new SanoDspWeights(
            inpW.FloatData,
            inpW.Shape,
            inpB.FloatData,
            (int)pads[0],
            (int)pads[1],
            blocks,
            NeedFloat("norm_w").FloatData,
            NeedFloat("norm_b").FloatData,
            headW.FloatData,
            headW.Shape,
            NeedFloat("head_b").FloatData,
            NeedFloat("theta").FloatData,
            minPhase,
            harmBands,
            noiseBands,
            noiseFft,
            mpNoClamp);
    }
}

/* Parsed single .npy tensor from a dsp_decoder.npz archive */
internal sealed class NpyArray
{
    public bool IsFloat { get; init; }
    public double[] FloatData { get; init; } = [];
    public long[] IntData { get; init; } = [];
    public int[] Shape { get; init; } = [];
}

/* Streaming overlap-add iSTFT state for shaped noise synthesis */
internal sealed class SanoOlaState
{
    private readonly int _nFft;
    private readonly int _m;
    private readonly double[] _win;
    private readonly double[] _wsq;
    private double[] _out = [];
    private double[] _norm = [];
    private int _base;
    private int _added;
    private int _emitted;
    private int? _total;

    /* Builds periodic Hann window and initializes OLA buffer cursors */
    public SanoOlaState(int nFft)
    {
        if (nFft % SanoDspWeights.Hop != 0)
            throw new ArgumentException($"n_fft {nFft} must be a multiple of hop {SanoDspWeights.Hop}.", nameof(nFft));

        _nFft = nFft;
        _m = nFft / SanoDspWeights.Hop;
        int winM = nFft + 1;
        _win = new double[nFft];
        _wsq = new double[nFft];
        for (int i = 0; i < nFft; i++)
        {
            double w = 0.5 + 0.5 * Math.Cos(Math.PI * (1 - winM + 2 * i) / (winM - 1));
            _win[i] = w;
            _wsq[i] = w * w;
        }

        _emitted = nFft / 2;
    }

    /* Sets the final total frame count so the trailing half-window flushes cleanly */
    public void SetTotal(int frames) => _total = frames;

    /* Synthesizes `count` complex noise frames via iRFFT + Hann OLA and returns newly finalized samples */
    public double[] Push(double[] specRe, double[] specIm, int count)
    {
        int n = _nFft;
        int m = _m;
        int hop = SanoDspWeights.Hop;
        int nb = (n >> 1) + 1;

        int need = _added + count + m - 1 - _base;
        if (need * hop > _out.Length)
        {
            var o2 = new double[need * hop];
            var n2 = new double[need * hop];
            Array.Copy(_out, o2, _out.Length);
            Array.Copy(_norm, n2, _norm.Length);
            _out = o2;
            _norm = n2;
        }

        var td = new double[count * n];
        for (int c = 0; c < count; c++)
        {
            SanoNanoDsp.IrfftInto(n, specRe, specIm, c * nb, td, c * n);
            int baseOff = c * n;
            for (int i = 0; i < n; i++)
                td[baseOff + i] *= _win[i];
        }

        int j0 = _added - _base;
        for (int q = 0; q < m; q++)
        {
            int ws = q * hop;
            for (int c = 0; c < count; c++)
            {
                int ob = (j0 + q + c) * hop;
                int src = c * n + ws;
                for (int i = 0; i < hop; i++)
                {
                    _out[ob + i] += td[src + i];
                    _norm[ob + i] += _wsq[ws + i];
                }
            }
        }

        _added += count;
        int pad = n >> 1;
        int hi = _total.HasValue && _added == _total.Value
            ? (_total.Value - 1) * hop + n - pad
            : _added * hop;
        int lo = _emitted;
        if (hi <= lo)
            return [];

        int b0 = _base * hop;
        int len = hi - lo;
        var emitted = new double[len];
        for (int i = 0; i < len; i++)
        {
            double val = _out[lo - b0 + i];
            double nm = _norm[lo - b0 + i];
            emitted[i] = nm > 1e-11 ? val / nm : val;
        }

        _emitted = hi;
        int keep = hi / hop;
        int drop = keep - _base;
        if (drop > 0)
        {
            int dropSamples = drop * hop;
            int remaining = _out.Length - dropSamples;
            var newOut = new double[remaining];
            var newNorm = new double[remaining];
            Array.Copy(_out, dropSamples, newOut, 0, remaining);
            Array.Copy(_norm, dropSamples, newNorm, 0, remaining);
            _out = newOut;
            _norm = newNorm;
            _base = keep;
        }

        return emitted;
    }
}

/* Harmonic-plus-noise frame parameter and wavetable generator for one utterance */
internal sealed class SanoHarmonicNoiseSynth
{
    private const double F0Ref = 200.0;
    private const double F0Scale = 0.5;

    private readonly SanoDspWeights _w;
    private readonly int _hb;
    private readonly int _nb;
    private readonly int _nFft;
    private readonly int _nNb;
    private readonly float[] _nim32;
    private readonly float[]? _him32;
    private readonly float[]? _mpm32;
    private readonly float[] _theta32;
    private readonly double _melScale;
    private readonly ulong _seedKey;

    public int NoiseBins => _nNb;

    /* Precomputes interpolation matrices and deterministic SplitMix64 seed key */
    public SanoHarmonicNoiseSynth(SanoDspWeights w, ulong seed)
    {
        _w = w;
        _hb = w.HarmBands;
        _nb = w.NoiseBands;
        _nFft = w.NoiseFft;
        _nNb = (_nFft >> 1) + 1;

        _nim32 = ToFloat32(SanoNanoDsp.GetBandInterpMatrix(_nb, _nFft));
        if (w.MinPhase)
        {
            _him32 = ToFloat32(SanoNanoDsp.GetBandInterpMatrix(_hb, SanoDspWeights.NFft));
            _mpm32 = ToFloat32(SanoNanoDsp.GetMinPhaseMatrix(_hb));
        }

        _theta32 = ToFloat32(w.Theta);
        _melScale = (2595.0 / Math.Log(10.0))
            / (2595.0 * Math.Log10(1.0 + (SanoDspWeights.SampleRate / 2.0) / 700.0))
            * (_hb - 1);
        _seedKey = unchecked(seed * 0x9E3779B97F4A7C15UL);
    }

    /* Converts control network outputs [t, 2 + hb + nb] into F0, harmonic amplitudes/phases, and noise envelopes */
    public (double[] F0, double[] Amp, float[] Env, double[] Th) ComputeFrameParams(
        double[] hd,
        int offset,
        int rows,
        int stride)
    {
        int hb = _hb;
        int nbd = _nb;
        int nnb = _nNb;
        var f0 = new double[rows];
        var amp = new double[rows * SanoDspWeights.NHarm];
        var th = new double[rows * SanoDspWeights.NHarm];
        var env = new float[rows * nnb];
        var bands = new float[hb];
        var nbands = new float[nbd];

        bool usePhaseMatrix = false;
        float[]? ph = null;
        if (_w.MinPhase)
        {
            float bmax = float.NegativeInfinity;
            for (int r = 0; r < rows; r++)
            {
                int rowOff = offset + r * stride + 2;
                for (int b = 0; b < hb; b++)
                    bmax = MathF.Max(bmax, (float)hd[rowOff + b]);
            }

            usePhaseMatrix = _w.MpNoClamp || bmax < 4.0f;
            if (!usePhaseMatrix)
            {
                var la = new double[rows * SanoDspWeights.NBins];
                float[] him32 = _him32!;
                for (int r = 0; r < rows; r++)
                {
                    int rowOff = offset + r * stride + 2;
                    for (int k = 0; k < SanoDspWeights.NBins; k++)
                    {
                        double s = 0.0;
                        for (int b = 0; b < hb; b++)
                            s += (float)hd[rowOff + b] * him32[b * SanoDspWeights.NBins + k];
                        la[r * SanoDspWeights.NBins + k] = Math.Min((float)s, 4.0f);
                    }
                }

                ph = ToFloat32(SanoNanoDsp.ComputeMinimumPhase(la, rows));
            }
        }

        const double fadeScale = 1.0 / (0.05 * SanoDspWeights.SampleRate / 2.0);
        const double fadeTop = 0.95 * SanoDspWeights.SampleRate / 2.0;
        const double binScale = (double)SanoDspWeights.NFft / SanoDspWeights.SampleRate;

        for (int r = 0; r < rows; r++)
        {
            int o = offset + r * stride;
            double fr = F0Ref * Math.Exp(F0Scale * hd[o]);
            f0[r] = fr;
            float voiced = (float)(1.0 / (1.0 + Math.Exp(-hd[o + 1])));

            for (int b = 0; b < hb; b++)
                bands[b] = (float)hd[o + 2 + b];
            for (int b = 0; b < nbd; b++)
                nbands[b] = (float)hd[o + 2 + hb + b];

            int envRow = r * nnb;
            for (int k = 0; k < nnb; k++)
            {
                double s = 0.0;
                for (int b = 0; b < nbd; b++)
                    s += nbands[b] * _nim32[b * nnb + k];
                env[envRow + k] = (float)Math.Exp(Math.Min((float)s, 4.0f));
            }

            int harmRow = r * SanoDspWeights.NHarm;
            for (int k = 0; k < SanoDspWeights.NHarm; k++)
            {
                double kf = fr * (k + 1);
                float pos = (float)Math.Clamp(Math.Log(1.0 + kf * (1.0 / 700.0)) * _melScale, 0.0, hb - 1);
                int lo = Math.Min((int)pos, hb - 2);
                double a = pos - lo;
                float vlo = bands[lo];
                double la = vlo + (bands[lo + 1] - vlo) * a;
                float fade = (float)Math.Clamp((fadeTop - kf) * fadeScale, 0.0, 1.0);
                amp[harmRow + k] = Math.Exp(Math.Min(la, 4.0)) * (fade * voiced);

                if (_w.MinPhase)
                {
                    float p2 = (float)Math.Clamp(kf * binScale, 0.0, SanoDspWeights.NBins - 1);
                    int l2 = Math.Min((int)p2, SanoDspWeights.NBins - 2);
                    double a2 = p2 - l2;
                    float g;
                    float g1;
                    if (usePhaseMatrix)
                    {
                        float[] mpm32 = _mpm32!;
                        double s0 = 0.0;
                        double s1 = 0.0;
                        for (int b = 0; b < hb; b++)
                        {
                            s0 += bands[b] * mpm32[b * SanoDspWeights.NBins + l2];
                            s1 += bands[b] * mpm32[b * SanoDspWeights.NBins + l2 + 1];
                        }
                        g = (float)s0;
                        g1 = (float)s1;
                    }
                    else
                    {
                        g = ph![r * SanoDspWeights.NBins + l2];
                        g1 = ph[r * SanoDspWeights.NBins + l2 + 1];
                    }

                    th[harmRow + k] = g + (g1 - g) * a2 + _theta32[k];
                }
                else
                {
                    th[harmRow + k] = _theta32[k];
                }
            }
        }

        return (f0, amp, env, th);
    }

    /* Counter-based Box-Muller complex white noise spectra for frames [lo, hi) */
    public (double[] Re, double[] Im) GenerateWhite(int lo, int hi)
    {
        int nnb = _nNb;
        int count = Math.Max(0, hi - lo);
        var re = new double[count * nnb];
        var im = new double[count * nnb];
        const double invScale = 1.0 / 9007199254740992.0;
        const double twoPi = 2.0 * Math.PI;

        for (int f = lo; f < hi; f++)
        {
            ulong k0 = _seedKey ^ ((ulong)(uint)f << 20);
            int rowOff = (f - lo) * nnb;
            bool roundF32 = f < SanoDspWeights.WhiteCacheFrames;

            for (int j = 0; j < nnb; j++)
            {
                ulong k = k0 ^ (ulong)(uint)j;
                ulong h1 = SanoNanoDsp.SplitMix64(k);
                ulong h2 = SanoNanoDsp.SplitMix64(k ^ 0xD1B54A32D192ED03UL);

                double u1 = (h1 >> 11) * invScale;
                double u2 = (h2 >> 11) * invScale;
                double r = Math.Sqrt(-2.0 * Math.Log(1.0 - u1));
                double ang = twoPi * u2;
                double rv = r * Math.Cos(ang);
                double iv = r * Math.Sin(ang);

                if (roundF32)
                {
                    re[rowOff + j] = (float)rv;
                    im[rowOff + j] = (float)iv;
                }
                else
                {
                    re[rowOff + j] = rv;
                    im[rowOff + j] = iv;
                }
            }
        }

        return (re, im);
    }

    /* Renders one wrapped period (TableSize + 3) of each frame's harmonic wavetable via iRFFT */
    public float[] BuildTables(double[] amp, double[] th, int rows)
    {
        const int tableSize = SanoDspWeights.TableSize;
        const int w = tableSize + 3;
        const int halfBins = (tableSize >> 1) + 1;
        var output = new float[rows * w];
        var sr = new double[halfBins];
        var si = new double[halfBins];
        var tab = new double[tableSize];

        for (int r = 0; r < rows; r++)
        {
            Array.Clear(sr);
            Array.Clear(si);
            int harmRow = r * SanoDspWeights.NHarm;

            for (int k = 0; k < SanoDspWeights.NHarm; k++)
            {
                double a = (tableSize / 2.0) * amp[harmRow + k];
                if (_w.MinPhase)
                {
                    double x = th[harmRow + k] - Math.PI / 2.0;
                    sr[k + 1] = a * Math.Cos(x);
                    si[k + 1] = a * Math.Sin(x);
                }
                else
                {
                    float x = (float)(th[harmRow + k] - Math.PI / 2.0);
                    sr[k + 1] = a * MathF.Cos(x);
                    si[k + 1] = a * MathF.Sin(x);
                }
            }

            SanoNanoDsp.IrfftInto(tableSize, sr, si, 0, tab, 0);
            int o = r * w;
            output[o] = (float)tab[tableSize - 1];
            for (int i = 0; i < tableSize; i++)
                output[o + 1 + i] = (float)tab[i];
            output[o + tableSize + 1] = (float)tab[0];
            output[o + tableSize + 2] = (float)tab[1];
        }

        return output;
    }

    /* Converts a double array to float32 using IEEE-754 round-to-nearest-even */
    private static float[] ToFloat32(double[] src)
    {
        var dst = new float[src.Length];
        for (int i = 0; i < src.Length; i++)
            dst[i] = (float)src[i];
        return dst;
    }
}

/* Incremental streaming harmonic-plus-noise vocoder matching web/nano_dsp.js DspStream */
public sealed class SanoDspStream
{
    private readonly SanoDspWeights _w;
    private readonly SanoHarmonicNoiseSynth _syn;
    private readonly SanoOlaState _istft;

    private double[] _mel = new double[64 * SanoDspWeights.NMel];
    private int _melFrames;
    private bool _final;
    private int _ctlRows;
    private double[] _f0Buf = new double[64];
    private float[] _tabBuf = new float[64 * (SanoDspWeights.TableSize + 3)];
    private int _f0Count;
    private double[] _noiseBuf = [];
    private double[] _harmBuf = [];
    private int _harmDone;
    private int _outDone;
    private double _phase;

    /* Initializes streaming vocoder state for a single utterance */
    public SanoDspStream(SanoDspWeights weights, ulong seed = SanoNanoDsp.DefaultSeed)
    {
        _w = weights;
        _syn = new SanoHarmonicNoiseSynth(weights, seed);
        _istft = new SanoOlaState(weights.NoiseFft);
    }

    /* Feeds channel-major [100, frameCount] mel frames and returns newly finalized 24 kHz float32 samples */
    public float[] Push(ReadOnlySpan<float> melChannelMajor, int frameCount, bool isFinal)
    {
        if (_final)
            throw new InvalidOperationException("Cannot push mel frames after the final chunk.");
        if (melChannelMajor.Length != frameCount * SanoDspWeights.NMel)
            throw new ArgumentException("Mel span length must equal frameCount * 100.", nameof(melChannelMajor));

        int required = (_melFrames + frameCount) * SanoDspWeights.NMel;
        if (required > _mel.Length)
        {
            var grown = new double[Math.Max(_mel.Length * 2, required)];
            Array.Copy(_mel, grown, _melFrames * SanoDspWeights.NMel);
            _mel = grown;
        }

        for (int c = 0; c < SanoDspWeights.NMel; c++)
        {
            int srcRow = c * frameCount;
            for (int i = 0; i < frameCount; i++)
                _mel[(_melFrames + i) * SanoDspWeights.NMel + c] = melChannelMajor[srcRow + i];
        }

        _melFrames += frameCount;
        _final = isFinal;

        ComputeControls();
        ComputeHarmonic();

        int n = Math.Min(_harmBuf.Length, _noiseBuf.Length);
        if (isFinal)
            n = Math.Min(n, (_melFrames - 1) * SanoDspWeights.Hop - _outDone);
        n = Math.Max(n, 0);

        var output = new float[n];
        for (int i = 0; i < n; i++)
            output[i] = Math.Clamp((float)(_harmBuf[i] + _noiseBuf[i]), -1.0f, 1.0f);

        if (n > 0)
        {
            _harmBuf = _harmBuf.AsSpan(n).ToArray();
            _noiseBuf = _noiseBuf.AsSpan(n).ToArray();
            _outDone += n;
        }

        return output;
    }

    /* Advances the ConvNeXt1D control network, wavetables, and noise OLA stream across newly available frames */
    private void ComputeControls()
    {
        int tHave = _melFrames;
        int done = _ctlRows;
        int end = _final ? tHave : tHave - _w.Lookahead;
        if (end <= done)
            return;

        int lo = Math.Max(0, done - _w.LeftHalo);
        int hi = _final ? tHave : end + _w.Lookahead;
        (double[] hData, _) = SanoNanoDsp.ControlsFrameMajor(
            _w,
            _mel.AsSpan(lo * SanoDspWeights.NMel, (hi - lo) * SanoDspWeights.NMel),
            hi - lo,
            atStart: lo == 0,
            atEnd: _final);

        int first = lo == 0 ? 0 : lo + _w.LeftHalo;
        int nh = 2 + _w.HarmBands + _w.NoiseBands;
        int newRows = end - done;
        _ctlRows += newRows;

        (double[] f0, double[] amp, float[] env, double[] th) =
            _syn.ComputeFrameParams(hData, (done - first) * nh, newRows, nh);

        const int tableWidth = SanoDspWeights.TableSize + 3;
        int t0 = _f0Count;
        int t1 = t0 + newRows;
        if (t1 > _f0Buf.Length)
        {
            int cap = Math.Max(t1, _f0Buf.Length * 2);
            var newF0 = new double[cap];
            Array.Copy(_f0Buf, newF0, t0);
            _f0Buf = newF0;

            var newTab = new float[cap * tableWidth];
            Array.Copy(_tabBuf, newTab, t0 * tableWidth);
            _tabBuf = newTab;
        }

        Array.Copy(f0, 0, _f0Buf, t0, newRows);
        float[] tables = _syn.BuildTables(amp, th, newRows);
        Array.Copy(tables, 0, _tabBuf, t0 * tableWidth, newRows * tableWidth);
        _f0Count = t1;

        if (_final)
            _istft.SetTotal(end);

        (double[] whiteRe, double[] whiteIm) = _syn.GenerateWhite(done, end);
        int nnb = _syn.NoiseBins;
        int totalBins = newRows * nnb;
        var specRe = new double[totalBins];
        var specIm = new double[totalBins];
        for (int i = 0; i < totalBins; i++)
        {
            double e = env[i];
            specRe[i] = e * whiteRe[i];
            specIm[i] = e * whiteIm[i];
        }

        _noiseBuf = SanoNanoDsp.ConcatDoubles(_noiseBuf, _istft.Push(specRe, specIm, newRows));
    }

    /* Synthesizes newly available harmonic samples via running float64 phase accumulation */
    private void ComputeHarmonic()
    {
        int t = _f0Count;
        if (t == 0)
            return;

        int ready = (!_final || t < _melFrames)
            ? (t - 1) * SanoDspWeights.Hop
            : (_melFrames - 1) * SanoDspWeights.Hop;
        if (ready <= _harmDone)
            return;

        (int[] lo, int[] hi, double[] a) = SanoNanoDsp.BuildSampleGrid(_harmDone, ready, t);
        int n = ready - _harmDone;
        var phase = new double[n];
        const double twoPi = 2.0 * Math.PI;
        double s = 0.0;
        double cum = _phase;

        for (int i = 0; i < n; i++)
        {
            double f0s = _f0Buf[lo[i]] * (1.0 - a[i]) + _f0Buf[hi[i]] * a[i];
            s += twoPi * f0s / SanoDspWeights.SampleRate;
            cum = _phase + s;
            phase[i] = cum % twoPi;
        }

        _phase = cum;
        double[] harmChunk = SanoNanoDsp.HarmFromTables(_tabBuf, lo, hi, a, phase);
        _harmBuf = SanoNanoDsp.ConcatDoubles(_harmBuf, harmChunk);
        _harmDone = ready;
    }
}

/* Precomputed real/complex radix-2 FFT twiddle tables */
internal sealed class FftPlan
{
    public required int N { get; init; }
    public required int H { get; init; }
    public required int[] Rev { get; init; }
    public required double[] CosH { get; init; }
    public required double[] SinH { get; init; }
    public required double[] CosN { get; init; }
    public required double[] SinN { get; init; }
}

/* Core streaming DSP vocoder, FFT, NPZ parser, and math primitives for sanoTTS nano voices */
public static partial class SanoNanoDsp
{
    public const ulong DefaultSeed = 2236265385529901705UL;
    public const int DefaultFirstChunkFrames = 4;
    public const int DefaultChunkFrames = 128;

    private const double MelMean = -4.0;
    private const double MelStd = 4.0;
    private const double ErfStep = 1e-4;
    private const double InvErfStep = 1.0 / ErfStep;
    private static readonly double InvSqrt2 = 1.0 / Math.Sqrt(2.0);
    private static readonly Lazy<double[]> s_erfTable = new(BuildErfTable);
    private static readonly ConcurrentDictionary<int, FftPlan> s_fftPlans = new();
    private static readonly ConcurrentDictionary<(int Bands, int NFft), double[]> s_bandInterpCache = new();
    private static readonly ConcurrentDictionary<int, double[]> s_minPhaseCache = new();

    /* Streams 24 kHz float32 audio chunks directly from phoneme IDs using windowed acoustic + DSP streaming */
    public static IEnumerable<float[]> StreamLocal(
        SanoFrontWeights front,
        SanoDspWeights dsp,
        int[] ids,
        ulong seed = DefaultSeed,
        float lengthScale = 1.0f,
        int firstChunkFrames = DefaultFirstChunkFrames,
        int chunkFrames = DefaultChunkFrames,
        CancellationToken cancellationToken = default)
    {
        if (firstChunkFrames < 1 || chunkFrames < firstChunkFrames)
            throw new ArgumentOutOfRangeException(nameof(firstChunkFrames), "Requires 1 <= firstChunkFrames <= chunkFrames.");
        if (!(lengthScale > 0.0f) || float.IsNaN(lengthScale) || float.IsInfinity(lengthScale))
            throw new ArgumentOutOfRangeException(nameof(lengthScale), "Length scale must be finite and positive.");

        int acHalo = front.AcousticHaloFrames;
        var stream = new SanoDspStream(dsp, seed);

        int[] durations = front.PredictDurations(ids, lengthScale);
        cancellationToken.ThrowIfCancellationRequested();

        SanoAcousticPlan plan = front.BuildAcousticPlan(ids, durations);
        int total = plan.Frames;
        if (total < 2)
            yield break;

        int pushed = 0;
        int size = firstChunkFrames + dsp.Lookahead;

        while (pushed < total)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int b = Math.Min(total, pushed + size);
            int alo = Math.Max(0, pushed - acHalo);
            int ahi = Math.Min(total, b + acHalo);
            float[] win = front.ComputeAcousticFrames(plan, alo, ahi);
            int wt = ahi - alo;
            int k = b - pushed;
            var chunk = new float[SanoDspWeights.NMel * k];

            for (int c = 0; c < SanoDspWeights.NMel; c++)
                Array.Copy(win, c * wt + (pushed - alo), chunk, c * k, k);

            float[] audio = stream.Push(chunk, k, isFinal: b == total);
            if (audio.Length > 0)
                yield return audio;

            pushed = b;
            size = Math.Min(chunkFrames, size * 2);
        }
    }

    /* Parses a zip-compressed .npz archive into named NpyArray tensors */
    internal static Dictionary<string, NpyArray> ParseNpz(byte[] npzBytes)
    {
        var result = new Dictionary<string, NpyArray>(StringComparer.Ordinal);
        using var ms = new MemoryStream(npzBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!entry.FullName.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
                continue;

            using Stream entryStream = entry.Open();
            using var buf = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
            entryStream.CopyTo(buf);

            string name = entry.FullName[..^4];
            result[name] = ParseNpy(buf.ToArray(), entry.FullName);
        }

        return result;
    }

    /* Parses a NumPy .npy binary buffer supporting float16/32/64, int32/64, and uint8/bool arrays */
    internal static NpyArray ParseNpy(byte[] npyBytes, string memberName)
    {
        if (npyBytes.Length < 10
            || npyBytes[0] != 0x93
            || npyBytes[1] != (byte)'N'
            || npyBytes[2] != (byte)'U'
            || npyBytes[3] != (byte)'M'
            || npyBytes[4] != (byte)'P'
            || npyBytes[5] != (byte)'Y')
        {
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' is not a valid .npy file.");
        }

        byte major = npyBytes[6];
        int headerLen;
        int headerStart;
        if (major == 1)
        {
            headerLen = BinaryPrimitives.ReadUInt16LittleEndian(npyBytes.AsSpan(8, 2));
            headerStart = 10;
        }
        else if (major is 2 or 3)
        {
            headerLen = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(npyBytes.AsSpan(8, 4)));
            headerStart = 12;
        }
        else
        {
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' uses unsupported .npy version {major}.");
        }

        if (headerStart + headerLen > npyBytes.Length)
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' has a truncated header.");

        string header = Encoding.Latin1.GetString(npyBytes, headerStart, headerLen);
        Match descrMatch = NpyDescrRegex().Match(header);
        Match fortranMatch = NpyFortranRegex().Match(header);
        Match shapeMatch = NpyShapeRegex().Match(header);

        if (!descrMatch.Success || !fortranMatch.Success || !shapeMatch.Success)
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' has malformed header '{header}'.");

        if (string.Equals(fortranMatch.Groups[1].Value, "True", StringComparison.Ordinal))
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' uses unsupported Fortran order.");

        string[] parts = shapeMatch.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shape = new int[parts.Length];
        int count = 1;
        for (int i = 0; i < parts.Length; i++)
        {
            shape[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
            count = checked(count * shape[i]);
        }

        string descr = descrMatch.Groups[1].Value;
        int elemSize = descr switch
        {
            "<f2" => 2,
            "<f4" => 4,
            "<f8" => 8,
            "<i8" => 8,
            "<i4" => 4,
            "|u1" or "|b1" => 1,
            _ => throw new InvalidDataException($"sanoTTS DSP member '{memberName}' uses unsupported dtype '{descr}'.")
        };

        int dataOff = headerStart + headerLen;
        if (npyBytes.Length < dataOff + count * elemSize)
            throw new InvalidDataException($"sanoTTS DSP member '{memberName}' has truncated payload.");

        ReadOnlySpan<byte> data = npyBytes.AsSpan(dataOff);
        if (descr is "<f2" or "<f4" or "<f8")
        {
            var floats = new double[count];
            for (int i = 0; i < count; i++)
            {
                int pos = i * elemSize;
                floats[i] = descr switch
                {
                    "<f2" => (double)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2))),
                    "<f4" => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(pos, 4)),
                    _ => BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(pos, 8))
                };
            }

            return new NpyArray { IsFloat = true, FloatData = floats, Shape = shape };
        }

        var ints = new long[count];
        for (int i = 0; i < count; i++)
        {
            int pos = i * elemSize;
            ints[i] = descr switch
            {
                "<i8" => BinaryPrimitives.ReadInt64LittleEndian(data.Slice(pos, 8)),
                "<i4" => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4)),
                _ => data[pos]
            };
        }

        return new NpyArray { IsFloat = false, IntData = ints, Shape = shape };
    }

    /* Runs the ConvNeXt-1D control network over a frame-major mel window [n, 100] -> [rows, 66] */
    internal static (double[] Data, int Rows) ControlsFrameMajor(
        SanoDspWeights w,
        ReadOnlySpan<double> melFm,
        int n,
        bool atStart,
        bool atEnd)
    {
        var x = new double[n * SanoDspWeights.NMel];
        for (int i = 0; i < x.Length; i++)
            x[i] = (melFm[i] - MelMean) / MelStd;

        int c = w.Channels;
        (double[] pX, int pN) = PadEdges(x, n, SanoDspWeights.NMel, w.InLeft, w.InRight, atStart, atEnd);
        x = ConvValid(pX, pN, SanoDspWeights.NMel, w.InpWm, c, w.InKernel, w.InpB);
        int t = pN - w.InKernel + 1;

        foreach (SanoDspBlock b in w.Blocks)
        {
            (double[] xp, int xpN) = PadEdges(x, t, c, b.Left, b.Right, atStart, atEnd);
            double[] y = ConvDepthwise(xp, xpN, c, b.DwW, b.DwKernel, b.DwB);
            int ty = xpN - b.DwKernel + 1;
            int lo = atStart ? 0 : b.Left;

            y = LayerNorm(y, ty, c, b.NW, b.NB);

            int c2 = b.P1B.Length;
            var hdn = new double[ty * c2];
            for (int q = 0; q < ty; q++)
            {
                int o = q * c2;
                int yOff = q * c;
                for (int i = 0; i < c; i++)
                {
                    double v = y[yOff + i];
                    int r = i * c2;
                    for (int j = 0; j < c2; j++)
                        hdn[o + j] += v * b.P1T[r + j];
                }
                for (int j = 0; j < c2; j++)
                    hdn[o + j] += b.P1B[j];
            }

            GeluInPlace(hdn);

            var nx = new double[ty * c];
            var z = new double[c];
            for (int q = 0; q < ty; q++)
            {
                Array.Clear(z);
                int hOff = q * c2;
                for (int i = 0; i < c2; i++)
                {
                    double v = hdn[hOff + i];
                    int r = i * c;
                    for (int ch = 0; ch < c; ch++)
                        z[ch] += v * b.P2T[r + ch];
                }

                int ro = (q + lo) * c;
                int dst = q * c;
                for (int ch = 0; ch < c; ch++)
                    nx[dst + ch] = x[ro + ch] + b.Gamma[ch] * (z[ch] + b.P2B[ch]);
            }

            x = nx;
            t = ty;
        }

        double[] ln = LayerNorm(x, t, c, w.NormW, w.NormB);
        int nh = w.HeadB.Length;
        var output = new double[t * nh];
        for (int q = 0; q < t; q++)
        {
            int o = q * nh;
            int lnOff = q * c;
            for (int i = 0; i < c; i++)
            {
                double v = ln[lnOff + i];
                int r = i * nh;
                for (int j = 0; j < nh; j++)
                    output[o + j] += v * w.HeadT[r + j];
            }
            for (int j = 0; j < nh; j++)
                output[o + j] += w.HeadB[j];
        }

        return (output, t);
    }

    /* SplitMix64 finalizer used for deterministic counter-based white noise */
    internal static ulong SplitMix64(ulong x)
    {
        ulong z = unchecked(x + 0x9E3779B97F4A7C15UL);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        return z ^ (z >> 31);
    }

    /* Exact-erf GELU via precomputed uniform erf table (matches nano_dsp.js _gelu) */
    internal static void GeluInPlace(double[] x)
    {
        double[] table = s_erfTable.Value;
        for (int k = 0; k < x.Length; k++)
        {
            double v = x[k];
            double u = Math.Clamp(v * InvSqrt2, -6.0, 6.0) * InvErfStep + 60000.0;
            int i = (int)u;
            double f = u - i;
            x[k] = 0.5 * v * (1.0 + table[i] * (1.0 - f) + table[i + 1] * f);
        }
    }

    /* Builds uniform erf(k * 1e-4) table for k in [-60000, 60002) */
    private static double[] BuildErfTable()
    {
        var table = new double[120002];
        for (int i = 0; i < table.Length; i++)
            table[i] = ErfSeries((i - 60000) * ErfStep);
        return table;
    }

    /* Power-series erf(x) accurate to ~1e-15 matching nano_dsp.js erfSeries */
    private static double ErfSeries(double x)
    {
        double ax = Math.Abs(x);
        if (ax == 0.0)
            return 0.0;
        if (ax > 6.5)
            return x > 0.0 ? 1.0 : -1.0;

        double x2 = ax * ax;
        double term = ax;
        double sum = ax;
        for (int n = 1; n < 400; n++)
        {
            term *= (2.0 * x2) / (2 * n + 1);
            sum += term;
            if (term < sum * 1e-17)
                break;
        }

        double v = Math.Min(1.0, (2.0 / Math.Sqrt(Math.PI)) * Math.Exp(-x2) * sum);
        return x < 0.0 ? -v : v;
    }

    /* Row-wise LayerNorm over [t, c] */
    internal static double[] LayerNorm(double[] x, int t, int c, double[] w, double[] b, double eps = 1e-5)
    {
        var output = new double[t * c];
        for (int row = 0; row < t; row++)
        {
            int o = row * c;
            double sum = 0.0;
            for (int ch = 0; ch < c; ch++)
                sum += x[o + ch];
            double mu = sum / c;

            double varSum = 0.0;
            for (int ch = 0; ch < c; ch++)
            {
                double d = x[o + ch] - mu;
                varSum += d * d;
            }
            double s = Math.Sqrt(varSum / c + eps);

            for (int ch = 0; ch < c; ch++)
                output[o + ch] = (x[o + ch] - mu) / s * w[ch] + b[ch];
        }

        return output;
    }

    /* Replicate-pads rows only at true utterance edges */
    private static (double[] X, int N) PadEdges(double[] x, int n, int c, int left, int right, bool atStart, bool atEnd)
    {
        int l = atStart ? left : 0;
        int r = atEnd ? right : 0;
        if (l == 0 && r == 0)
            return (x, n);

        int m = n + l + r;
        var output = new double[m * c];
        for (int i = 0; i < m; i++)
        {
            int src = Math.Clamp(i - l, 0, n - 1);
            Array.Copy(x, src * c, output, i * c, c);
        }

        return (output, m);
    }

    /* Dense valid 1D cross-correlation over [tIn, cin] using tap-major [k * cin, cout] weights */
    private static double[] ConvValid(double[] x, int tIn, int cin, double[] wm, int cout, int k, double[] b)
    {
        int t = tIn - k + 1;
        var output = new double[t * cout];
        for (int q = 0; q < t; q++)
        {
            int o = q * cout;
            for (int j = 0; j < k; j++)
            {
                int xRow = (q + j) * cin;
                for (int ci = 0; ci < cin; ci++)
                {
                    double xv = x[xRow + ci];
                    if (xv == 0.0)
                        continue;

                    int r = (j * cin + ci) * cout;
                    for (int co = 0; co < cout; co++)
                        output[o + co] += xv * wm[r + co];
                }
            }

            for (int co = 0; co < cout; co++)
                output[o + co] += b[co];
        }

        return output;
    }

    /* Depthwise valid 1D convolution over [tIn, c] */
    private static double[] ConvDepthwise(double[] x, int tIn, int c, double[] w, int k, double[] b)
    {
        int t = tIn - k + 1;
        var output = new double[t * c];
        for (int j = 0; j < k; j++)
        {
            for (int q = 0; q < t; q++)
            {
                int o = q * c;
                int xi = (q + j) * c;
                for (int ch = 0; ch < c; ch++)
                    output[o + ch] += x[xi + ch] * w[ch * k + j];
            }
        }

        for (int q = 0; q < t; q++)
        {
            int o = q * c;
            for (int ch = 0; ch < c; ch++)
                output[o + ch] += b[ch];
        }

        return output;
    }

    /* Returns a cached radix-2 real FFT plan for even power-of-two sizes */
    private static FftPlan GetFftPlan(int n) => s_fftPlans.GetOrAdd(n, static size =>
    {
        int h = size >> 1;
        if ((h & (h - 1)) != 0)
            throw new ArgumentException($"FFT size {size} is not a power of two.", nameof(size));

        var rev = new int[h];
        int bits = 0;
        while ((1 << bits) < h)
            bits++;

        for (int i = 0; i < h; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++)
                r |= ((i >> b) & 1) << (bits - 1 - b);
            rev[i] = r;
        }

        const double twoPi = 2.0 * Math.PI;
        int halfH = Math.Max(1, h >> 1);
        var cosH = new double[halfH];
        var sinH = new double[halfH];
        for (int k = 0; k < (h >> 1); k++)
        {
            cosH[k] = Math.Cos(twoPi * k / h);
            sinH[k] = Math.Sin(twoPi * k / h);
        }

        var cosN = new double[h + 1];
        var sinN = new double[h + 1];
        for (int k = 0; k <= h; k++)
        {
            cosN[k] = Math.Cos(twoPi * k / size);
            sinN[k] = Math.Sin(twoPi * k / size);
        }

        return new FftPlan { N = size, H = h, Rev = rev, CosH = cosH, SinH = sinH, CosN = cosN, SinN = sinN };
    });

    /* In-place radix-2 complex FFT of length p.H (sign -1 forward, +1 inverse) */
    private static void ComplexFft(FftPlan p, double[] re, double[] im, int sign)
    {
        int h = p.H;
        int[] rev = p.Rev;
        for (int i = 0; i < h; i++)
        {
            int j = rev[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int size = 2; size <= h; size <<= 1)
        {
            int half = size >> 1;
            int step = h / size;
            for (int s = 0; s < h; s += size)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = p.CosH[k * step];
                    double wi = sign * p.SinH[k * step];
                    int a = s + k;
                    int b = a + half;
                    double xr = re[b] * wr - im[b] * wi;
                    double xi = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - xr;
                    im[b] = im[a] - xi;
                    re[a] += xr;
                    im[a] += xi;
                }
            }
        }
    }

    /* Computes numpy.fft.irfft(X, n) into output[outOff .. outOff + n) */
    internal static void IrfftInto(
        int n,
        ReadOnlySpan<double> xr,
        ReadOnlySpan<double> xi,
        int off,
        double[] output,
        int outOff)
    {
        FftPlan p = GetFftPlan(n);
        int h = p.H;
        var zr = new double[h];
        var zi = new double[h];

        for (int k = 0; k < h; k++)
        {
            double ar = xr[off + k];
            double ai = k == 0 ? 0.0 : xi[off + k];
            double br = xr[off + (h - k)];
            double bi = k == 0 ? 0.0 : -xi[off + (h - k)];
            double er = ar + br;
            double ei = ai + bi;
            double dr = ar - br;
            double di = ai - bi;
            double c = p.CosN[k];
            double s = p.SinN[k];
            double orv = dr * c - di * s;
            double oi = dr * s + di * c;
            zr[k] = er - oi;
            zi[k] = ei + orv;
        }

        ComplexFft(p, zr, zi, 1);
        double sc = 1.0 / n;
        for (int k = 0; k < h; k++)
        {
            output[outOff + 2 * k] = zr[k] * sc;
            output[outOff + 2 * k + 1] = zi[k] * sc;
        }
    }

    /* Computes numpy.fft.rfft(x, n) returning n/2 + 1 complex frequency bins */
    internal static (double[] Re, double[] Im) Rfft(int n, ReadOnlySpan<double> x, int xOff)
    {
        FftPlan p = GetFftPlan(n);
        int h = p.H;
        var zr = new double[h];
        var zi = new double[h];

        for (int k = 0; k < h; k++)
        {
            zr[k] = x[xOff + 2 * k];
            zi[k] = x[xOff + 2 * k + 1];
        }

        ComplexFft(p, zr, zi, -1);
        var re = new double[h + 1];
        var im = new double[h + 1];

        for (int k = 0; k <= h; k++)
        {
            int a = k % h;
            int b = (h - k) % h;
            double er = 0.5 * (zr[a] + zr[b]);
            double ei = 0.5 * (zi[a] - zi[b]);
            double orv = 0.5 * (zi[a] + zi[b]);
            double oi = -0.5 * (zr[a] - zr[b]);
            double c = p.CosN[k];
            double s = -p.SinN[k];
            re[k] = er + (orv * c - oi * s);
            im[k] = ei + (orv * s + oi * c);
        }

        return (re, im);
    }

    /* Builds and caches linear-in-mel band interpolation matrix [bands, nFft/2 + 1] */
    internal static double[] GetBandInterpMatrix(int bands, int nFft) =>
        s_bandInterpCache.GetOrAdd((bands, nFft), static key =>
        {
            int b = key.Bands;
            int n = key.NFft;
            int nb = (n >> 1) + 1;
            double[] centres = MelCentres(b, SanoDspWeights.SampleRate / 2.0);
            var mat = new double[b * nb];
            double melMax = 2595.0 * Math.Log10(1.0 + centres[b - 1] / 700.0);

            for (int k = 0; k < nb; k++)
            {
                double freq = (double)k * SanoDspWeights.SampleRate / n;
                double melF = 2595.0 * Math.Log10(1.0 + Math.Max(freq, 0.0) / 700.0);
                double pos = Math.Clamp(melF / melMax * (b - 1), 0.0, b - 1);
                int lo = Math.Min((int)Math.Floor(pos), b - 2);
                double a = pos - lo;
                mat[lo * nb + k] += 1.0 - a;
                mat[(lo + 1) * nb + k] += a;
            }

            return mat;
        });

    /* Builds and caches the minimum-phase response matrix [bands, 513] */
    internal static double[] GetMinPhaseMatrix(int bands) =>
        s_minPhaseCache.GetOrAdd(bands, static b =>
            ComputeMinimumPhase(GetBandInterpMatrix(b, SanoDspWeights.NFft), b));

    /* Computes minimum-phase Hilbert phase spectrum for [rows, 513] log-amplitude rows */
    internal static double[] ComputeMinimumPhase(double[] logAmp, int rows)
    {
        const int nb = SanoDspWeights.NBins;
        const int nFft = SanoDspWeights.NFft;
        var output = new double[rows * nb];
        var cepstrum = new double[nFft];
        var zeros = new double[nb];

        for (int r = 0; r < rows; r++)
        {
            IrfftInto(nFft, logAmp.AsSpan(r * nb, nb), zeros, 0, cepstrum, 0);
            for (int i = nFft / 2 + 1; i < nFft; i++)
                cepstrum[i] = 0.0;
            for (int i = 1; i < nFft / 2; i++)
                cepstrum[i] *= 2.0;

            (_, double[] im) = Rfft(nFft, cepstrum, 0);
            Array.Copy(im, 0, output, r * nb, nb);
        }

        return output;
    }

    /* Computes `n` uniformly mel-spaced centre frequencies up to fMax */
    private static double[] MelCentres(int n, double fMax)
    {
        double mMax = 2595.0 * Math.Log10(1.0 + fMax / 700.0);
        var centres = new double[n];
        int div = n - 1;
        double step = div > 0 ? mMax / div : 0.0;
        for (int i = 0; i < n; i++)
        {
            double m = div > 0 ? (i == n - 1 ? mMax : i * step) : 0.0;
            centres[i] = 700.0 * (Math.Pow(10.0, m / 2595.0) - 1.0);
        }

        return centres;
    }

    /* Evaluates crossfaded harmonic samples from per-frame wrapped wavetables using Catmull-Rom cubic interpolation */
    internal static double[] HarmFromTables(float[] tab, int[] lo, int[] hi, double[] a, double[] phase)
    {
        const int tableSize = SanoDspWeights.TableSize;
        const int w = tableSize + 3;
        const double scale = tableSize / (2.0 * Math.PI);
        int n = phase.Length;
        var output = new double[n];

        for (int s = 0; s < n; s++)
        {
            double x = phase[s] * scale;
            int i = Math.Min((int)x, tableSize - 1);
            float f = (float)(x - i);
            float alpha = (float)a[s];
            float cl = Cubic32(tab, lo[s] * w + i, f);
            float ch = Cubic32(tab, hi[s] * w + i, f);
            output[s] = cl + (ch - cl) * alpha;
        }

        return output;
    }

    /* Catmull-Rom cubic wavetable interpolation in float32 */
    private static float Cubic32(float[] tab, int o, float f)
    {
        float p0 = tab[o];
        float p1 = tab[o + 1];
        float p2 = tab[o + 2];
        float p3 = tab[o + 3];
        float i3 = (3.0f * (p1 - p2) + p3) - p0;
        float i2 = (((2.0f * p0 - 5.0f * p1) + 4.0f * p2) - p3) + f * i3;
        float i1 = (p2 - p0) + f * i2;
        return p1 + (0.5f * f) * i1;
    }

    /* Builds per-sample frame interpolation indices (lo, hi, a) for sample range [n0, n1) */
    internal static (int[] Lo, int[] Hi, double[] A) BuildSampleGrid(int n0, int n1, int t)
    {
        int n = n1 - n0;
        var lo = new int[n];
        var hi = new int[n];
        var a = new double[n];

        for (int s = 0; s < n; s++)
        {
            double pos = (double)(n0 + s) / SanoDspWeights.Hop;
            int l = Math.Min((int)Math.Floor(pos), t - 1);
            lo[s] = l;
            hi[s] = Math.Min(l + 1, t - 1);
            a[s] = Math.Clamp(pos - l, 0.0, 1.0);
        }

        return (lo, hi, a);
    }

    /* Concatenates two double arrays */
    internal static double[] ConcatDoubles(double[] a, double[] b)
    {
        if (a.Length == 0)
            return b;
        if (b.Length == 0)
            return a;

        var combined = new double[a.Length + b.Length];
        Array.Copy(a, 0, combined, 0, a.Length);
        Array.Copy(b, 0, combined, a.Length, b.Length);
        return combined;
    }

    [GeneratedRegex(@"'descr'\s*:\s*'([^']+)'")]
    private static partial Regex NpyDescrRegex();

    [GeneratedRegex(@"'fortran_order'\s*:\s*(True|False)")]
    private static partial Regex NpyFortranRegex();

    [GeneratedRegex(@"'shape'\s*:\s*\(([^)]*)\)")]
    private static partial Regex NpyShapeRegex();
}
