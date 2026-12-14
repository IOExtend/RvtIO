using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class KnownIdSetTests
{
    public static TheoryData<uint[]> IdSets => new()
    {
        Array.Empty<uint>(),
        new uint[] { 1 },
        new uint[] { 7, 8, 63, 64, 65, 127, 128, 4000 },
        // Spans past the bitmap limit, so the set keeps its hash set.
        new uint[] { 5, 300_000, 0x9000_0000, uint.MaxValue },
    };

    [Theory]
    [MemberData(nameof(IdSets))]
    public void CollectIds_MatchesAHashSetLookupAtEveryOffset(uint[] ids)
    {
        var set = new HashSet<uint>(ids);
        var known = new KnownIdSet(set);
        var data = new byte[512];
        new Random(1234).NextBytes(data);
        // Place each ID, including unaligned ones, and a zero run.
        for (int k = 0; k < ids.Length; k++)
            BitConverter.TryWriteBytes(data.AsSpan(3 + k * 37), ids[k]);
        Array.Clear(data, 400, 8);

        foreach (var (from, to) in new[] { (0, data.Length - 4), (3, 3), (10, 9), (37, 200) })
        {
            var expected = new List<(int, uint)>();
            for (int i = from; i <= to; i++)
            {
                uint id = BitConverter.ToUInt32(data, i);
                if (id != 0 && set.Contains(id)) expected.Add((i, id));
            }
            var found = new Queue<(int Offset, uint Id)>();
            known.CollectIds(data, from, to, found);
            Assert.Equal(expected, found.Select(x => (x.Offset, x.Id)));
        }

        foreach (uint id in ids) Assert.True(known.Contains(id));
        foreach (uint id in new uint[] { 0, 2, 6, 9, 66, 3999, 4001, 299_999, uint.MaxValue - 1 })
            Assert.Equal(set.Contains(id), known.Contains(id));
    }
}
