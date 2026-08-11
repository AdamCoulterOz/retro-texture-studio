// LZX decompression, written against Microsoft's LZX/CAB format description and the semantics
// of libmspack's lzxd.c (Stuart Caie, LGPL-2.1-or-later, which GPL-2.0-or-later may absorb).
//
// Deliberately NOT derived from MonoGame's LzxDecoder.cs: that file is Ms-PL, which is not
// GPL-compatible, and it is the obvious thing to reach for here. This is the one note in the
// file that will stop someone "simplifying" it by pasting that version in.
//
// Huffman decoding here is the canonical count/first-code walk rather than libmspack's lookup
// tables. It costs a loop iteration per code bit, which no profile has yet objected to, and it
// is short enough to check by eye — the whole Stardew plugin sits on this being exactly right.
namespace TextureStudio.Core.Formats;

/// <summary>Decompresses the LZX variant XNA's content pipeline writes: a 64 KB window, no CAB
/// framing, and one call per container chunk.
///
/// A decoder instance is a <i>stream</i>, not a function. The window, the three repeated match
/// offsets and the Huffman code lengths all carry across chunks — the code lengths are delta
/// coded against the previous block's, so decoding a chunk out of order or with a fresh decoder
/// produces plausible-looking garbage rather than an error. One instance per file, used in
/// order, is the only correct way to drive it.</summary>
public sealed class LzxDecoder
{
    private const int MinMatch = 2;
    private const int NumChars = 256;

    private const int BlockVerbatim = 1;
    private const int BlockAligned = 2;
    private const int BlockUncompressed = 3;

    private const int PretreeElements = 20;
    private const int AlignedElements = 8;
    private const int NumPrimaryLengths = 7;
    private const int NumSecondaryLengths = 249;

    private const int MaintreeMaxSymbols = NumChars + 50 * 8;
    private const int LengthMaxSymbols = NumSecondaryLengths + 1;

    /// <summary>Extra bits per position slot, and the base offset each slot starts at. Built
    /// once here rather than written out, because the two tables have to agree and a typo in a
    /// 51-entry literal is invisible.</summary>
    private static readonly byte[] ExtraBits = BuildExtraBits();

    private static readonly uint[] PositionBase = BuildPositionBase();

    private readonly byte[] _window;
    private readonly uint _windowSize;
    private readonly int _positionSlots;

    private uint _windowPosition;
    private uint _r0 = 1, _r1 = 1, _r2 = 1;

    private int _blockType;
    private uint _blockRemaining;

    private bool _headerRead;
    private int _intelFileSize;
    private int _framesDone;
    private long _outputPosition;

    // Code lengths persist across blocks: each block's pretree encodes a delta against these.
    private readonly byte[] _maintreeLengths = new byte[MaintreeMaxSymbols];
    private readonly byte[] _lengthLengths = new byte[LengthMaxSymbols];
    private readonly byte[] _alignedLengths = new byte[AlignedElements];

    private Huffman? _maintree;
    private Huffman? _lengthTree;
    private Huffman? _alignedTree;

    private byte[] _input = [];
    private int _inputPosition;
    private int _inputEnd;
    private uint _bitBuffer;
    private int _bitsLeft;

    /// <param name="windowBits">Log2 of the window size. XNA always writes 16 (64 KB); the
    /// format allows 15..21 and this handles all of them, because the cost is two lines.</param>
    public LzxDecoder(int windowBits = 16)
    {
        if (windowBits is < 15 or > 21)
        {
            throw new ArgumentOutOfRangeException(nameof(windowBits), windowBits, "LZX windows are 2^15..2^21.");
        }
        _windowSize = 1u << windowBits;
        _window = new byte[_windowSize];
        _positionSlots = windowBits switch { 20 => 42, 21 => 50, _ => windowBits << 1 };
        // An unset window must not read as valid match data. libmspack fills with 0xDC for the
        // same reason; the value is arbitrary, the filling is not.
        Array.Fill(_window, (byte)0xDC);
    }

    /// <summary>Decompress exactly <paramref name="outputLength"/> bytes of the next frame.
    /// Chunks must be fed in file order — see the class note on why.</summary>
    public void Decompress(
        byte[] input, int inputOffset, int inputLength, byte[] output, int outputOffset, int outputLength)
    {
        _input = input;
        _inputPosition = inputOffset;
        _inputEnd = inputOffset + inputLength;
        // Each container chunk is its own bitstream, byte-aligned at the start. Only the block
        // state above survives between them.
        _bitBuffer = 0;
        _bitsLeft = 0;

        if (!_headerRead)
        {
            _headerRead = true;
            // One flag bit, then a 32-bit file size in two 16-bit halves when it is set. XNA
            // writes 0 here, so the E8 pass below is normally dead code — but a stream that did
            // set it would decode to silent nonsense without it.
            if (ReadBits(1) != 0)
            {
                _intelFileSize = (int)((ReadBits(16) << 16) | ReadBits(16));
            }
        }

        var frameStart = _outputPosition;
        var todo = (uint)outputLength;
        while (todo > 0)
        {
            if (_blockRemaining == 0)
            {
                ReadBlockHeader();
            }

            var count = Math.Min(todo, _blockRemaining);
            switch (_blockType)
            {
                case BlockVerbatim:
                case BlockAligned:
                    count = DecodeCompressed(count, _blockType == BlockAligned);
                    break;
                case BlockUncompressed:
                    count = DecodeUncompressed(count);
                    break;
                default:
                    throw new InvalidDataException($"LZX block type {_blockType} is not a known type.");
            }
            _blockRemaining -= count;
            todo -= count;
        }

        CopyOut(output, outputOffset, outputLength);
        _outputPosition += outputLength;

        // E8 translation is per frame, keyed on the frame's offset in the output stream, and the
        // format stops applying it after 32768 frames.
        if (_intelFileSize != 0 && _framesDone < 32768 && outputLength > 10)
        {
            UndoE8(output, outputOffset, outputLength, frameStart, _intelFileSize);
        }
        _framesDone++;
    }

    private void ReadBlockHeader()
    {
        // An aligned-offset block realigns the bitstream to a byte boundary first.
        if (_blockType == BlockUncompressed && (_blockRemaining & 1) != 0)
        {
            _inputPosition++;
        }

        _blockType = (int)ReadBits(3);
        _blockRemaining = (ReadBits(16) << 8) | ReadBits(8);

        switch (_blockType)
        {
            case BlockAligned:
                for (var i = 0; i < AlignedElements; i++)
                {
                    _alignedLengths[i] = (byte)ReadBits(3);
                }
                _alignedTree = new Huffman(_alignedLengths, AlignedElements);
                goto case BlockVerbatim;

            case BlockVerbatim:
                ReadLengths(_maintreeLengths, 0, NumChars);
                ReadLengths(_maintreeLengths, NumChars, NumChars + _positionSlots * 8);
                _maintree = new Huffman(_maintreeLengths, NumChars + _positionSlots * 8);
                ReadLengths(_lengthLengths, 0, NumSecondaryLengths);
                _lengthTree = new Huffman(_lengthLengths, NumSecondaryLengths);
                break;

            case BlockUncompressed:
                // Byte-align, then read R0..R2 as raw little-endian words.
                AlignToByte();
                _r0 = ReadRawUInt32();
                _r1 = ReadRawUInt32();
                _r2 = ReadRawUInt32();
                break;

            default:
                throw new InvalidDataException($"LZX block type {_blockType} is not a known type.");
        }
    }

    /// <summary>Read one tree's code lengths, delta coded against what is already in
    /// <paramref name="lengths"/> — which is why the arrays are fields and not locals.</summary>
    private void ReadLengths(byte[] lengths, int start, int end)
    {
        Span<byte> pretreeLengths = stackalloc byte[PretreeElements];
        for (var i = 0; i < PretreeElements; i++)
        {
            pretreeLengths[i] = (byte)ReadBits(4);
        }
        var pretree = new Huffman(pretreeLengths, PretreeElements);

        for (var i = start; i < end;)
        {
            var symbol = pretree.Decode(this);
            switch (symbol)
            {
                case 17: // a run of zeros, 4..19
                    {
                        var run = ReadBits(4) + 4;
                        for (var n = 0; n < run && i < end; n++)
                        {
                            lengths[i++] = 0;
                        }
                        break;
                    }
                case 18: // a longer run of zeros, 20..51
                    {
                        var run = ReadBits(5) + 20;
                        for (var n = 0; n < run && i < end; n++)
                        {
                            lengths[i++] = 0;
                        }
                        break;
                    }
                case 19: // a run of one repeated delta, 4..5
                    {
                        var run = ReadBits(1) + 4;
                        var value = Delta(lengths[i], pretree.Decode(this));
                        for (var n = 0; n < run && i < end; n++)
                        {
                            lengths[i++] = value;
                        }
                        break;
                    }
                default: // 0..16: a single delta
                    lengths[i] = Delta(lengths[i], symbol);
                    i++;
                    break;
            }
        }
    }

    /// <summary>Lengths are stored as (previous - new) mod 17, so the common "unchanged" case
    /// costs the symbol 0.</summary>
    private static byte Delta(byte previous, int symbol)
    {
        var value = previous - symbol;
        return (byte)(value < 0 ? value + 17 : value);
    }

    private uint DecodeCompressed(uint count, bool aligned)
    {
        var main = _maintree ?? throw new InvalidDataException("LZX block used a main tree it never defined.");
        var done = 0u;
        while (done < count)
        {
            var symbol = main.Decode(this);
            if (symbol < NumChars)
            {
                _window[_windowPosition++] = (byte)symbol;
                if (_windowPosition == _windowSize)
                {
                    _windowPosition = 0;
                }
                done++;
                continue;
            }

            symbol -= NumChars;
            var lengthFooter = symbol % 8;
            var positionSlot = symbol / 8;

            var matchLength = (uint)lengthFooter + MinMatch;
            if (lengthFooter == NumPrimaryLengths)
            {
                var tree = _lengthTree ?? throw new InvalidDataException("LZX block used a length tree it never defined.");
                matchLength += (uint)tree.Decode(this);
            }

            uint matchOffset;
            switch (positionSlot)
            {
                case 0:
                    matchOffset = _r0;
                    break;
                case 1:
                    matchOffset = _r1;
                    (_r0, _r1) = (_r1, _r0);
                    break;
                case 2:
                    matchOffset = _r2;
                    (_r0, _r2) = (_r2, _r0);
                    break;
                default:
                    {
                        var extra = ExtraBits[positionSlot];
                        uint verbatimBits;
                        if (aligned && extra >= 3)
                        {
                            // Aligned blocks split the offset: the high bits are raw, the low
                            // three come from the aligned tree.
                            verbatimBits = ReadBits(extra - 3) << 3;
                            var alignedTree = _alignedTree
                                ?? throw new InvalidDataException("LZX aligned block used an aligned tree it never defined.");
                            verbatimBits |= (uint)alignedTree.Decode(this);
                        }
                        else
                        {
                            verbatimBits = ReadBits(extra);
                        }
                        matchOffset = PositionBase[positionSlot] - 2 + verbatimBits;
                        _r2 = _r1;
                        _r1 = _r0;
                        _r0 = matchOffset;
                        break;
                    }
            }

            if (matchLength > count - done)
            {
                // A match may legitimately overrun the caller's frame only if the block says so;
                // anything else means the stream and our state have diverged.
                throw new InvalidDataException("LZX match ran past the end of the frame.");
            }
            CopyMatch(matchOffset, matchLength);
            done += matchLength;
        }
        return done;
    }

    private void CopyMatch(uint offset, uint length)
    {
        if (offset > _windowSize)
        {
            throw new InvalidDataException("LZX match offset points outside the window.");
        }
        var source = _windowPosition >= offset
            ? _windowPosition - offset
            : _windowPosition + _windowSize - offset;
        for (var i = 0u; i < length; i++)
        {
            _window[_windowPosition++] = _window[source++];
            if (source == _windowSize)
            {
                source = 0;
            }
            if (_windowPosition == _windowSize)
            {
                _windowPosition = 0;
            }
        }
    }

    private uint DecodeUncompressed(uint count)
    {
        for (var i = 0u; i < count; i++)
        {
            if (_inputPosition >= _inputEnd)
            {
                throw new InvalidDataException("LZX uncompressed block ran past the end of the chunk.");
            }
            _window[_windowPosition++] = _input[_inputPosition++];
            if (_windowPosition == _windowSize)
            {
                _windowPosition = 0;
            }
        }
        return count;
    }

    /// <summary>The frame we just decoded is the last <paramref name="length"/> bytes written to
    /// the window, which may have wrapped.</summary>
    private void CopyOut(byte[] output, int offset, int length)
    {
        var end = _windowPosition == 0 ? _windowSize : _windowPosition;
        if (end >= (uint)length)
        {
            Array.Copy(_window, (int)(end - length), output, offset, length);
        }
        else
        {
            var tail = (int)end;
            var head = length - tail;
            Array.Copy(_window, (int)(_windowSize - head), output, offset, head);
            Array.Copy(_window, 0, output, offset + head, tail);
        }
    }

    /// <summary>Undo the encoder's x86 call-target rewriting for one frame.</summary>
    private static void UndoE8(byte[] data, int offset, int length, long framePosition, int fileSize)
    {
        for (var i = 0; i < length - 10; i++)
        {
            if (data[offset + i] != 0xE8)
            {
                continue;
            }
            var at = offset + i + 1;
            var absolute = data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24);
            var current = (int)(framePosition + i);
            if (absolute >= -current && absolute < fileSize)
            {
                var relative = absolute >= 0 ? absolute - current : absolute + fileSize;
                data[at] = (byte)relative;
                data[at + 1] = (byte)(relative >> 8);
                data[at + 2] = (byte)(relative >> 16);
                data[at + 3] = (byte)(relative >> 24);
            }
            i += 4;
        }
    }

    private void AlignToByte()
    {
        // Drop whatever partial byte the bit reader is holding, then rewind the input to match:
        // the buffered whole bytes have not been consumed by the stream, only by us.
        var wholeBytes = _bitsLeft >> 3;
        _inputPosition -= wholeBytes;
        _bitBuffer = 0;
        _bitsLeft = 0;
    }

    private uint ReadRawUInt32()
    {
        if (_inputPosition + 4 > _inputEnd)
        {
            throw new InvalidDataException("LZX uncompressed block header ran past the end of the chunk.");
        }
        var value = (uint)(_input[_inputPosition]
            | (_input[_inputPosition + 1] << 8)
            | (_input[_inputPosition + 2] << 16)
            | (_input[_inputPosition + 3] << 24));
        _inputPosition += 4;
        return value;
    }

    // --- bit reader: 16-bit little-endian words, consumed most-significant bit first ---

    private void EnsureBits(int n)
    {
        while (_bitsLeft < n)
        {
            uint low = _inputPosition < _inputEnd ? _input[_inputPosition++] : 0u;
            uint high = _inputPosition < _inputEnd ? _input[_inputPosition++] : 0u;
            _bitBuffer |= ((high << 8) | low) << (32 - _bitsLeft - 16);
            _bitsLeft += 16;
        }
    }

    private uint ReadBits(int n)
    {
        if (n == 0)
        {
            return 0;
        }
        EnsureBits(n);
        var value = _bitBuffer >> (32 - n);
        _bitBuffer <<= n;
        _bitsLeft -= n;
        return value;
    }

    internal int ReadBit()
    {
        EnsureBits(1);
        var value = (int)(_bitBuffer >> 31);
        _bitBuffer <<= 1;
        _bitsLeft--;
        return value;
    }

    private static byte[] BuildExtraBits()
    {
        var bits = new byte[51];
        for (int i = 2, j = 0; i < 51; i += 2)
        {
            bits[i] = bits[Math.Min(i + 1, 50)] = (byte)j;
            if (j < 17)
            {
                j++;
            }
        }
        return bits;
    }

    private static uint[] BuildPositionBase()
    {
        var bases = new uint[51];
        var extra = ExtraBits;
        for (int i = 0, j = 0; i < 51; i++)
        {
            bases[i] = (uint)j;
            j += 1 << extra[i];
        }
        return bases;
    }

    /// <summary>A canonical Huffman decoder built from code lengths.
    ///
    /// Decoding walks one bit at a time, comparing the accumulated code against the first code
    /// of each length — the textbook counts method. Slower than a lookup table per symbol, and
    /// far easier to be sure of.</summary>
    private sealed class Huffman
    {
        private const int MaxLength = 16;

        private readonly int[] _count = new int[MaxLength + 1];
        private readonly int[] _firstCode = new int[MaxLength + 1];
        private readonly int[] _firstIndex = new int[MaxLength + 1];
        private readonly int[] _symbols;

        public Huffman(ReadOnlySpan<byte> lengths, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var length = lengths[i];
                if (length > MaxLength)
                {
                    throw new InvalidDataException($"LZX code length {length} exceeds {MaxLength} bits.");
                }
                if (length > 0)
                {
                    _count[length]++;
                }
            }

            var total = 0;
            var code = 0;
            for (var length = 1; length <= MaxLength; length++)
            {
                _firstCode[length] = code;
                _firstIndex[length] = total;
                total += _count[length];
                code = (code + _count[length]) << 1;
            }

            _symbols = new int[total];
            Span<int> next = stackalloc int[MaxLength + 1];
            for (var length = 1; length <= MaxLength; length++)
            {
                next[length] = _firstIndex[length];
            }
            for (var i = 0; i < count; i++)
            {
                var length = lengths[i];
                if (length > 0)
                {
                    _symbols[next[length]++] = i;
                }
            }
        }

        public int Decode(LzxDecoder reader)
        {
            var code = 0;
            for (var length = 1; length <= MaxLength; length++)
            {
                code = (code << 1) | reader.ReadBit();
                var index = code - _firstCode[length];
                if (index < _count[length])
                {
                    return _symbols[_firstIndex[length] + index];
                }
            }
            throw new InvalidDataException("LZX bitstream held no valid Huffman code.");
        }
    }
}
