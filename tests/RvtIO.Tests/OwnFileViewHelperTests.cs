using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The helpers that tell a decoder how the file being read stores things: identifier width, class tags, which fields a class
/// has and how many bytes a fixed class takes. Without a file view they answer as Revit 2022 does.</summary>
public class OwnFileViewHelperTests
{
    private const int Class = 738;
    private const long High = 1L << 33;

    private static SchemaDocument WithFixedClass(SchemaDocument shipped) => WithFields(shipped, Class, _ =>
    [
        Field("m_real", 7),
        Field("m_count", 4),
        Field("m_flag", 1),
        Field("m_link", 14, 0, 20),
    ]);

    [Theory]
    [InlineData(2_147_483_648L)]
    [InlineData(4_294_967_295L)]
    [InlineData(High + 42)]
    public void AWidenedNumericFieldDoesNotAllocateAnElementKey(long value)
    {
        const int wall = 362;
        var shipped = Shipped();
        var own = WithFields(shipped, wall, fields => fields.Select(f => f.Name == "m_wallStructuralUsage"
            ? f with { Name = "m_wallStructuralUsage64", Type = 11 } : f));
        var ids = new ElementIdMap([]);
        using var view = UseFile(own, 8, shipped, ids);
        var field = Assert.Single(TfBlockDeserializer.SerializationFields(wall)!, f => f.Name == "m_wallStructuralUsage");
        var queue = new List<(ushort, uint)>();
        var captured = new TfBlockDeserializer.NativeParams();
        var overflow = Cursor(BitConverter.GetBytes(value));
        using var log = new StringWriter();
        using (DiagnosticSink.Use(log))
            Call("ReadScalar", overflow, field, queue, 0, captured);

        Assert.Equal(8, PositionOf(overflow));
        Assert.Contains("m_wallStructuralUsage", log.ToString());
        Assert.False(captured.Fields.ContainsKey("m_wallStructuralUsage"));
        Assert.Null(ids.SourceIdsAsText());
        Call("ReadScalar", Cursor(BitConverter.GetBytes(42L)), field, queue, 0, captured);
        Assert.Equal(42, captured.Fields["m_wallStructuralUsage"]);
    }

    /// <summary>A fixed array is as long as the file declares it, under the key of the 2022 field.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AFixedArrayTakesTheLengthTheFileDeclares(int length)
    {
        const int textLocation = 25;
        var shipped = Shipped();
        var own = WithFields(shipped, textLocation, fields => fields.Select(f => f.Name == "m_location" ? f with { Fixed = length } : f));
        using var view = UseFile(own, 8, shipped);
        var fields = TfBlockDeserializer.SerializationFields(textLocation)!;
        Assert.Equal(["m_location", "m_text"], fields.Select(f => f.Name));
        var cursor = Cursor(Bytes(Bytes([.. Enumerable.Repeat(F64(1.5), length)]), Text("Label")));
        Call("ReadField", cursor, fields[0], new List<(ushort, uint)>(), 0, null);
        Assert.Equal(8 * length, PositionOf(cursor));
        Assert.Equal("Label", Call("ReadString", cursor));
    }

    [Theory]
    [InlineData(21, "m_id")]
    [InlineData(141, "m_id")]
    [InlineData(503, "m_nOriginalElemIdAsInt")]
    [InlineData(546, "m_id")]
    [InlineData(656, "m_id")]
    public void AWidenedIdentifierFieldIsReadAsAnElementKey(int classId, string fieldName)
    {
        var shipped = Shipped();
        var own = WithFields(shipped, classId, fields => fields.Select(field => field.Name == fieldName
            ? field with { Name = fieldName + "64", Type = 11 } : field));
        var ids = new ElementIdMap([]);
        using var view = UseFile(own, 8, shipped, ids);
        var field = Assert.Single(TfBlockDeserializer.SerializationFields(classId)!, field => field.Name == fieldName);
        Assert.True(field.Wide);
        const long sourceId = High + 42;
        var cursor = Cursor(BitConverter.GetBytes(sourceId));

        Call("ReadScalar", cursor, field, new List<(ushort, uint)>(), 0, null);

        Assert.Equal(8, PositionOf(cursor));
        Assert.True(ids.TryGetKey(sourceId, out int key));
        Assert.Equal(sourceId, ids.SourceId(key));
    }

    [Fact]
    public void WithoutAFileViewTheHelpersAnswerAsRevit2022Does()
    {
        Assert.False(TfBlockDeserializer.FileViewActive);
        Assert.Equal(4, TfBlockDeserializer.FileIdBytes);
        Assert.Equal(4, TfBlockDeserializer.IdWidthOfFile);
        Assert.Equal((ushort)1340, TfBlockDeserializer.FileTagOf(1340));
        Assert.Equal((ushort)1340, TfBlockDeserializer.SignatureTag(1340));
        Assert.Equal((ushort)777, TfBlockDeserializer.CanonicalTag(777));
        Assert.False(TfBlockDeserializer.FieldAbsentFromFile(Class, "m_noSuchField"));
        Assert.Null(TfBlockDeserializer.FixedShapeInFile(Class, "m_real"));
        Assert.Equal(unchecked((int)0x01020304), TfBlockDeserializer.ReadIdAt(U32(0x01020304), 0));
    }

    [Fact]
    public void TheTailOfABlockWithoutANodeIsHarvestedInTheRevit2022LayoutOnly()
    {
        Assert.True(GRepParserV2.HarvestsTail(4097, 0));
        Assert.False(GRepParserV2.HarvestsTail(4096, 1));
        using (UseFile(Shipped(), 8))
        {
            Assert.False(GRepParserV2.HarvestsTail(4097, 0));
            Assert.True(GRepParserV2.HarvestsTail(4097, 1));
        }
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(8, 8)]
    public void TheIdentifierWidthAndTheIdentifierReadFollowTheFile(int width, int bytes)
    {
        var shipped = Shipped();
        byte[] data = Id(width, 0x01020304L | High);

        using (UseFile(shipped, width))
        {
            Assert.True(TfBlockDeserializer.FileViewActive);
            Assert.Equal(bytes, TfBlockDeserializer.FileIdBytes);
            Assert.Equal(bytes, TfBlockDeserializer.IdWidthOfFile);
            // the part above the low half is not part of the key a decoder gets
            Assert.Equal(0x01020304, TfBlockDeserializer.ReadIdAt(data, 0));
            Assert.Equal(0x01020304, TfBlockDeserializer.FileIdKey(0x01020304L | High));
        }
        Assert.False(TfBlockDeserializer.FileViewActive);
    }

    /// <summary>The class and the identifier of an element are read in the layout of the file whatever file the process read before:
    /// the end of Element takes 35 bytes in Revit 2022 and 67 with 64-bit identifiers.</summary>
    [Fact]
    public void TheOwnClassOfAnElementIsReadInTheLayoutOfEachFileInAnyOrder()
    {
        const ushort run = 3708;
        static byte[] Block(int width)
        {
            using var buffer = new MemoryStream();
            return EndElementBlock(buffer, BeginElementBlock(buffer, width, 123), 123, run);
        }
        static void Read(int width)
        {
            byte[] block = Block(width);
            Assert.True(TfBlockDeserializer.TryExtractOwnElementClass(block, 0, BitConverter.ToUInt32(block, 8), run, out int owner));
            Assert.Equal(123, owner);
        }

        var shipped = Shipped();
        for (int round = 0; round < 2; round++)
        {
            using (UseFile(shipped, 8)) Read(8);
            Read(4);
            using (UseFile(shipped, 4)) Read(4);
        }
    }

    /// <summary>A scan that tries every position of a block reads mostly bytes that are no identifier: those get no key, so they do not end
    /// up among the identifiers of the file.</summary>
    [Fact]
    public void PeekingAtBytesThatAreNoIdentifierOfTheFileAllocatesNoKey()
    {
        var shipped = Shipped();
        long wide = High | 5, noIdentifier = BitConverter.DoubleToInt64Bits(12.5);
        var ids = new ElementIdMap([new ElemTableLayout.Row(wide, wide, 0, 0, 0)]);
        int known = ids.SourceIdsAsText()!.Count;

        using (UseFile(shipped, 8, ids: ids))
        {
            Assert.False(TfBlockDeserializer.TryPeekIdAt(Id(8, noIdentifier), 0, out _));
            Assert.True(TfBlockDeserializer.TryPeekIdAt(Id(8, wide), 0, out int key));
            Assert.Equal(ids.Key(wide), key);
            Assert.True(TfBlockDeserializer.TryPeekIdAt(Id(8, -9), 0, out int special));
            Assert.Equal(-9, special);
        }
        Assert.Equal(known, ids.SourceIdsAsText()!.Count);
        Assert.True(TfBlockDeserializer.TryPeekIdAt(U32(0x01020304), 0, out int narrow));
        Assert.Equal(0x01020304, narrow);
    }

    [Fact]
    public void AWideIdentifierGetsTheKeyOfTheFilesIdentifierMapAndANarrowOneStaysAsStored()
    {
        var shipped = Shipped();
        long wide = High | 5;
        var ids = new ElementIdMap([new ElemTableLayout.Row(wide, wide, 0, 0, 0)]);
        int key = ids.Key(wide);
        // the low half would be 5: only the map can give another key
        Assert.NotEqual(5, key);

        using (UseFile(shipped, 8, ids: ids))
        {
            Assert.Equal(key, TfBlockDeserializer.ReadIdAt(Id(8, wide), 0));
            Assert.Equal(key, TfBlockDeserializer.FileIdKey(wide));
        }
        // a four-byte file stores the key itself, whatever map is at hand
        using (UseFile(shipped, 4, ids: ids))
            Assert.Equal(5, TfBlockDeserializer.ReadIdAt(Id(4, 5), 0));
    }

    [Fact]
    public void ClassTagsAreTheOnesOfTheFileAndAClassTheFileLacksHasNoTag()
    {
        var shipped = Shipped();
        var own = Renumbered(shipped, 5000);
        var withoutClass = new SchemaDocument { Classes = [.. own.Classes.Where(c => c.Id != 1340 + 5000)] };

        using (UseFile(own, 8, shipped))
        {
            Assert.Equal((ushort)6340, TfBlockDeserializer.FileTagOf(1340));
            Assert.Equal((ushort)6340, TfBlockDeserializer.SignatureTag(1340));
            Assert.Equal((ushort)1340, TfBlockDeserializer.CanonicalTag(6340));
            // the record magic of the ElementHeader is the file's own tag, and the 2022 ones keep being accepted
            Assert.True(TfBlockDeserializer.IsRecordMagic(6340));
            Assert.True(TfBlockDeserializer.IsRecordMagic(0x053C));
            Assert.False(TfBlockDeserializer.IsRecordMagic(0));
        }
        using (UseFile(withoutClass, 8, shipped))
        {
            Assert.Equal((ushort)0, TfBlockDeserializer.FileTagOf(1340));
            // a signature no padding can match
            Assert.Equal((ushort)0xFFFD, TfBlockDeserializer.SignatureTag(1340));
            Assert.False(TfBlockDeserializer.IsRecordMagic(0));
        }
    }

    [Fact]
    public void AFieldTheFileDoesNotStoreIsAbsentAndOneItStoresIsNot()
    {
        var shipped = Shipped();
        // a file whose layer has no profile
        var own = WithFields(shipped, Class, fields => fields.Where(f => f.Name != "m_profileId"));
        using (UseFile(own, 8, shipped))
        {
            Assert.False(TfBlockDeserializer.FieldAbsentFromFile(Class, "m_materialId"));
            Assert.True(TfBlockDeserializer.FieldAbsentFromFile(Class, "m_profileId"));
        }
    }

    [Theory]
    [InlineData(4, 17)]
    [InlineData(8, 21)]
    public void TheSizeOfAFixedClassAndTheOffsetOfAFieldFollowTheFile(int width, int size)
    {
        var shipped = Shipped();
        using (UseFile(WithFixedClass(shipped), width, shipped))
        {
            Assert.Equal((size, 0), TfBlockDeserializer.FixedShapeInFile(Class, "m_real"));
            Assert.Equal((size, 8), TfBlockDeserializer.FixedShapeInFile(Class, "m_count"));
            Assert.Equal((size, 12), TfBlockDeserializer.FixedShapeInFile(Class, "m_flag"));
            Assert.Equal((size, 13), TfBlockDeserializer.FixedShapeInFile(Class, "m_link"));
            Assert.Null(TfBlockDeserializer.FixedShapeInFile(Class, "m_notStored"));
        }
    }

    [Fact]
    public void ALowKindPointerTakesFourBytesWhateverTheIdentifierWidth()
    {
        var shipped = Shipped();
        // a pointer of the low kind 3 is stored in four bytes even in a file of 64-bit identifiers
        var own = WithFields(shipped, Class, _ => [Field("m_real", 7), Field("m_ptr", 14, 3, 20), Field("m_flag", 1)]);
        using (UseFile(own, 8, shipped))
        {
            Assert.Equal((13, 0), TfBlockDeserializer.FixedShapeInFile(Class, "m_real"));
            Assert.Equal((13, 12), TfBlockDeserializer.FixedShapeInFile(Class, "m_flag"));
        }
    }

    [Fact]
    public void AClassWithAFieldOfNoFixedWidthHasNoFixedShape()
    {
        var shipped = Shipped();
        var own = WithFields(shipped, Class, _ => [Field("m_real", 7), Field("m_text", 8)]);
        using (UseFile(own, 8, shipped))
            Assert.Null(TfBlockDeserializer.FixedShapeInFile(Class, "m_real"));
    }

    [Fact]
    public void ACapturedViewComesBackAfterTheScopeOfTheFileHasEnded()
    {
        var shipped = Shipped();
        Func<IDisposable> back;
        using (UseFile(shipped, 8)) back = TfBlockDeserializer.CaptureView();

        Assert.False(TfBlockDeserializer.FileViewActive);
        using (back())
        {
            Assert.True(TfBlockDeserializer.FileViewActive);
            Assert.Equal(8, TfBlockDeserializer.FileIdBytes);
        }
        Assert.False(TfBlockDeserializer.FileViewActive);
    }

    [Fact]
    public void ACaptureWithoutAFileViewChangesNothing()
    {
        var back = TfBlockDeserializer.CaptureView();
        using (UseFile(Shipped(), 8))
        {
            // the view of the caller stays in force while the empty scope is entered and left
            using (back()) Assert.True(TfBlockDeserializer.FileViewActive);
            Assert.True(TfBlockDeserializer.FileViewActive);
        }
    }
}
