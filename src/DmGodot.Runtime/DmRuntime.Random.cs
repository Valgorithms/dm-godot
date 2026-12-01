namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    // MT19937 parameters and recurrence from the C++ specification
    // [rand.predef] and [rand.eng.mers]. Each runtime owns its stream.
    private const int RandomStateLength = 624;
    private const int RandomSeedLimit = 1 << 24;
    private uint[]? _randomState;
    private int _randomIndex;

    private void CallRandom(Frame frame, bool seed) {
        var mode = frame.Reader.Byte();
        var count = frame.Reader.Int();
        if (mode != 1 || count != (seed ? 1 : 2))
            throw new CompatibilityException(seed ? "rand_seed requires one positional integer." : "rand requires two positional integers.");
        if (frame.Stack.Count < count) throw new CompatibilityException("DM evaluation stack underflow.");

        if (seed) {
            var value = RandomInteger(frame.Stack[^1], -RandomSeedLimit, RandomSeedLimit, "rand_seed");
            ChargeWork(RandomStateLength + (_randomState is null ? RandomStateLength : 0), "rand_seed");
            SeedRandom(unchecked((uint)value));
            frame.Pop();
            frame.Push(DmValue.Null); // The pinned compiler discards this slot for a rand_seed statement.
            return;
        }

        var low = RandomInteger(frame.Stack[^2], short.MinValue, short.MaxValue, "rand");
        var high = RandomInteger(frame.Stack[^1], short.MinValue, short.MaxValue, "rand");
        if (high < low) throw new CompatibilityException("rand requires ordered inclusive bounds.");

        // Charge first-use storage and seeding together with the draw. A failed
        // reservation leaves the stream untouched, including for a singleton.
        ChargeWork(8 + (_randomState is null ? 2 * RandomStateLength : 0), "rand");
        if (_randomState is null) {
            var ticks = DateTime.UtcNow.Ticks;
            SeedRandom(unchecked((uint)(ticks ^ (ticks >> 32))));
        }
        // Pinned native draws use one word even for equal bounds. The top 24
        // bits form an exact unit fraction; round the product to a DM float
        // before truncating. Every signed-16 inclusive width is exact here.
        var unit = (NextRandomWord() >> 8) * (1f / 16777216f);
        var offset = (int)(unit * (high - low + 1));
        frame.Pop();
        frame.Pop();
        frame.Push(low + offset);
    }

    private static int RandomInteger(DmValue value, int minimum, int maximum, string operation) {
        if (value.Value is not float number || !float.IsFinite(number) || number != MathF.Truncate(number) ||
            number < minimum || number > maximum)
            throw new CompatibilityException($"{operation} requires finite integers from {minimum} through {maximum}.");
        return (int)number;
    }

    private void SeedRandom(uint seed) {
        var state = _randomState ??= new uint[RandomStateLength];
        state[0] = seed;
        for (var i = 1; i < state.Length; i++) {
            var previous = state[i - 1];
            state[i] = unchecked(1812433253u * (previous ^ (previous >> 30)) + (uint)i);
        }
        _randomIndex = 0;
    }

    private uint NextRandomWord() {
        var state = _randomState!;
        var next = (_randomIndex + 1) % RandomStateLength;
        var joined = (state[_randomIndex] & 0x80000000u) | (state[next] & 0x7fffffffu);
        var word = state[(_randomIndex + 397) % RandomStateLength] ^ (joined >> 1);
        if ((joined & 1u) != 0) word ^= 0x9908b0dfu;
        state[_randomIndex] = word;
        _randomIndex = next;

        word ^= word >> 11;
        word ^= (word << 7) & 0x9d2c5680u;
        word ^= (word << 15) & 0xefc60000u;
        return word ^ (word >> 18);
    }
}
