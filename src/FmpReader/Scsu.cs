namespace FmpReader
{
    internal enum ScsuStatus
    {
        Ok,
        Invalid,
        OutputFull,
    }

    // The status a decode ended with and the UTF-8 byte count it wrote.
    internal readonly struct ScsuResult
    {
        internal ScsuResult(ScsuStatus status, int bytesWritten)
        {
            Status = status;
            BytesWritten = bytesWritten;
        }

        public ScsuStatus Status { get; }

        public int BytesWritten { get; }
    }

    internal static class Scsu
    {
        private const byte SQ0 = 0x01;
        private const byte SQ7 = 0x08;
        private const byte SDX = 0x0B;
        private const byte SQU = 0x0E;
        private const byte SCU = 0x0F;
        private const byte SC0 = 0x10;
        private const byte SC7 = 0x17;
        private const byte SD0 = 0x18;
        private const byte SD7 = 0x1F;

        private const byte UC0 = 0xE0;
        private const byte UC7 = 0xE7;
        private const byte UD0 = 0xE8;
        private const byte UD7 = 0xEF;
        private const byte UQU = 0xF0;
        private const byte UDX = 0xF1;

        private const uint ReplacementCharacter = 0xFFFD;

        private static readonly ushort[] StaticWindowOffsets =
        {
            0x0000, // Quoting tags
            0x0080, // Latin-1 Supplement
            0x0100, // Latin Extended-A
            0x0300, // Combining Diacritical Marks
            0x2000, // General Punctuation
            0x2080, // Currency Symbols
            0x2100, // Letterlike Symbols and Number Forms
            0x3000, // CJK Symbols and Punctuation
        };

        private static readonly uint[] DefaultDynamicWindowOffsets =
        {
            0x0080, // Latin-1 Supplement
            0x00C0, // partial Latin-1 Supplement + Latin Extended A
            0x0400, // Cyrillic
            0x0600, // Arabic
            0x0900, // Devanagari
            0x3040, // Hiragana
            0x30A0, // Katakana
            0xFF00, // Fullwidth ASCII
        };

        // Maps an SDn/UDn window byte to its window offset; arms are in C order, reserved bytes 0xA8-0xF8 give 0.
        // BUG(port) B9: x == 0 falls into the second arm and yields 0xAC00 where UTS #6 reserves it.
        internal static ushort OffsetTable(byte x) => x switch
        {
            > 0 and < 0x68 => (ushort)(x * 0x80),
            < 0xA8 => (ushort)(x * 0x80 + 0xAC00),
            0xF9 => 0xC0,
            0xFA => 0x0250,
            0xFB => 0x0370,
            0xFC => 0x0530,
            0xFD => 0x3040,
            0xFE => 0x30A0,
            0xFF => 0xFF60,
            _ => 0,
        };

        internal static uint ExtendedOffset(byte hbyte, byte lbyte) =>
            (uint)(0x10000 + 0x80 * (((hbyte & 0x1F) << 8) + lbyte));

        // Decodes SCSU (UTS #6) from input into dst[dstOffset, dstOffset + dstLen) as UTF-8 with no terminator.
        // fmptoolsCompatible reproduces the C library's text; otherwise 0x00, 0x09, 0x0A, 0x0C and 0x0D decode as themselves, a U+0000 is written, and an unpaired surrogate becomes U+FFFD.
        internal static ScsuResult Decode(ByteSlice input, byte[] dst, int dstOffset, int dstLen, bool fmptoolsCompatible)
        {
            // PERF(port): a caller-owned window table reset per call would avoid this allocation.
            var dynamicWindowOffsets = (uint[])DefaultDynamicWindowOffsets.Clone();

            int src = 0;
            int inBytesLeft = input.Length;
            var output = new Utf8Writer(dst, dstOffset, dstLen);

            byte shift = 0;
            bool unicode = false;
            ushort highSurrogate = 0; // carried across loop iterations
            // A high surrogate was read and no low surrogate has followed it yet.
            bool pendingHigh = false;
            byte activeWindow = 0;
            uint lastU = 0;
            ScsuStatus status = ScsuStatus.Ok;
            while (inBytesLeft != 0 && !output.AtEnd)
            {
                byte c = input[src++];
                inBytesLeft -= 1;
                uint u = 0;
                if (unicode)
                {
                    if (c == UQU)
                    {
                        if (inBytesLeft >= 2)
                        {
                            u = (uint)(input[src++] << 8);
                            u += input[src++];
                            inBytesLeft -= 2;
                        }
                        else { status = ScsuStatus.Invalid; break; }
                    }
                    else if (c >= UC0 && c <= UC7)
                    {
                        activeWindow = (byte)(c - UC0);
                        unicode = false;
                        continue;
                    }
                    else if (c >= UD0 && c <= UD7)
                    {
                        if (inBytesLeft >= 1)
                        {
                            dynamicWindowOffsets[activeWindow = (byte)(c - UD0)] = OffsetTable(input[src++]);
                            inBytesLeft -= 1;
                            unicode = false;
                            continue;
                        }
                        else { status = ScsuStatus.Invalid; break; }
                    }
                    else if (c == UDX)
                    {
                        if (inBytesLeft >= 2)
                        {
                            dynamicWindowOffsets[activeWindow = (byte)((input[src] & 0xE0) >> 5)] =
                                ExtendedOffset(input[src], input[src + 1]);
                            src += 2;
                            inBytesLeft -= 2;
                            unicode = false;
                            continue;
                        }
                        else { status = ScsuStatus.Invalid; break; }
                    }
                    else
                    {
                        if (inBytesLeft >= 1)
                        {
                            u = (uint)((c << 8) + input[src++]);
                            inBytesLeft -= 1;
                        }
                        else { status = ScsuStatus.Invalid; break; }
                    }
                }
                else if (shift != 0)
                {
                    // SQn quotes 0x00-0x7F from static window n and 0x80-0xFF from dynamic window n.
                    int sqWindow = shift - SQ0;
                    if (c < 0x80)
                        u = (uint)(StaticWindowOffsets[sqWindow] + c);
                    else
                        u = dynamicWindowOffsets[sqWindow] + (uint)(c - 0x80);
                    shift = 0;
                }
                else if (c == SCU)
                {
                    unicode = true;
                    continue;
                }
                else if (c == SQU)
                {
                    if (inBytesLeft >= 2)
                    {
                        u = (uint)(input[src++] << 8);
                        u += input[src++];
                        inBytesLeft -= 2;
                    }
                    else { status = ScsuStatus.Invalid; break; }
                }
                else if (c >= SQ0 && c <= SQ7)
                {
                    shift = c;
                    continue;
                }
                else if (c >= SC0 && c <= SC7)
                {
                    activeWindow = (byte)(c - SC0);
                    continue;
                }
                else if (c >= SD0 && c <= SD7)
                {
                    if (inBytesLeft >= 1)
                    {
                        dynamicWindowOffsets[activeWindow = (byte)(c - SD0)] = OffsetTable(input[src++]);
                        inBytesLeft -= 1;
                        continue;
                    }
                    else { status = ScsuStatus.Invalid; break; }
                }
                else if (c == SDX)
                {
                    if (inBytesLeft >= 2)
                    {
                        dynamicWindowOffsets[activeWindow = (byte)((input[src] & 0xE0) >> 5)] =
                            ExtendedOffset(input[src], input[src + 1]);
                        src += 2;
                        inBytesLeft -= 2;
                        continue;
                    }
                    else { status = ScsuStatus.Invalid; break; }
                }
                else if (!fmptoolsCompatible && c < 0x20)
                {
                    // The bytes left below 0x20 are 0x00, 0x09, 0x0A, 0x0C and 0x0D, which decode as themselves.
                    u = c;
                }
                else if (c == 0x09)
                {
                    // BUG(port) B3: tab decodes as a space.
                    u = ' ';
                }
                else if (c == 0x0A && lastU == 0x0D)
                {
                    // BUG(port) B3: lastU is 0x0D only after a CR from SQ0, SQU, Unicode mode or a window with offset 0, so a raw CR LF never lands here.
                    lastU = c;
                    continue;
                }
                else if (c == 0x0A || c == 0x0D)
                {
                    // BUG(port) B3: CR and LF decode as LF.
                    u = '\n';
                }
                else if (c >= 0x20 && c <= 0x7F)
                {
                    // BUG(port) B4: 0x7F passes through with the printable ASCII range, in both modes.
                    u = c;
                }
                else if (c >= 0x80)
                {
                    u = dynamicWindowOffsets[activeWindow] + (uint)(c - 0x80);
                }
                else
                {
                    // BUG(port) B4: 0x00 and 0x0C decode to U+FFFD.
                    u = 0xFFFD;
                }

                // Faithful mode writes U+FFFD for a high surrogate that no low surrogate follows.
                if (!fmptoolsCompatible && pendingHigh && (u < 0xDC00 || u > 0xDFFF))
                {
                    pendingHigh = false;
                    if (!output.TryWrite(ReplacementCharacter)) { status = ScsuStatus.OutputFull; break; }
                }

                // UTF-16 surrogate pair
                if (u >= 0xDC00 && u <= 0xDFFF)
                {
                    // BUG(port) B10: compat mode pairs a lone low surrogate with highSurrogate and drops an unpaired high one; faithful mode writes U+FFFD for each.
                    if (fmptoolsCompatible || pendingHigh)
                        u = 0x10000 + ((uint)highSurrogate << 10) + (u & 0x3FF);
                    else
                        u = 0xFFFD;
                    pendingHigh = false;
                }
                else if (u >= 0xD800 && u <= 0xDBFF)
                {
                    highSurrogate = (ushort)(u & 0x3FF);
                    pendingHigh = true;
                    continue;
                }

                highSurrogate = 0;

                // Compat mode writes nothing for a U+0000 from SQn, SQU, Unicode mode or an offset-0 window, as the C does; faithful mode writes 0x00.
                if ((u > 0 || !fmptoolsCompatible) && !output.TryWrite(u)) { status = ScsuStatus.OutputFull; break; }
                lastU = u;
            }

            // A high surrogate left pending at the end has no low surrogate after it; compat mode drops it, as the C does.
            if (!fmptoolsCompatible && pendingHigh && status != ScsuStatus.OutputFull && !output.TryWrite(ReplacementCharacter))
                status = ScsuStatus.OutputFull;

            return new ScsuResult(status, output.BytesWritten);
        }

        // Writes UTF-8 into dst[offset, offset + length); a one-byte sequence is written with no room check.
        // TODO(port): in faithful mode, once a pending-high U+FFFD fills the room, every following 1-byte character is written past it until a multi-byte character, a U+FFFD or the end of input, and can throw past the array; unreachable from src, pinned by ScsuTests.
        private struct Utf8Writer
        {
            private readonly byte[] _dst;
            private readonly int _start;
            private readonly int _end;
            private int _position;

            internal Utf8Writer(byte[] dst, int offset, int length)
            {
                _dst = dst;
                _start = offset;
                _end = offset + length;
                _position = offset;
            }

            // True when the bytes written equal length exactly.
            internal bool AtEnd => _position == _end;

            internal int BytesWritten => _position - _start;

            // Writes u as UTF-8; a two- to four-byte sequence that needs more bytes than are left writes nothing and returns false.
            internal bool TryWrite(uint u)
            {
                int left = _end - _position;
                if (u >= 0x10000)
                {
                    if (left < 4)
                        return false;
                    _dst[_position++] = (byte)(0xF0 | ((u & 0x1C0000) >> 18));
                    _dst[_position++] = (byte)(0x80 | ((u & 0x03F000) >> 12));
                    _dst[_position++] = (byte)(0x80 | ((u & 0x000FC0) >> 6));
                    _dst[_position++] = (byte)(0x80 | (u & 0x00003F));
                }
                else if (u >= 0x0800)
                {
                    if (left < 3)
                        return false;
                    _dst[_position++] = (byte)(0xE0 | ((u & 0xF000) >> 12));
                    _dst[_position++] = (byte)(0x80 | ((u & 0x0FC0) >> 6));
                    _dst[_position++] = (byte)(0x80 | (u & 0x003F));
                }
                else if (u >= 0x0080)
                {
                    if (left < 2)
                        return false;
                    _dst[_position++] = (byte)(0xC0 | ((u & 0x07C0) >> 6));
                    _dst[_position++] = (byte)(0x80 | (u & 0x003F));
                }
                else
                {
                    _dst[_position++] = (byte)(u & 0x7F);
                }
                return true;
            }
        }
    }
}
