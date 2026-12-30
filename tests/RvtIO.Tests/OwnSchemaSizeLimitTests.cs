using System.Reflection;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The class schema comes from the file, so the sizes and counts it declares are not to be trusted: a schema made to
/// overflow a size or to need endless work is refused, not followed.</summary>
public class OwnSchemaSizeLimitTests
{
    private const int Class = 738, First = 12000;

    // The shipped table with the fields of one class changed and classes only the file has added, numbered from First.
    private static SchemaDocument With(SchemaDocument shipped, IEnumerable<SchemaField> extra, params SchemaField[][] added)
    {
        var own = WithFields(shipped, Class, fields => fields.Concat(extra));
        for (int i = 0; i < added.Length; i++) own.Classes.Add(new SchemaClass(First + i, "OnlyInFile" + i, 0, 1, [.. added[i]], []));
        return own;
    }

    // Six levels of classes, each naming the next one 400 times (the most fields a schema may declare); the last has no field.
    private static SchemaField[][] Pyramid(int first) =>
    [
        .. Enumerable.Range(1, 6).Select(next => Enumerable.Range(0, 400).Select(i => Field("f" + i, 14, 0, first + next)).ToArray()),
        [],
    ];

    // The read runs on its own thread, so that endless work fails the test and does not hang the run.
    private static T Within<T>(Func<T> read)
    {
        var task = new Task<T>(read, TaskCreationOptions.LongRunning);
        task.Start(TaskScheduler.Default);
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        return task.Result;
    }

    [Fact]
    public void ASizeBeyondTheIntegerRangeIsNoSize()
    {
        var shipped = Shipped();
        // 50,000 times 85,900 bytes: 32,704 in 32 bits
        var own = With(shipped, [Field("m_extra", 14, 0x10, First, 50_000)], [Field("m_bytes", 1, 0x10, null, 85_900)]);
        using (UseFile(own, 8, shipped))
        {
            Assert.Null(TfBlockDeserializer.FixedShapeInFile(Class, "m_layerWidth"));
            Assert.Equal(0, Call("CompoundLayerSize", TfBlockDeserializer.SerializationFields(Class)));
        }
    }

    [Fact]
    public void SizesThatOnlyTogetherLeaveTheIntegerRangeAreNoSize()
    {
        var shipped = Shipped();
        // 400 fields of 10,737,500 bytes: 32,704 in 32 bits
        var own = With(shipped, Enumerable.Range(0, 400).Select(i => Field("m_extra" + i, 14, 0x10, First, 125)),
            [Field("m_bytes", 1, 0x10, null, 85_900)]);
        using (UseFile(own, 8, shipped))
        {
            Assert.Null(TfBlockDeserializer.FixedShapeInFile(Class, "m_layerWidth"));
            Assert.Equal(0, Call("CompoundLayerSize", TfBlockDeserializer.SerializationFields(Class)));
        }
    }

    [Fact]
    public void ALayerWithASmallFieldOnlyTheFileHasKeepsItsSize()
    {
        var shipped = Shipped();
        int plain;
        using (UseFile(shipped, 8, shipped)) plain = (int)Call("CompoundLayerSize", TfBlockDeserializer.SerializationFields(Class))!;
        using (UseFile(With(shipped, [Field("m_extra", 14, 0x10, First, 3)], [Field("m_bytes", 1, 0x10, null, 5)]), 8, shipped))
            Assert.Equal(plain + 15, Call("CompoundLayerSize", TfBlockDeserializer.SerializationFields(Class)));
    }

    [Fact]
    public void TheSizeOfAClassNamedManyTimesIsWorkedOutOnce()
    {
        var shipped = Shipped();
        var own = With(shipped, [Field("m_extra", 14, 0, First)], Pyramid(First));
        using (UseFile(own, 8, shipped))
        {
            var fields = TfBlockDeserializer.SerializationFields(Class)!;
            Assert.True(Within(() => (int)Call("CompoundLayerSize", fields)!) > 0);
        }
    }

    [Fact]
    public void ACountOfItemsWithoutBytesDoesNotKeepTheReadBusy()
    {
        var shipped = Shipped();
        var own = With(shipped, [Field("m_extra", 14, 0x10, First, 100_000)], [Field("m_items", 14, 0x10, First + 1, 100_000)], []);
        using (UseFile(own, 8, shipped))
        {
            var failure = Within(() => Record.Exception(() => Call("ReadInlineStruct", Cursor(new byte[256]), Class, new List<(ushort, uint)>(), 0, null)));
            Assert.Equal("DecodeFail", failure?.GetType().Name);
        }
    }

    [Fact]
    public void TheGeometryReaderStopsAtTheSameLimit()
    {
        var shipped = Shipped();
        var own = With(shipped, [Field("m_extra", 14, 0x10, First, 100_000)], [Field("m_items", 14, 0x10, First + 1, 100_000)], []);
        var read = typeof(GRepParserV2).GetMethod("ReadInlineStruct", BindingFlags.NonPublic | BindingFlags.Static)!;
        using (UseFile(own, 8, shipped))
        {
            var cursor = new GRepParserV2.Cur { D = new byte[256], End = 256 };
            var failure = Within(() => Record.Exception(() => read.Invoke(null, [cursor, Class, 0])));
            Assert.Equal("DecodeStop", failure?.InnerException?.GetType().Name);
            Assert.True(cursor.EmptyItems > TfBlockDeserializer.MaxEmptyItems);
        }
    }

    [Fact]
    public void ProbesOfABlockShareALimitOfItemsWithoutBytes()
    {
        var cursor = new GRepParserV2.Cur { EmptyItems = 5 };
        int total = 0, probes = 0;
        while (cursor.EmptyItems <= TfBlockDeserializer.MaxEmptyItems && probes++ < 1000)
        {
            int before = cursor.EmptyItems;
            cursor.EmptyItems += 400_000;
            total += 400_000;
            cursor.ForgetProbeEmptyItems(before);
            if (probes <= 20) Assert.Equal(5, cursor.EmptyItems); // ordinary probes leave no trace
        }
        Assert.InRange(total, 10 * TfBlockDeserializer.MaxEmptyItems, 13 * TfBlockDeserializer.MaxEmptyItems);
    }

    [Fact]
    public void TheGeometryGraphStopsAtTheSameLimit()
    {
        int empty = Shipped().Classes.First(c => c.Base == 0 && c.Fields.Count == 0).Id;
        var layout = OwnGraphicsLayouts.Layout(8, 0, (2007, fields =>
            [.. Enumerable.Repeat(OwnGraphicsLayouts.StoredField("m_nothing", 14, 0, empty), TfBlockDeserializer.MaxEmptyItems + 1), .. fields]));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        OwnGraphicsLayouts.Open(writer, 93, 0);
        writer.Write(new byte[4096]);
        byte[] bytes = OwnGraphicsLayouts.Close(stream, writer);
        using (TfBlockDeserializer.UseFile(layout, null))
        {
            Assert.Null(TfBlockDeserializer.ExtractOwnGElementGeometryGraph(bytes, 0, BitConverter.ToUInt32(bytes, 8), 2007, out var failure));
            // stopped among the fields without bytes, not at the end of the block behind them
            Assert.StartsWith("field:2007:~m_nothing:", failure);
        }
    }

    [Fact]
    public void AFewItemsWithoutBytesAreRead()
    {
        var shipped = Shipped();
        var own = With(shipped, [Field("m_extra", 14, 0x10, First, 1000), Field("m_last", 4)], Array.Empty<SchemaField>());
        using (UseFile(own, 8, shipped))
        {
            int size = TfBlockDeserializer.FixedShapeInFile(Class, "m_last")!.Value.Size;
            var cursor = Cursor(new byte[256]);
            Call("ReadInlineStruct", cursor, Class, new List<(ushort, uint)>(), 0, null);
            Assert.Equal(size, PositionOf(cursor));
        }
    }

    // A reference of Revit 2022 to an element identifier that the file declares as a class of one byte.
    private static SchemaDocument WithShortReference(SchemaDocument shipped, int classId, string field)
    {
        var own = WithFields(shipped, classId, fields => fields.OrderBy(f => f.Name == field)
            .Select(f => f.Name == field ? f with { Ref = First } : f));
        own.Classes.Add(new SchemaClass(First, "OnlyInFile", 0, 1, [Field("m_byte", 1)], []));
        return own;
    }

    [Fact]
    public void AGInfoWhoseCategoryIsShorterThanAnIdentifierIsNotReadByTheFilesOffsets()
    {
        var shipped = Shipped();
        // the flags of a sketch curve and nothing behind the GInfo, whose one-byte category ends the data
        byte[] data = Bytes(new byte[8], U32(0x01080004), new byte[1]);
        using (UseFile(WithShortReference(shipped, 1247, "m_categoryId"), 8, shipped))
        {
            var shape = TfBlockDeserializer.GInfoLayout;
            Assert.True(shape.Category + 8 <= shape.Size);
            BlockParser.ExtractSketchCurve(data, 0, data.Length, 5, new Dictionary<uint, RvtIO.Model.LocationCurve>());
        }
    }

    [Theory]
    [InlineData("m_materialId")]
    [InlineData("m_profileId")]
    public void ALayerWhoseIdentifierIsShorterThanTheReaderTakesIsNoLayer(string field)
    {
        var shipped = Shipped();
        using (UseFile(WithShortReference(shipped, Class, field), 8, shipped))
            Assert.Equal(0, Call("CompoundLayerSize", TfBlockDeserializer.SerializationFields(Class)));
    }

    [Fact]
    public void AUnitFormatWhoseAccuracyIsShorterThanANumberIsNotReadBehindItsEnd()
    {
        var shipped = Shipped();
        var own = WithFields(shipped, 84, _ => [Field("m_roundingMethod", 4), Field("m_accuracy", 1)]);
        using (UseFile(own, 8, shipped))
            Assert.Null(Call("ReadFormatOptionOfFile", new byte[5], 0, 5));
    }

    private static SchemaDocument Header(SchemaDocument shipped, SchemaField[] info, SchemaField[] pair, params SchemaField[][] added)
    {
        var own = new SchemaDocument
        {
            Classes =
            [
                new(20, "Empty", 0, 1, [], []),
                new(21, "ElementRegenerationInfo", 0, 1, [.. info], []),
                new(22, "Pair", 0, 1, [Field("first", 14, 0, 21), .. pair], []),
                new(23, "Map", 0, 1, [Field("m_pairs", 14, 0, 22)], []),
                new(24, shipped.Classes.First(c => c.Id == 1340).Name, 0, 1, [Field("m_regenHistory", 14, 0, 23)], []),
            ],
        };
        for (int i = 0; i < added.Length; i++) own.Classes.Add(new SchemaClass(First + i, "OnlyInFile" + i, 0, 1, [.. added[i]], []));
        return own;
    }

    [Fact]
    public void AHistoryEntryWithoutBytesIsNoEntryAndTheRecordIsStillRead()
    {
        var shipped = Shipped();
        var own = Header(shipped, [Field("m_otherElementId", 14, 0, 20), Field("m_otherInt64", 14, 0, 20), Field("m_nAtomType", 14, 0, 20)],
            [Field("second", 14, 0, 20)]);
        var record = new ElementRecord { ElemId = 5, Body = Enumerable.Repeat((byte)1, 64).ToArray(), Subclass = 1 };
        using (UseFile(own, 8, shipped))
        {
            Assert.Null(TfBlockDeserializer.FileRegenEntryLength());
            Within(() => { RecordParser.ExtractBodyParams(record); return true; });
        }
    }

    [Fact]
    public void TheLengthOfAHistoryEntryIsLimitedAndWorkedOutOnce()
    {
        var shipped = Shipped();
        SchemaField[] info = [Field("m_otherElementId", 11), Field("m_otherInt64", 11), Field("m_nAtomType", 3)];
        using (UseFile(Header(shipped, info, [Field("second", 14, 0x10, First, 50_000)], [Field("m_bytes", 1, 0x10, null, 85_900)]), 8, shipped))
            Assert.Null(TfBlockDeserializer.FileRegenEntryLength());
        using (UseFile(Header(shipped, [.. info, Field("m_extra", 14, 0, First)], [Field("second", 4)], Pyramid(First)), 8, shipped))
            Assert.Equal(22, Within(() => TfBlockDeserializer.FileRegenEntryLength()));
    }
}
