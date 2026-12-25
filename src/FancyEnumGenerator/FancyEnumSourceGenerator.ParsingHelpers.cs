namespace FancyEnumGenerator;

public sealed partial class FancyEnumSourceGenerator
{
    /// <summary>
    /// The file every parser in an assembly shares. Its text never varies, except that the packing methods come one per
    /// width. The usings are inside the namespace so that no type of the consumer's, even in the global namespace, can
    /// come before them.
    /// </summary>
    private static string EmitParserHelpers()
    {
        var writer = new CodeWriter(FancyEnumNewFile);
        writer.AppendTemplate(ParsingHelpersStart);
        for (var width = 1; width <= 8; width++)
        {
            writer.AppendTemplate(PackTextMethod(width));
            writer.AppendTemplate(PackUtf8Method(width));
        }
        writer.AppendTemplate(ParsingHelpersEnd);
        return writer.AsString();
    }

    private const string ParsingHelpersStart = """
        namespace FancyEnumGenerator.Generated;
        using global::System;
        using global::System.Buffers.Binary;
        using global::System.Runtime.CompilerServices;
        using global::System.Runtime.InteropServices;
        #if NET8_0_OR_GREATER
        using global::System.Runtime.Intrinsics;
        #endif

        // Shared by every FancyEnum parser in this assembly. The parsers switch on the input's length, then on its first
        // 8 characters (or UTF-8 bytes) packed one byte each into a ulong, against constants the generator computed the same
        // way; the rest of the input is packed and compared 8 characters at a time. Packing is ASCII-only.
        internal static class FancyEnumParsingHelpers {
            // What PackAscii returns for text with a non-ASCII character. Every packed token's bytes are below 0x80, so
            // nothing matches it: under OrdinalIgnoreCase, a non-ASCII character never equals an ASCII one anyway.
            internal const ulong NonAscii = ulong.MaxValue;

            // Upper-cases eight packed ASCII bytes at once, without branching (the SWAR technique the BCL's own ASCII
            // helpers use). Adding 0x1F sets a byte's high bit iff it's >= 'a'; adding 0x05 sets it iff it's > 'z'.
            // Their XOR marks exactly 'a' to 'z', and that mark shifted down to 0x20 clears the lower-case bit. A
            // byte that isn't ASCII can carry into the next one, but only 0x20 bits ever change, so it stays 0x80 or more
            // and the result still matches no token. (Unchecked, for projects that build with overflow checks on.)
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static ulong UpperAscii(ulong packed) {
                return packed ^ ((unchecked((packed + 0x1F1F1F1F1F1F1F1FUL) ^ (packed + 0x0505050505050505UL)) & 0x8080808080808080UL) >> 2);
            }

            // PackAscii1 to PackAscii8: pack that many characters (or UTF-8 bytes) starting at `offset`, one byte each,
            // first character in the lowest byte, upper-cased if `ignoreCase`. One method per width, each with exactly the
            // reads it needs and no branching on the width, so each is small enough for the JIT to inline at every call,
            // even in a parser with hundreds of them (one general method blew the JIT's per-method inlining budget).
            // Narrowing a non-ASCII character would drop its high byte and could fake a match, so text with one returns
            // NonAscii instead. UTF-8 bytes >= 0x80 are kept as they are: no packed token has one, so they can't match.
        """;

    /// <summary>Packs text: the widest load that fits, then a second one ending at the last character if that left any. Where the two overlap they put the same characters in the same bytes, so OR joins them.</summary>
    private static string PackTextMethod(int width)
    {
        var body = width switch
        {
            1 => """
                            if (chars[0] > 0x7F) {
                                return NonAscii;
                            }
                            var packed = (ulong)chars[0];
                """,
            2 => """
                            // Two characters per load. Each char must be below 0x80; a shift and mask then squeezes the low bytes together.
                            var head = MemoryMarshal.Read<uint>(MemoryMarshal.AsBytes(chars));
                            if ((head & 0xFF80FF80U) != 0) {
                                return NonAscii;
                            }
                            var packed = (ulong)((head | (head >> 8)) & 0xFFFFU);
                """,
            3 => """
                            // Two characters per load, the second overlapping the first. Each char must be below 0x80; a shift and mask then squeezes the low bytes together.
                            var head = MemoryMarshal.Read<uint>(MemoryMarshal.AsBytes(chars));
                            var tail = MemoryMarshal.Read<uint>(MemoryMarshal.AsBytes(chars.Slice(1)));
                            if (((head | tail) & 0xFF80FF80U) != 0) {
                                return NonAscii;
                            }
                            var packed = (ulong)((head | (head >> 8)) & 0xFFFFU) | ((ulong)((tail | (tail >> 8)) & 0xFFFFU) << 8);
                """,
            4 => """
                            // Four characters per load. Each char must be below 0x80; two shift-and-mask steps then squeeze the low bytes together.
                            var head = MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(chars));
                            if ((head & 0xFF80FF80FF80FF80UL) != 0) {
                                return NonAscii;
                            }
                            head = (head | (head >> 8)) & 0x0000FFFF0000FFFFUL;
                            var packed = ((head | (head >> 16)) & 0xFFFFFFFFUL);
                """,
            _ => Code($$"""
                            // Four characters per load{{(width < 8 ? ", the second overlapping the first" : "")}}. Each char must be below 0x80; two shift-and-mask steps then squeeze the low bytes together.
                            var head = MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(chars));
                            var tail = MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(chars.Slice({{width - 4}})));
                            if (((head | tail) & 0xFF80FF80FF80FF80UL) != 0) {
                                return NonAscii;
                            }
                            head = (head | (head >> 8)) & 0x0000FFFF0000FFFFUL;
                            tail = (tail | (tail >> 8)) & 0x0000FFFF0000FFFFUL;
                            var packed = ((head | (head >> 16)) & 0xFFFFFFFFUL) | (((tail | (tail >> 16)) & 0xFFFFFFFFUL) << {{(width - 4) * 8}});
                """),
        };
        var vectorized = width == 8 ? "\n" + """
                    #if NET10_0_OR_GREATER
                    if (BitConverter.IsLittleEndian) {
                        // One 16-byte load, narrowed with saturation: a non-ASCII char becomes a byte of 0x80 or more, which no
                        // packed token has, so it needs no check of its own.
                        var saturated = Vector128.NarrowWithSaturation(Vector128.Create(MemoryMarshal.Cast<char, ushort>(chars)), Vector128<ushort>.Zero);
                        var narrow = Vector128.ToScalar(Vector128.AsUInt64(saturated));
                        return ignoreCase ? UpperAscii(narrow) : narrow;
                    }
                    #elif NET8_0_OR_GREATER
                    if (BitConverter.IsLittleEndian) {
                        // One 16-byte load, an ASCII check, and a narrowing of each char to its low byte.
                        var vector = Vector128.Create(MemoryMarshal.Cast<char, ushort>(chars));
                        if (Vector128.GreaterThanAny(vector, Vector128.Create((ushort)0x7F))) {
                            return NonAscii;
                        }
                        var narrowed = Vector128.ToScalar(Vector128.AsUInt64(Vector128.Narrow(vector, vector)));
                        return ignoreCase ? UpperAscii(narrowed) : narrowed;
                    }
                    #endif
            """ : "";
        return Code($$"""
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                internal static ulong PackAscii{{width}}(ReadOnlySpan<char> value, int offset, bool ignoreCase) {
                    var chars = value.Slice(offset, {{width}});{{vectorized}}
                    if (BitConverter.IsLittleEndian) {
            {{body}}
                        return ignoreCase ? UpperAscii(packed) : packed;
                    }
                    return PackAsciiPortable(chars, ignoreCase);
                }
            """);
    }

    /// <summary>Packs UTF-8: as few loads as cover the width.</summary>
    private static string PackUtf8Method(int width)
    {
        var packed = width switch
        {
            1 => "(ulong)bytes[0]",
            2 => "(ulong)BinaryPrimitives.ReadUInt16LittleEndian(bytes)",
            3 => "(ulong)BinaryPrimitives.ReadUInt16LittleEndian(bytes) | ((ulong)bytes[2] << 16)",
            4 => "(ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes)",
            5 => "(ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes) | ((ulong)bytes[4] << 32)",
            6 => "(ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes) | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(4)) << 32)",
            7 => "(ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes) | ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(3)) << 24)", // overlapping
            _ => "BinaryPrimitives.ReadUInt64LittleEndian(bytes)",
        };
        return Code($$"""
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                internal static ulong PackAscii{{width}}(ReadOnlySpan<byte> value, int offset, bool ignoreCase) {
                    var bytes = value.Slice(offset, {{width}});
                    var packed = {{packed}};
                    return ignoreCase ? UpperAscii(packed) : packed;
                }
            """);
    }

    /// <summary>Includes the runtime half of <see cref="TablePlan"/>: load both windows as one vector, hash them to a slot, and compare that slot.</summary>
    private const string ParsingHelpersEnd = """

            // Big-endian machines only: the wide loads above would put the characters in the wrong order, so go one at a time.
            private static ulong PackAsciiPortable(ReadOnlySpan<char> chars, bool ignoreCase) {
                ulong packed = 0;
                for (var index = 0; index < chars.Length; index++) {
                    if (chars[index] > 0x7F) {
                        return NonAscii;
                    }
                    packed |= (ulong)chars[index] << (index * 8);
                }
                return ignoreCase ? UpperAscii(packed) : packed;
            }

            #if NET10_0_OR_GREATER
            // Finds an input of 8 to 16 characters (or UTF-8 bytes) in a table the generator built: its slot, or -1. The first 8
            // and last 8 characters, overlapping if need be, cover the whole input, so together with the length they identify it.
            // They're loaded as one vector of 16 bytes, non-ASCII ones as 0x80 or more, which no token has.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static int FindSlot(ReadOnlySpan<char> input, bool ignoreCase, ulong seed, ReadOnlySpan<byte> shifts, ReadOnlySpan<ulong> windows, ReadOnlySpan<byte> lengths) {
                if (BitConverter.IsLittleEndian) {
                    var units = MemoryMarshal.Cast<char, ushort>(input);
                    var ends = Vector128.NarrowWithSaturation(Vector128.Create(units), Vector128.Create(units.Slice(units.Length - 8)));
                    return FindSlot(Vector128.AsUInt64(ignoreCase ? UpperAscii(ends) : ends), input.Length, seed, shifts, windows, lengths);
                }
                return FindSlot(Vector128.Create(PackAscii8(input, 0, ignoreCase), PackAscii8(input, input.Length - 8, ignoreCase)), input.Length, seed, shifts, windows, lengths);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static int FindSlot(ReadOnlySpan<byte> input, bool ignoreCase, ulong seed, ReadOnlySpan<byte> shifts, ReadOnlySpan<ulong> windows, ReadOnlySpan<byte> lengths) {
                if (BitConverter.IsLittleEndian) {
                    // Loaded as vectors: joining two ulongs instead goes through general registers, or the stack.
                    var ends = Vector128.Create(Vector64.Create(input), Vector64.Create(input.Slice(input.Length - 8)));
                    return FindSlot(Vector128.AsUInt64(ignoreCase ? UpperAscii(ends) : ends), input.Length, seed, shifts, windows, lengths);
                }
                return FindSlot(Vector128.Create(PackAscii8(input, 0, ignoreCase), PackAscii8(input, input.Length - 8, ignoreCase)), input.Length, seed, shifts, windows, lengths);
            }

            // The hash is the two halves of a 128-bit product XORed, so every input bit reaches both the slot and the shift that
            // moves it: the generator picked the shifts so that no two tokens share a slot. An empty slot has length 0.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static int FindSlot(Vector128<ulong> ends, int length, ulong seed, ReadOnlySpan<byte> shifts, ReadOnlySpan<ulong> windows, ReadOnlySpan<byte> lengths) {
                unchecked {
                    var high = Math.BigMul(Vector128.ToScalar(ends) ^ seed, Vector128.GetElement(ends, 1) + (ulong)length, out var low);
                    var hash = high ^ low;
                    var slot = ((int)(hash >> 32) + shifts[(int)hash & (shifts.Length - 1)] * ((int)(hash >> 48) | 1)) & (lengths.Length - 1);
                    // Masked by the constant lengths of these spans, the indexes are provably in range, so the JIT drops the checks.
                    return lengths[slot] == length && MemoryMarshal.Cast<ulong, Vector128<ulong>>(windows)[slot] == ends ? slot : -1;
                }
            }

            // Upper-cases 16 ASCII bytes at once: 'a' to 'z' are the only bytes at most 25 above 'a', and lose their 0x20 bit.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static Vector128<byte> UpperAscii(Vector128<byte> bytes) {
                return bytes ^ (Vector128.LessThanOrEqual(bytes - Vector128.Create((byte)'a'), Vector128.Create((byte)25)) & Vector128.Create((byte)0x20));
            }
            #endif

            // ASCII case-insensitive equality, for the small-enum UTF-8 parsers. Only ever called with an ASCII token on the
            // right, so a non-ASCII byte on the left is a mismatch either way, which is also what Ascii.EqualsIgnoreCase says.
            internal static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) {
                #if NET8_0_OR_GREATER
                return global::System.Text.Ascii.EqualsIgnoreCase(left, right);
                #else
                if (left.Length != right.Length) {
                    return false;
                }
                for (var index = 0; index < left.Length; index++) {
                    var x = left[index];
                    var y = right[index];
                    if (x is >= (byte)'a' and <= (byte)'z') {
                        x -= 32;
                    }
                    if (y is >= (byte)'a' and <= (byte)'z') {
                        y -= 32;
                    }
                    if (x != y) {
                        return false;
                    }
                }
                return true;
                #endif
            }

            // For IsValidPrefixFancy: whether `value` starts with `prefix` followed by `next`, without concatenating them.
            internal static bool AsciiStartsWithCombined(ReadOnlySpan<byte> value, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> next, bool ignoreCase) {
                if (prefix.Length + next.Length > value.Length) {
                    return false;
                }
                var valueIndex = 0;
                for (var index = 0; index < prefix.Length; index++, valueIndex++) {
                    var expected = value[valueIndex];
                    var actual = prefix[index];
                    if (ignoreCase && expected is >= (byte)'a' and <= (byte)'z') {
                        expected -= 32;
                    }
                    if (ignoreCase && actual is >= (byte)'a' and <= (byte)'z') {
                        actual -= 32;
                    }
                    if (expected != actual) {
                        return false;
                    }
                }
                for (var index = 0; index < next.Length; index++, valueIndex++) {
                    var expected = value[valueIndex];
                    var actual = next[index];
                    if (ignoreCase && expected is >= (byte)'a' and <= (byte)'z') {
                        expected -= 32;
                    }
                    if (ignoreCase && actual is >= (byte)'a' and <= (byte)'z') {
                        actual -= 32;
                    }
                    if (expected != actual) {
                        return false;
                    }
                }
                return true;
            }
        }
        """;
}
