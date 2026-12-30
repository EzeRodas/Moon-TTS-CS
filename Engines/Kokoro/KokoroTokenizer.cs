namespace MoonTTS.Engine.Kokoro;

/* File Structure:
        - MaxInnerTokens : int
        - Tokenize(string phonemes, bool isZhV11) : long[]
        - ChunkTokens(ReadOnlySpan<long> innerTokens, int maxTokens) : List<long[]>
        - FindSplitIndex(ReadOnlySpan<long> window) : int
        - FrameWithBoundaryZeros(ReadOnlySpan<long> slice) : long[]
        - BuildZhV11Vocab() : Dictionary<char, int>
*/

/* Exact Kokoro v1.0 IPA and v1.1-zh Zhuyin tokenizer with boundary-aware chunking up to 510 phoneme tokens */
public static class KokoroTokenizer
{
    public const int MaxInnerTokens = 510;
    private const long SpaceToken = 16;

    /* Exact Kokoro v1.0 character-to-token-ID vocabulary */
    public static readonly IReadOnlyDictionary<char, int> BaseVocab = new Dictionary<char, int>
    {
        ['$'] = 0, [';'] = 1, [':'] = 2, [','] = 3, ['.'] = 4, ['!'] = 5, ['?'] = 6,
        ['¡'] = 7, ['¿'] = 8, ['—'] = 9, ['…'] = 10, ['"'] = 11, ['('] = 12, [')'] = 13,
        ['“'] = 14, ['”'] = 15, [' '] = 16, ['\u0303'] = 17, ['ʣ'] = 18, ['ʥ'] = 19,
        ['ʦ'] = 20, ['ʨ'] = 21, ['ᵝ'] = 22, ['ꭧ'] = 23, ['A'] = 24, ['I'] = 25,
        ['O'] = 31, ['Q'] = 33, ['S'] = 35, ['T'] = 36, ['W'] = 39, ['Y'] = 41,
        ['ᵊ'] = 42, ['a'] = 43, ['b'] = 44, ['c'] = 45, ['d'] = 46, ['e'] = 47,
        ['f'] = 48, ['h'] = 50, ['i'] = 51, ['j'] = 52, ['k'] = 53, ['l'] = 54,
        ['m'] = 55, ['n'] = 56, ['o'] = 57, ['p'] = 58, ['q'] = 59, ['r'] = 60,
        ['s'] = 61, ['t'] = 62, ['u'] = 63, ['v'] = 64, ['w'] = 65, ['x'] = 66,
        ['y'] = 67, ['z'] = 68, ['ɑ'] = 69, ['ɐ'] = 70, ['ɒ'] = 71, ['æ'] = 72,
        ['β'] = 75, ['ɔ'] = 76, ['ɕ'] = 77, ['ç'] = 78, ['ɖ'] = 80, ['ð'] = 81,
        ['ʤ'] = 82, ['ə'] = 83, ['ɚ'] = 85, ['ɛ'] = 86, ['ɜ'] = 87, ['ɟ'] = 90,
        ['ɡ'] = 92, ['ɥ'] = 99, ['ɨ'] = 101, ['ɪ'] = 102, ['ʝ'] = 103, ['ɯ'] = 110,
        ['ɰ'] = 111, ['ŋ'] = 112, ['ɳ'] = 113, ['ɲ'] = 114, ['ɴ'] = 115, ['ø'] = 116,
        ['ɸ'] = 118, ['θ'] = 119, ['œ'] = 120, ['ɹ'] = 123, ['ɾ'] = 125, ['ɻ'] = 126,
        ['ʁ'] = 128, ['ɽ'] = 129, ['ʂ'] = 130, ['ʃ'] = 131, ['ʈ'] = 132, ['ʧ'] = 133,
        ['ʊ'] = 135, ['ʋ'] = 136, ['ʌ'] = 138, ['ɣ'] = 139, ['ɤ'] = 140, ['χ'] = 142,
        ['ʎ'] = 143, ['ʒ'] = 147, ['ʔ'] = 148, ['ˈ'] = 156, ['ˌ'] = 157, ['ː'] = 158,
        ['ʰ'] = 162, ['ʲ'] = 164, ['↓'] = 169, ['→'] = 171, ['↗'] = 172, ['↘'] = 173,
        ['ᵻ'] = 177
    };

    /* Exact Kokoro v1.1-zh vocabulary extending BaseVocab with Zhuyin symbols, Hanzi finals, and tones 1-5 */
    public static readonly IReadOnlyDictionary<char, int> ZhV11Vocab = BuildZhV11Vocab();

    /* Preferred sentence and clause punctuation tokens used when splitting long inputs */
    private static readonly HashSet<long> s_strongBreaks = [4, 5, 6, 10, 9]; /* . ! ? … — */
    private static readonly HashSet<long> s_clauseBreaks = [1, 2, 3];        /* ; : , */

    /* Converts a phoneme string into unpadded token IDs, silently dropping characters outside the target vocabulary */
    public static long[] Tokenize(string phonemes, bool isZhV11)
    {
        if (string.IsNullOrEmpty(phonemes))
            return [];

        IReadOnlyDictionary<char, int> vocab = isZhV11 ? ZhV11Vocab : BaseVocab;
        var ids = new List<long>(phonemes.Length);
        foreach (char ch in phonemes)
        {
            if (vocab.TryGetValue(ch, out int id))
                ids.Add(id);
        }

        return ids.ToArray();
    }

    /* Splits unpadded phoneme tokens into [0, ...slice, 0] chunks with slice length <= maxTokens */
    public static List<long[]> ChunkTokens(ReadOnlySpan<long> innerTokens, int maxTokens = MaxInnerTokens)
    {
        int limit = Math.Clamp(maxTokens, 1, MaxInnerTokens);
        var chunks = new List<long[]>();
        if (innerTokens.IsEmpty)
            return chunks;

        int offset = 0;
        while (offset < innerTokens.Length)
        {
            int remaining = innerTokens.Length - offset;
            if (remaining <= limit)
            {
                chunks.Add(FrameWithBoundaryZeros(innerTokens.Slice(offset, remaining)));
                break;
            }

            ReadOnlySpan<long> window = innerTokens.Slice(offset, limit);
            int splitLen = FindSplitIndex(window);
            chunks.Add(FrameWithBoundaryZeros(window.Slice(0, splitLen)));
            offset += splitLen;

            while (offset < innerTokens.Length && innerTokens[offset] == SpaceToken)
                offset++;
        }

        return chunks;
    }

    /* Selects the rightmost strong punctuation, clause punctuation, or space boundary inside window */
    private static int FindSplitIndex(ReadOnlySpan<long> window)
    {
        int minPreferred = window.Length / 3;
        for (int i = window.Length - 1; i >= minPreferred; i--)
        {
            if (s_strongBreaks.Contains(window[i]))
                return i + 1;
        }

        for (int i = window.Length - 1; i >= minPreferred; i--)
        {
            if (s_clauseBreaks.Contains(window[i]))
                return i + 1;
        }

        for (int i = window.Length - 1; i >= minPreferred; i--)
        {
            if (window[i] == SpaceToken)
                return i;
        }

        return window.Length;
    }

    /* Wraps a phoneme token slice with the leading and trailing 0 pad tokens expected by Kokoro ONNX models */
    private static long[] FrameWithBoundaryZeros(ReadOnlySpan<long> slice)
    {
        long[] framed = new long[slice.Length + 2];
        framed[0] = 0;
        slice.CopyTo(framed.AsSpan(1));
        framed[^1] = 0;
        return framed;
    }

    /* Merges v1.1-zh Zhuyin, tone, and Hanzi token overrides onto a copy of BaseVocab */
    private static Dictionary<char, int> BuildZhV11Vocab()
    {
        var vocab = new Dictionary<char, int>((Dictionary<char, int>)BaseVocab)
        {
            ['/'] = 7, ['ㄓ'] = 23, ['ㄅ'] = 30, ['ㄆ'] = 32, ['R'] = 34, ['ㄇ'] = 37,
            ['ㄈ'] = 38, ['ㄉ'] = 40, ['ㄊ'] = 49, ['ㄋ'] = 73, ['ㄌ'] = 74, ['ㄍ'] = 79,
            ['ㄎ'] = 84, ['ㄦ'] = 85, ['ㄏ'] = 88, ['ㄐ'] = 89, ['ㄑ'] = 91, ['ㄒ'] = 93,
            ['ㄔ'] = 94, ['ㄕ'] = 95, ['ㄗ'] = 96, ['ㄘ'] = 97, ['ㄙ'] = 98, ['月'] = 99,
            ['ㄚ'] = 100, ['ㄛ'] = 104, ['ㄝ'] = 105, ['ㄞ'] = 106, ['ㄟ'] = 107, ['ㄠ'] = 108,
            ['ㄡ'] = 109, ['ㄢ'] = 117, ['ㄣ'] = 121, ['ㄤ'] = 122, ['ㄥ'] = 124, ['ㄖ'] = 126,
            ['ㄧ'] = 127, ['ㄨ'] = 134, ['ㄩ'] = 137, ['ㄜ'] = 140, ['ㄭ'] = 141, ['十'] = 144,
            ['压'] = 145, ['言'] = 146, ['阳'] = 149, ['要'] = 150, ['阴'] = 151, ['应'] = 152,
            ['用'] = 153, ['又'] = 154, ['中'] = 155, ['穵'] = 159, ['外'] = 160, ['万'] = 161,
            ['王'] = 163, ['为'] = 165, ['文'] = 166, ['瓮'] = 167, ['我'] = 168, ['3'] = 169,
            ['5'] = 170, ['1'] = 171, ['2'] = 172, ['4'] = 173, ['元'] = 175, ['云'] = 176
        };
        return vocab;
    }
}
