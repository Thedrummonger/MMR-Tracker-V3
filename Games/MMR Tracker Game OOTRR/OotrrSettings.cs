using System.Text;
using System.Text.Json;

namespace MMR_Tracker_Game_OOTRR;

/// <summary>OoTRR's versioned base32/TLV format, including its distinct wire defaults.</summary>
internal static class OotrrSettings
{
    public static Dictionary<string, JsonElement> Decode(string text, List<string> warnings)
    {
        if (!text.Trim().StartsWith("OOTRR1-", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("This importer reads OoTRR settings-string version 1.");
        var data = Base32(text.Trim()[7..]);
        if (data.Length < 2) throw new FormatException("OoTRR settings string is truncated.");
        var body = data.AsSpan(0, data.Length - 2);
        var hash = Murmur(body, 0x4f4f5452);
        var tag = (ushort)(hash ^ (hash >> 16));
        if (data[^2] != (byte)(tag >> 8) || data[^1] != (byte)tag)
            throw new FormatException("OoTRR settings-string checksum does not match.");
        var schema = OotrrData.Settings.EnumerateArray().ToDictionary(s => s.GetProperty("num").GetUInt64());
        var values = schema.Values.ToDictionary(s => s.GetProperty("id").GetString()!, s => s.GetProperty("wire_default"), StringComparer.Ordinal);
        int at = 0;
        ulong? previous = null;
        while (at < body.Length)
        {
            var number = Varint(body, ref at);
            var length = Varint(body, ref at);
            if (number > ushort.MaxValue || length > (ulong)(body.Length - at) || previous is { } last && number <= last)
                throw new FormatException("OoTRR settings entries are malformed, repeated, or out of order.");
            previous = number;
            var payload = body.Slice(at, (int)length);
            at += (int)length;
            if (!schema.TryGetValue(number, out var definition))
            {
                warnings.Add($"Unknown or retired OoTRR setting number {number} was ignored.");
                continue;
            }
            var id = definition.GetProperty("id").GetString()!;
            int pos = 0;
            object? value;
            switch (definition.GetProperty("kind").GetString())
            {
                case "toggle":
                    if (payload.Length != 1 || payload[0] > 1) throw new FormatException($"Invalid toggle {id}.");
                    value = payload[0] == 1;
                    pos = 1;
                    break;
                case "choice":
                    var index = Varint(payload, ref pos);
                    var choices = definition.GetProperty("choices");
                    if (index >= (ulong)choices.GetArrayLength()) throw new FormatException($"Unknown choice in {id}; use a seed made by OoTRR 0.6.2.");
                    value = choices[(int)index].GetProperty("id").GetString();
                    break;
                case "number":
                    var raw = Varint(payload, ref pos);
                    var n = unchecked((long)(raw >> 1) ^ -((long)raw & 1));
                    if (n < definition.GetProperty("min").GetInt64() || n > definition.GetProperty("max").GetInt64())
                        throw new FormatException($"OoTRR setting {id} is outside its allowed range.");
                    value = n;
                    break;
                case "multi":
                case "list":
                    var count = Varint(payload, ref pos);
                    if (count > (ulong)(payload.Length - pos)) throw new FormatException($"Invalid list {id}.");
                    var list = new List<string>();
                    var isMulti = definition.GetProperty("kind").GetString() == "multi";
                    for (ulong i = 0; i < count; i++)
                    {
                        var part = Varint(payload, ref pos);
                        if (isMulti)
                        {
                            var options = definition.GetProperty("choices");
                            if (part >= (ulong)options.GetArrayLength()) throw new FormatException($"Unknown entry in {id}.");
                            list.Add(options[(int)part].GetProperty("id").GetString()!);
                        }
                        else
                        {
                            if (part > (ulong)(payload.Length - pos)) throw new FormatException($"Truncated entry in {id}.");
                            list.Add(new UTF8Encoding(false, true).GetString(payload.Slice(pos, (int)part)));
                            pos += (int)part;
                        }
                    }
                    value = list.Distinct(StringComparer.Ordinal).ToArray();
                    break;
                default: throw new FormatException($"Unsupported setting kind for {id}.");
            }
            if (pos != payload.Length) throw new FormatException($"OoTRR setting {id} has trailing data.");
            values[id] = JsonSerializer.SerializeToElement(value);
        }
        // Same declaration-order dependency normalization as settings/state.rs.
        foreach (var s in schema.Values)
        {
            bool enabled = s.GetProperty("deps").EnumerateArray().All(dep =>
            {
                var actual = values[dep.GetProperty("on").GetString()!];
                if (dep.TryGetProperty("is", out var eq)) return Equal(actual, eq);
                if (dep.TryGetProperty("not", out var ne)) return !Equal(actual, ne);
                return dep.GetProperty("in").EnumerateArray().Any(v => Equal(actual, v));
            });
            if (!enabled) values[s.GetProperty("id").GetString()!] = s.TryGetProperty("disabled", out var disabled) ? disabled : s.GetProperty("default");
        }
        return values;
    }

    private static bool Equal(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.ToString() == b.ToString();

    private static ulong Varint(ReadOnlySpan<byte> bytes, ref int at)
    {
        ulong value = 0;
        for (int shift = 0; shift <= 63; shift += 7)
        {
            if (at >= bytes.Length) throw new FormatException("Truncated OoTRR varint.");
            byte b = bytes[at++];
            if (shift == 63 && b > 1) throw new FormatException("Oversized OoTRR varint.");
            value |= (ulong)(b & 127) << shift;
            if ((b & 128) == 0) return value;
        }
        throw new FormatException("Oversized OoTRR varint.");
    }

    private static byte[] Base32(string text)
    {
        var result = new List<byte>();
        uint bits = 0;
        int count = 0;
        foreach (char c in text.ToUpperInvariant())
        {
            int value = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);
            if (value < 0) throw new FormatException("Invalid base32 in OoTRR settings string.");
            bits = (bits << 5) | (uint)value;
            count += 5;
            if (count >= 8)
            {
                count -= 8;
                result.Add((byte)(bits >> count));
            }
        }
        if (count >= 5 || (bits & ((1u << count) - 1)) != 0) throw new FormatException("Invalid OoTRR base32 padding.");
        return result.ToArray();
    }

    internal static uint Murmur(ReadOnlySpan<byte> data, uint seed)
    {
        static uint Rotate(uint value, int n) => (value << n) | (value >> (32 - n));
        unchecked
        {
            uint h = seed;
            int blocks = data.Length & ~3;
            for (int i = 0; i < blocks; i += 4)
            {
                uint k = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i, 4));
                k *= 0xcc9e2d51;
                k = Rotate(k, 15) * 0x1b873593;
                h = Rotate(h ^ k, 13) * 5 + 0xe6546b64;
            }
            uint tail = 0;
            for (int i = blocks; i < data.Length; i++) tail |= (uint)data[i] << ((i - blocks) * 8);
            if (blocks != data.Length) h ^= Rotate(tail * 0xcc9e2d51, 15) * 0x1b873593;
            h ^= (uint)data.Length;
            h ^= h >> 16;
            h *= 0x85ebca6b;
            h ^= h >> 13;
            h *= 0xc2b2ae35;
            return h ^ (h >> 16);
        }
    }
}
