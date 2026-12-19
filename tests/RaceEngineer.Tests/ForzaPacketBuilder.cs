using System.Buffers.Binary;

namespace RaceEngineer.Tests;

/// <summary>Builds FM8 Dash packets field by field at their documented offsets.</summary>
internal sealed class ForzaPacketBuilder
{
    private readonly byte[] _buf;

    public ForzaPacketBuilder(int length = 331)
    {
        _buf = new byte[length];
        IsRaceOn(true);
    }

    public ForzaPacketBuilder IsRaceOn(bool on) => I32(0, on ? 1 : 0);
    public ForzaPacketBuilder Timestamp(uint ms) { BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(4), ms); return this; }
    public ForzaPacketBuilder Rpm(float rpm) => F32(16, rpm);
    public ForzaPacketBuilder MaxRpm(float rpm) => F32(8, rpm);
    public ForzaPacketBuilder Acceleration(float x, float y, float z) => F32(20, x).F32(24, y).F32(28, z);
    public ForzaPacketBuilder Suspension(float fl, float fr, float rl, float rr) => F32(68, fl).F32(72, fr).F32(76, rl).F32(80, rr);
    public ForzaPacketBuilder Car(int ordinal, int carClass, int pi) => I32(212, ordinal).I32(216, carClass).I32(220, pi);
    public ForzaPacketBuilder Position(float x, float y, float z) => F32(232, x).F32(236, y).F32(240, z);
    public ForzaPacketBuilder SpeedMps(float v) => F32(244, v);
    public ForzaPacketBuilder TireTempsF(float fl, float fr, float rl, float rr) => F32(256, fl).F32(260, fr).F32(264, rl).F32(268, rr);
    public ForzaPacketBuilder Fuel(float f) => F32(276, f);
    public ForzaPacketBuilder Distance(float d) => F32(280, d);
    public ForzaPacketBuilder Laps(float best, float last, float current) => F32(284, best).F32(288, last).F32(292, current);
    public ForzaPacketBuilder LapNumber(ushort n) { BinaryPrimitives.WriteUInt16LittleEndian(_buf.AsSpan(300), n); return this; }
    public ForzaPacketBuilder RacePosition(byte p) { _buf[302] = p; return this; }
    public ForzaPacketBuilder Accel(byte v) { _buf[303] = v; return this; }
    public ForzaPacketBuilder Brake(byte v) { _buf[304] = v; return this; }
    public ForzaPacketBuilder Gear(byte g) { _buf[307] = g; return this; }
    public ForzaPacketBuilder Steer(sbyte s) { _buf[308] = unchecked((byte)s); return this; }
    public ForzaPacketBuilder TireWear(float fl, float fr, float rl, float rr) => F32(311, fl).F32(315, fr).F32(319, rl).F32(323, rr);
    public ForzaPacketBuilder Track(int ordinal) => I32(327, ordinal);

    public byte[] Build() => (byte[])_buf.Clone();

    private ForzaPacketBuilder I32(int offset, int v) { BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(offset), v); return this; }
    private ForzaPacketBuilder F32(int offset, float v) { BinaryPrimitives.WriteSingleLittleEndian(_buf.AsSpan(offset), v); return this; }
}
