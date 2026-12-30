using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The entries of the element-name table hold their identifiers in the width of the file; the run of unset identifiers in front
/// of an entry is longer in a file of 64-bit identifiers.</summary>
public class OwnSchemaNameTableTests
{
    private static byte[] Id(int width, long value) => width == 8 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((uint)value);

    private static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    /// <summary>[marker][holder][run of -1][two zero bytes][marker][target][name length][name][category][trailing], behind 40 bytes.</summary>
    private static byte[] Entry(int width, long holder, long target, string name, long category, long trailing, int run = 0)
    {
        byte[] one = [1, 0, 0, 0];
        return Bytes(new byte[40], one, Id(width, holder), Enumerable.Repeat((byte)0xFF, run == 0 ? (width == 8 ? 48 : 28) : run).ToArray(),
            [0, 0], one, Id(width, target), BitConverter.GetBytes((uint)name.Length), Encoding.Unicode.GetBytes(name),
            width == 8 ? BitConverter.GetBytes(category) : BitConverter.GetBytes((int)category), Id(width, trailing), new byte[16]);
    }

    private static ParsingState Scan(int width, byte[] data, ElementIdMap? ids = null)
    {
        var state = new ParsingState();
        using var scope = width == 8 ? TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), ids) : null;
        NameTableScanner.Scan(data, state);
        return state;
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void AnEntryHasItsIdentifiersInTheWidthOfTheFile(int width)
    {
        var state = Scan(width, Entry(width, 301, 201, "Wall name", -2000011, 302));
        Assert.Equal("Wall name", state.ElementNameTable[201]);
        Assert.Equal(-2000011, state.NameEntryCategory[201]);
        Assert.Equal(302u, state.NameEntryParentHolder[201]);
        Assert.Equal(201u, state.NameHolderTarget[301]);
    }

    /// <summary>The run in front of an entry of a 64-bit file is 48 bytes; the 28 of the 32-bit layout is too short for it.</summary>
    [Fact]
    public void AShortRunOfUnsetIdentifiersIsNoEntryOfAWideFile()
    {
        Assert.Empty(Scan(8, Entry(8, 301, 201, "Wall name", -2000011, 302, run: 28)).ElementNameTable);
        Assert.Single(Scan(8, Entry(8, 301, 201, "Wall name", -2000011, 302, run: 48)).ElementNameTable);
    }

    /// <summary>A name is kept under the local key of its element, its holder and the parent holder where the element table has them, and
    /// the scan gives no key to an identifier it does not have.</summary>
    [Theory]
    [InlineData(4_294_967_497L, 301L, 302L)]
    [InlineData(201L, 4_294_967_597L, 302L)]
    [InlineData(201L, 301L, 4_294_967_598L)]
    [InlineData(2_000_000_000L, 301L, 302L)]
    public void AnEntryNamesElementsOfAnyIdentifierOfTheFile(long target, long holder, long parent)
    {
        var ids = new ElementIdMap([.. new[] { target, holder, parent }.Select(id => new ElemTableLayout.Row(id, id, 0, 0, -1, 0))]);
        uint Key(long id) => ids.TryGetKey(id, out int key) ? (uint)key : 0;

        var state = Scan(8, Entry(8, holder, target, "Wall name", -2000011, parent), ids);

        Assert.Equal("Wall name", state.ElementNameTable[Key(target)]);
        Assert.Equal(Key(parent), state.NameEntryParentHolder[Key(target)]);
        Assert.Equal(Key(target), state.NameHolderTarget[Key(holder)]);
        Assert.Empty(Scan(8, Entry(8, 301, 4_294_967_999L, "Wall name", -2000011, 302), ids).ElementNameTable);
        Assert.False(ids.TryGetKey(4_294_967_999L, out _));
    }

    /// <summary>A file whose identifiers all fit 32 bits has no key map; a large one is known by the element table.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ALargeIdentifierOfAFileWithoutAKeyMapIsKnownByTheElementTable(int width)
    {
        const uint target = 123_000_000, holder = 123_000_001, parent = 123_000_002;
        byte[] data = Entry(width, holder, target, "Wall name", -2000011, parent);
        ParsingState Read(params uint[] known)
        {
            var state = new ParsingState();
            using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null, known.ToDictionary(id => id, _ => 0u)))
            {
                NameTableScanner.Scan(data, state);
                Assert.Equal(known.Contains(target), TfBlockDeserializer.IsElementKey((int)target));
            }
            return state;
        }

        var state = Read(target, holder, parent);
        Assert.Equal("Wall name", state.ElementNameTable[target]);
        Assert.Equal(parent, state.NameEntryParentHolder[target]);
        Assert.Equal(target, state.NameHolderTarget[holder]);
        Assert.Empty(Read(holder, parent).ElementNameTable);
    }

    /// <summary>An identifier or a category that does not fit 32 bits is no key of a name when the file does not name it.</summary>
    [Theory]
    [InlineData(0x1_0000_00C9L, -2000011L, 301L)]
    [InlineData(201L, 0x1_FFE1_7B75L, 301L)]
    [InlineData(201L, -2000011L, 0x1_0000_012DL)]
    public void AWideEntryWithAnIdentifierOrCategoryOutsideTheRangeIsRefused(long target, long category, long holder)
    {
        var state = Scan(8, Entry(8, holder, target, "Wall name", category, 302));
        Assert.Empty(state.ElementNameTable);
        Assert.Empty(state.NameHolderTarget);
    }
}
