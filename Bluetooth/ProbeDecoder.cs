using System.Buffers.Binary;
using System.Text;

namespace ProbeCast.Bluetooth;

internal static class ProbeDecoder
{
    public const ushort CompanyId = 0x05CD;

    // CQ60 packet layouts: https://github.com/Invader444/chefiq-ble/blob/ad345a784256dd3636ede7275af6407e25285fd4/src/chefiq_ble/parser.py
    public static ProbePacket? Decode(ReadOnlySpan<byte> data, ulong mac, string? advertisedName,
        DateTimeOffset timestamp, short rssi)
    {
        // The hub shares the company ID and uses longer payloads.
        if (data.Length is < 2 or > 18)
            return null;

        int major = data[1] >> 4;
        if (major is < 2 or > 5)
            return null;

        var packet = new ProbePacket(mac.ToString("X12"), timestamp, rssi);
        switch (data[0] & 15)
        {
            case 0 when data.Length >= 14:
                var nameBytes = data.Slice(2, 12);
                int terminator = nameBytes.IndexOf((byte)0);
                var name = Encoding.UTF8.GetString(terminator < 0 ? nameBytes : nameBytes[..terminator]).Trim();
                return name.Length > 0 && !name.Contains('\uFFFD') && !name.Any(char.IsControl)
                    ? packet with { Name = name }
                    : null;

            case 1:
                return DecodeTemperatures(packet, data, major, mac, advertisedName);

            case 3 when major == 5 && data.Length >= 10 && HasAddress(data, mac):
                return packet with { Battery = Battery(data[8]), ElectronicsCelsius = Electronics(data[9]) };

            default:
                return null;
        }
    }

    private static ProbePacket? DecodeTemperatures(ProbePacket packet, ReadOnlySpan<byte> data,
        int major, ulong mac, string? advertisedName)
    {
        if (data.Length < 14 || (major < 4 && !HasAddress(data, mac)))
            return null;

        if (!string.IsNullOrEmpty(advertisedName)
            && !advertisedName.Contains("CQ60", StringComparison.OrdinalIgnoreCase))
            return null;

        var temperatures = major switch
        {
            5 => new ProbeTemperatures(Temperature(data, 4), Temperature(data, 2),
                Temperature(data, 6), Temperature(data, 8), Temperature(data, 10), Temperature(data, 12)),
            4 => new ProbeTemperatures(Temperature(data, 6), Temperature(data, 4),
                Temperature(data, 8), Temperature(data, 10), Temperature(data, 12)),
            _ => new ProbeTemperatures(Temperature(data, 10), Temperature(data, 12))
        };

        // Require a usable reading. A signature match alone can also come from other BLE devices.
        if (!temperatures.HasReading)
            return null;

        return packet with
        {
            Temperatures = temperatures,
            Battery = major switch { 4 => Battery(data[2]), 3 => Battery(data[8]), _ => null },
            ElectronicsCelsius = major switch { 4 => Electronics(data[3]), 2 or 3 => Electronics(data[9]), _ => null }
        };
    }

    private static double? Temperature(ReadOnlySpan<byte> data, int offset)
    {
        short raw = BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
        return raw is >= -400 and <= 6000 ? raw / 10.0 : null;
    }

    private static int? Battery(byte raw) => raw <= 100 ? raw : null;

    private static double? Electronics(byte raw) => unchecked((sbyte)raw);

    private static bool HasAddress(ReadOnlySpan<byte> data, ulong mac)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, mac);
        return data.Slice(2, 6).SequenceEqual(bytes[2..]);
    }
}
