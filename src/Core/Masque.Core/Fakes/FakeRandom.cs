using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Masque.Core.Fakes;

/// <summary>
/// A repeatable random source for seeded fakes: the same seed gives the same draws on every run, machine and .NET
/// version. Each draw hashes the seed with a counter (SHA-256), so the sequence depends only on this code and the
/// seed. <see cref="System.Random"/> isn't used because its algorithm may change between .NET versions, which would
/// silently change every seeded fake.
/// </summary>
/// <param name="seed">The value's stored seed.</param>
internal sealed class FakeRandom(string seed) : IRandomSource
{
    private int _drawCount;

    /// <inheritdoc />
    public int Next(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);

        // "seed:0", "seed:1", ... hashed one by one. The first 8 bytes of each hash are a 64-bit number; the
        // remainder after dividing by maxExclusive is the draw. The bias this leaves is far too small to matter here.
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{_drawCount++}"), hash);
        var number = BinaryPrimitives.ReadUInt64LittleEndian(hash);
        return (int)(number % (ulong)maxExclusive);
    }
}
