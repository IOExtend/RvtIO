using System.Text.Json;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class FaceIndexListTests
{
    [Fact]
    public void SharedShellTopologyDistinguishesInteriorFaceSlots()
    {
        var shared = new GeometryData.SharedTopology();
        var field = typeof(GeometryData.SharedTopology).GetField("solids", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var pool = (System.Collections.Concurrent.ConcurrentDictionary<List<GeoBrepSolid>, List<GeoBrepSolid>>)field!.GetValue(shared)!;
        static GeometryData Shell(FaceIndexList faces) => new() { BrepSolids = [new() { IsClosed = true, FaceIndices = faces }] };
        var run = Shell(FaceIndexList.Run(0, 16));
        var asList = Shell(FaceIndexList.FromList(Enumerable.Range(0, 16).ToList()));
        shared.Share(run);
        shared.Share(asList);
        Assert.Same(run.BrepSolids, asList.BrepSolids);

        var hashes = new HashSet<int>();
        for (int i = 0; i < 1024; i++)
        {
            var faces = FaceIndexList.Run(0, 16);
            faces[14] = 16 + i;
            var shell = Shell(faces);
            hashes.Add(pool.Comparer.GetHashCode(shell.BrepSolids!));
            shared.Share(shell);
            Assert.Same(faces, shell.BrepSolids![0].FaceIndices);
        }
        // Check bucket diversity rather than machine-dependent elapsed times.
        Assert.True(hashes.Count > 1000, $"Only {hashes.Count} distinct hashes for 1024 shells.");
    }

    [Fact]
    public void ARunIsReadLikeAList()
    {
        var run = FaceIndexList.Run(5, 4);
        IList<int> asList = run;
        IReadOnlyList<int> asReadOnly = run;

        Assert.True(run.IsRun);
        Assert.Equal(4, run.Count);
        Assert.Equal(new[] { 5, 6, 7, 8 }, run);
        Assert.Equal(7, run[2]);
        Assert.Equal(8, asReadOnly[3]);
        Assert.Equal(1, asList.IndexOf(6));
        Assert.Equal(-1, run.IndexOf(9));
        Assert.Equal(-1, run.IndexOf(4));
        // The list's own Contains is the member under test, not the enumeration of the collection assertions.
        bool hasFirst = run.Contains(5), hasMissing = run.Contains(9);
        Assert.True(hasFirst);
        Assert.False(hasMissing);
        var copy = new int[6];
        run.CopyTo(copy, 1);
        Assert.Equal(new[] { 0, 5, 6, 7, 8, 0 }, copy);
        Assert.Equal(new[] { 5, 6, 7, 8 }, run.ToList());
        var seen = new List<int>();
        foreach (int index in run) seen.Add(index);
        Assert.Equal(new[] { 5, 6, 7, 8 }, seen);
        Assert.Equal(6, run.Skip(1).First());
        Assert.True(run.IsRun);
    }

    [Fact]
    public void AnOutOfRangeIndexIsAnErrorLikeInAList()
    {
        var run = FaceIndexList.Run(0, 3);
        var array = new int[2];

        Assert.Throws<ArgumentOutOfRangeException>(() => run[3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => run[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => run[3] = 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => run.RemoveAt(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => run.Insert(4, 1));
        Assert.Throws<ArgumentException>(() => run.CopyTo(array, 0));
        Assert.Throws<ArgumentNullException>(() => run.AddRange(null!));
        Assert.True(run.IsRun);
        Assert.Equal(new[] { 0, 1, 2 }, run);
    }

    [Fact]
    public void AddingTheNextNumberOrRemovingTheLastKeepsARunAndAnyOtherChangeMakesAList()
    {
        var list = new FaceIndexList();
        list.Add(7);
        list.Add(8);
        list.Add(9);
        Assert.True(list.IsRun);
        Assert.Equal(new[] { 7, 8, 9 }, list);

        list.RemoveAt(2);
        Assert.True(list.IsRun);
        Assert.True(list.Remove(8));
        Assert.True(list.IsRun);
        Assert.Equal(new[] { 7 }, list);

        list.Add(20);
        Assert.False(list.IsRun);
        Assert.Equal(new[] { 7, 20 }, list);

        var other = new FaceIndexList([1, 2, 3, 4]);
        Assert.True(other.IsRun);
        other[1] = 9;
        Assert.False(other.IsRun);
        Assert.Equal(new[] { 1, 9, 3, 4 }, other);

        var inserted = FaceIndexList.Run(1, 3);
        inserted.Insert(1, 10);
        Assert.Equal(new[] { 1, 10, 2, 3 }, inserted);
        var atEnd = FaceIndexList.Run(1, 3);
        atEnd.Insert(3, 4);
        Assert.True(atEnd.IsRun);
        Assert.Equal(new[] { 1, 2, 3, 4 }, atEnd);

        var cleared = FaceIndexList.Run(3, 3);
        cleared.Clear();
        Assert.Empty(cleared);
        cleared.Add(100);
        Assert.True(cleared.IsRun);
        Assert.Equal(new[] { 100 }, cleared);
    }

    [Fact]
    public void ZeroIsANumberAndTheSmallestIntegerIsRepresentable()
    {
        var run = new FaceIndexList { 0, 1 };
        var edge = new FaceIndexList { int.MaxValue - 1, int.MaxValue };
        var low = new FaceIndexList { int.MinValue };
        low.Add(int.MinValue + 1);

        Assert.Equal(new[] { 0, 1 }, run);
        Assert.True(edge.IsRun);
        Assert.Equal(new[] { int.MaxValue - 1, int.MaxValue }, edge);
        edge.Add(0);
        Assert.Equal(new[] { int.MaxValue - 1, int.MaxValue, 0 }, edge);
        Assert.Equal(new[] { int.MinValue, int.MinValue + 1 }, low);
        Assert.Equal(1, low.IndexOf(int.MinValue + 1));
    }

    [Fact]
    public void ARandomSequenceOfChangesGivesWhatAListGives()
    {
        var random = new Random(20261212);
        for (int round = 0; round < 300; round++)
        {
            var model = new List<int>();
            var list = new FaceIndexList();
            for (int step = 0; step < 60; step++)
            {
                int next = model.Count == 0 ? random.Next(0, 5) : model[^1] + 1;
                switch (random.Next(9))
                {
                    case 0 or 1 or 2: model.Add(next); list.Add(next); break;
                    case 3: { int value = random.Next(-3, 40); model.Add(value); list.Add(value); break; }
                    case 4 when model.Count > 0: { int at = random.Next(model.Count); model.RemoveAt(at); list.RemoveAt(at); break; }
                    case 5 when model.Count > 0: { int value = model[random.Next(model.Count)]; Assert.Equal(model.Remove(value), list.Remove(value)); break; }
                    case 6: { int at = random.Next(model.Count + 1), value = random.Next(0, 40); model.Insert(at, value); list.Insert(at, value); break; }
                    case 7 when model.Count > 0: { int at = random.Next(model.Count), value = random.Next(0, 40); model[at] = value; list[at] = value; break; }
                    case 8: { int[] more = [next, next + 1, next + 2]; model.AddRange(more); list.AddRange(more); break; }
                }
                Assert.Equal(model, list);
                Assert.Equal(model.Count, list.Count);
                int probe = random.Next(-2, 45);
                Assert.Equal(model.IndexOf(probe), list.IndexOf(probe));
                Assert.Equal(model.Contains(probe), list.Contains(probe));
            }
        }
    }

    [Fact]
    public void AListGivenAsAListIsThatListAndAChangeOfEitherShowsInTheOther()
    {
        var source = new List<int> { 4, 2 };
        FaceIndexList face = source;

        source.Add(9);
        face.Add(1);

        Assert.False(face.IsRun);
        Assert.Equal(new[] { 4, 2, 9, 1 }, face);
        Assert.Equal(new[] { 4, 2, 9, 1 }, source);
        Assert.Throws<ArgumentNullException>(() => FaceIndexList.FromList(null!));
    }

    [Fact]
    public void CompactMakesARunOfARunAndKeepsAnythingElseWithoutSpareRoom()
    {
        var run = FaceIndexList.Compact([3, 4, 5, 6]);
        var gap = new List<int>(64) { 0, 1, 3 };
        var kept = FaceIndexList.Compact(gap);

        Assert.True(run.IsRun);
        Assert.Equal(new[] { 3, 4, 5, 6 }, run);
        Assert.False(kept.IsRun);
        Assert.Equal(new[] { 0, 1, 3 }, kept);
        Assert.Equal(3, gap.Capacity);
        Assert.Empty(FaceIndexList.Compact([]));
        Assert.True(FaceIndexList.Compact([7]).IsRun);
        Assert.False(FaceIndexList.Compact([2, 1]).IsRun);
        Assert.False(FaceIndexList.Compact([1, 1]).IsRun);
        Assert.True(FaceIndexList.Compact([int.MaxValue - 1, int.MaxValue]).IsRun);
    }

    [Fact]
    public void ReverseTurnsTheListAroundInPlaceLikeAListDoes()
    {
        var run = FaceIndexList.Run(3, 4);
        var single = FaceIndexList.Run(9, 1);
        var empty = new FaceIndexList();
        var list = new FaceIndexList { 5, 1, 9 };
        var solid = new GeoBrepSolid { FaceIndices = [0, 1, 2] };

        run.Reverse();
        single.Reverse();
        empty.Reverse();
        list.Reverse();
        solid.FaceIndices.Reverse();

        Assert.Equal(new[] { 6, 5, 4, 3 }, run);
        Assert.Equal(new[] { 9 }, single);
        Assert.True(single.IsRun);
        Assert.Empty(empty);
        Assert.Equal(new[] { 9, 1, 5 }, list);
        Assert.Equal(new[] { 2, 1, 0 }, solid.FaceIndices);
    }

    [Fact]
    public void OffsetMovesEveryNumberAndALeavesARunARun()
    {
        var run = FaceIndexList.Run(3, 4);
        var empty = new FaceIndexList();
        var list = new FaceIndexList { 5, 1, 9 };

        run.Offset(10);
        empty.Offset(10);
        list.Offset(-1);

        Assert.True(run.IsRun);
        Assert.Equal(new[] { 13, 14, 15, 16 }, run);
        Assert.True(empty.IsRun);
        Assert.Empty(empty);
        empty.Add(7);
        Assert.Equal(new[] { 7 }, empty);
        Assert.Equal(new[] { 4, 0, 8 }, list);
    }

    [Fact]
    public void AListThatHoldsAnAdoptedListCanTakeThatListsNumbersAgainLikeAListCan()
    {
        var source = new List<int> { 1, 2 };
        FaceIndexList face = source;

        face.AddRange(source);

        Assert.Equal(new[] { 1, 2, 1, 2 }, face);
    }

    [Fact]
    public void ANullListIsNullAsItWasForAList()
    {
        List<int>? none = null;

        FaceIndexList? converted = none;
        var solid = new GeoBrepSolid { FaceIndices = none! };

        Assert.Null(converted);
        Assert.Null(solid.FaceIndices);
    }

    [Fact]
    public void ChangingAListWhileItIsEnumeratedIsAnErrorAsForAList()
    {
        var list = new FaceIndexList { 5, 1, 9 };

        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (int index in list) list.Add(index);
        });
    }

    [Fact]
    public void AListAddedToItselfAddsItsOwnNumbersOnce()
    {
        var list = new FaceIndexList { 1, 2, 3 };

        list.AddRange(list);

        Assert.Equal(new[] { 1, 2, 3, 1, 2, 3 }, list);
    }

    [Fact]
    public void AListIsWrittenAndReadAsAJsonArray()
    {
        var solid = new GeoBrepSolid { FaceIndices = [0, 1, 2], IsClosed = true };
        var listSolid = new GeoBrepSolid { FaceIndices = new List<int> { 4, 2, 3 } };

        string json = JsonSerializer.Serialize(solid);
        var back = JsonSerializer.Deserialize<GeoBrepSolid>("""{"FaceIndices":[7,8,10],"IsClosed":true}""")!;

        Assert.Equal("""{"FaceIndices":[0,1,2],"IsClosed":true}""", json);
        Assert.Equal("""{"FaceIndices":[4,2,3],"IsClosed":false}""", JsonSerializer.Serialize(listSolid));
        Assert.Equal(new[] { 7, 8, 10 }, back.FaceIndices);
        Assert.True(back.IsClosed);
    }

    [Fact]
    public void TheSolidOfABuiltGeometryHoldsItsFacesAsARun()
    {
        var source = OwnWallPlanarBodyTests.Cube();

        var geometry = ElementBuilder.BuildGeometryData(source)!;

        var solid = Assert.Single(geometry.BrepSolids!);
        Assert.True(solid.FaceIndices.IsRun);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, solid.FaceIndices);
    }

    [Fact]
    public void ReadersOfARunInParallelAllSeeTheSameNumbers()
    {
        var run = FaceIndexList.Run(10, 1000);
        long[] sums = new long[8];

        Parallel.For(0, sums.Length, reader =>
        {
            foreach (int index in run) sums[reader] += index;
            for (int at = 0; at < run.Count; at++) sums[reader] += run[at];
        });

        Assert.All(sums, sum => Assert.Equal(2L * (10 + 1009) * 1000 / 2, sum));
    }
}
