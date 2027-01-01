using System.Text;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The schema-driven field walk of an element block with 64-bit ids (<see cref="WideBlockWalker"/>): hand-made blocks in the
/// grammar of Revit 2025 files, then Test_2025.rvt against the current profile (names and walk coverage).</summary>
public class WideBlockWalkerTests
{
    private const int IdentifierId = 1, ElementIdId = 2, StoreId = 3, BaseId = 4, DerivedId = 5;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null, int? fixedCount = null) =>
        new(name, type, mods, 0, fixedCount, reference, null, null);

    private static SchemaDocument Schema() => new()
    {
        Classes =
        [
            new(IdentifierId, "Identifier", 0, 2, [Field("m_id64", 11)], []),
            new(ElementIdId, "ElementId", 0, 1, [Field("m_id", 14, 0, IdentifierId)], []),
            new(StoreId, "Store", 0, 1, [Field("m_value", 4)], []),
            new(BaseId, "Base", 0, 1,
                [Field("m_pStore", 14, 1), Field("m_id", 14, 0, ElementIdId), Field("m_flag", 1)], []),
            new(DerivedId, "Derived", BaseId, 1,
                [Field("m_name", 8, 96), Field("m_point", 7, 16, null, 3), Field("m_ids", 14, 80, ElementIdId),
                 Field("m_back", 14, 3), Field("m_short", 3)], []),
        ],
    };

    private static byte[] Block(ushort classId, Action<BinaryWriter> body)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write(classId);
        body(w);
        return stream.ToArray();
    }

    private static void Text(BinaryWriter w, string s) { w.Write((uint)s.Length); w.Write(Encoding.Unicode.GetBytes(s)); }

    private static byte[] DerivedBlock(bool withStore, bool unknownTag = false) => Block(DerivedId, w =>
    {
        if (withStore) { w.Write(0xFFFFFFFFu); w.Write((ushort)(unknownTag ? 999 : StoreId)); } else w.Write(0u);   // m_pStore
        w.Write(4711L);                                                     // m_id (64 bits)
        w.Write((byte)1);                                                   // m_flag
        Text(w, "Wall");                                                    // m_name
        w.Write(1.5); w.Write(2.5); w.Write(3.5);                           // m_point
        w.Write(2u); w.Write(10L); w.Write(-1L);                            // m_ids
        w.Write(1u);                                                        // m_back
        w.Write((short)7);                                                  // m_short (2 bytes)
        if (withStore) w.Write(42);                                         // the queued Store
    });

    private static WideBlockWalker Walker(IEnumerable<string>? records = null) =>
        new(Schema(), (declaring, field) => declaring.Name + "." + field.Name, records ?? []);

    [Fact]
    public void WalkRental_ClearsFailedAndQueuedStateBeforeReuse()
    {
        var walker = Walker(["Store"]);
        var queued = DerivedBlock(withStore: true);
        var empty = DerivedBlock(withStore: false);
        using var outstanding = walker.RentWalk();
        WideBlockWalker.Walk first;
        using (var rented = walker.RentWalk())
        {
            first = walker.Run(queued, 0, queued.Length - 1, DerivedId,
                trackQueueLinks: true, reusable: rented.Value);
            Assert.False(first.Exact);
            Assert.NotNull(first.Error);
            Assert.Single(first.Queue);
            Assert.Single(first.QueueLinks!);
            Assert.NotSame(first, outstanding.Value);
        }

        using var again = walker.RentWalk();
        var restored = walker.Run(empty, 0, empty.Length, DerivedId, reusable: again.Value);
        var fresh = walker.Run(empty, 0, empty.Length, DerivedId);
        Assert.Same(first, restored);
        Assert.True(restored.Exact, restored.Error);
        Assert.Null(restored.StopField);
        Assert.Null(restored.StopClass);
        Assert.Null(restored.QueueLinks);
        Assert.Empty(restored.Queue);
        Assert.Empty(restored.QueueStart);
        Assert.Empty(restored.Records);
        Assert.Equal(fresh.Captures, restored.Captures);
    }

    [Fact]
    public void WalkRental_RecyclesOnlyTransientRecordValuesAcrossBlocks()
    {
        var schema = Schema();
        schema.Classes.Add(new(6, "Inline", 0, 1, [Field("m_stores", 14, 80, StoreId)], []));
        var walker = new WideBlockWalker(schema, (_, _) => null, ["Store"]);
        var inline = Block(6, w => { w.Write(2u); w.Write(11); w.Write(12); });
        var queued = DerivedBlock(withStore: true);

        Dictionary<string, object?> transient;
        using (var rental = walker.RentWalk(recycleRecordValues: true))
        {
            var partial = walker.Run(inline, 0, inline.Length - 1, 6, reusable: rental.Value);
            Assert.NotNull(partial.Error);
            transient = Assert.Single(partial.Records).Values;
            Assert.Equal("Inline.m_stores", transient[WideBlockWalker.RootFieldKey]);
        }

        Dictionary<string, object?> retained;
        using (var rental = walker.RentWalk())
        {
            var walk = walker.Run(queued, 0, queued.Length, DerivedId, reusable: rental.Value);
            Assert.True(walk.Exact, walk.Error);
            retained = Assert.Single(walk.Records).Values;
            Assert.Same(transient, retained);
            Assert.False(retained.ContainsKey(WideBlockWalker.RootFieldKey));
        }

        using var next = walker.RentWalk(recycleRecordValues: true);
        var full = walker.Run(inline, 0, inline.Length, 6, reusable: next.Value);
        Assert.True(full.Exact, full.Error);
        Assert.Equal(11L, full.Records[0].Values["m_value"]);
        Assert.Equal(12L, full.Records[1].Values["m_value"]);
        Assert.Equal(42L, retained["m_value"]);
    }

    [Theory]
    [InlineData(4, 9d, 2d, 4d, 7d)]
    [InlineData(5, 0.5d, 1d, 4d, 2d)]
    // equal parameters are the full turn; an explicit full curve gives the same length
    [InlineData(5, 1d, 1d, 4d, 8 * Math.PI)]
    [InlineData(5, 0d, 2 * Math.PI, 4d, 8 * Math.PI)]
    // a tiny sweep keeps its stored length: 0.5 ft and 2 ft, the 152.4 mm and 609.6 mm of the report
    [InlineData(5, 0d, 5e-13, 1e12, 0.5)]
    [InlineData(5, 0d, 2e-12, 1e12, 2d)]
    // an unset radius is not a length
    [InlineData(5, 0d, 1d, 1e30, null)]
    [InlineData(6, 0, Math.PI, 4d, 12.5663508238776)]
    [InlineData(4, double.NaN, 2d, 4d, null)]
    public void CurveElementLength_UsesItsOwnedCurveFromTheSourceSchema(int curveClass, double start,
        double end, double radius, double? expected)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "CurveElem", 0, 1, [Field("m_pOther", 14, 1), Field("m_pCurveDriver", 14, 1)], []),
                new(2, "CurveDriver", 0, 1, [Field("m_pCrv", 14, 1)], []),
                new(3, "GCurve", 0, 1, [Field("m_endParams", 7, 16, fixedCount: 2)], []),
                new(4, "GLine", 3, 1, [], []),
                new(5, "GArc", 3, 1, [Field("m_radius", 7)], []),
                new(6, "GEllipse", 3, 1, [Field("m_xLen", 7), Field("m_yLen", 7)], []),
            ],
        };
        var block = Block(1, w =>
        {
            static void Pointer(BinaryWriter writer, int classId)
            {
                writer.Write(uint.MaxValue);
                writer.Write((ushort)classId);
            }
            Pointer(w, 5);
            Pointer(w, 2);
            w.Write(0d);
            w.Write(2d);
            w.Write(3d);
            Pointer(w, curveClass);
            w.Write(start);
            w.Write(end);
            if (curveClass == 5) w.Write(radius);
            if (curveClass == 6) { w.Write(4d); w.Write(4d); }
        });
        var reader = new WideNativeParams(schema, captureCurveLengths: true);
        var walk = reader.Walker.Run(block, 0, block.Length, 1, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var actual = reader.CurveElementLength(walk);
        if (expected is double length) Assert.Equal(length, actual!.Value, 9);
        else Assert.Null(actual);

        var truncated = reader.Walker.Run(block, 0, block.Length - 1, 1, trackQueueLinks: true);
        Assert.Null(reader.CurveElementLength(truncated));
    }

    [Theory]
    [InlineData(150_000u, true)]            // longer than any fixed limit, but in the body: read
    [InlineData(150_001u, false)]           // one character more than the body holds
    [InlineData(0x80000000u, false)]        // twice the count overflows 32 bits
    [InlineData(0xFFFFFFFFu, false)]
    public void Walk_ReadsATextAsLongAsItsCount_AndStopsAtOneLongerThanTheBody(uint count, bool exact)
    {
        var schema = new SchemaDocument { Classes = [new(1, "Note", 0, 1, [Field("m_text", 8, 0x60)], [])] };
        var block = Block(1, w => { w.Write(count); w.Write(new byte[2 * 150_000]); });
        var walk = new WideBlockWalker(schema, (declaring, field) => declaring.Name + "." + field.Name, []).Run(block, 0, block.Length, 1);

        Assert.Equal(exact, walk.Exact);
        Assert.Equal(exact ? null : "end of payload", walk.Error);
    }

    // The size tables of one family may hold more than a million cells, each an object of its own.
    [Fact]
    public void Walk_ReadsMoreThanAMillionQueuedObjects()
    {
        const int half = 600_000;
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Cell", 0, 1, [Field("m_value", 1)], []),
                new(2, "Table", 0, 1, [Field("m_first", 14, 0x51), Field("m_second", 14, 0x51)], []),
            ],
        };
        var block = Block(2, w =>
        {
            for (int array = 0; array < 2; array++)
            {
                w.Write(half);
                for (int i = 0; i < half; i++) { w.Write(0xFFFFFFFFu); w.Write((ushort)1); }
            }
            w.Write(new byte[2 * half]);
        });

        var walk = new WideBlockWalker(schema, (_, _) => null, []).Run(block, 0, block.Length, 2);

        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(2 * half, walk.Queue.Count);
    }

    [Fact]
    public void Walk_ReadsAClassReferenceAsATwoByteClassTag()
    {
        // the shape of ElementHeader.m_classDef: an inline structure whose only field is a class reference (type 10)
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "ClassDefinitionRef", 0, 1, [Field("m_ref", 10)], []),
                new(2, "Header", 0, 1, [Field("m_classDef", 14, 0, 1), Field("m_next", 4)], []),
            ],
        };
        var block = Block(2, w => { w.Write((ushort)0x1234); w.Write(77); });
        var walk = new WideBlockWalker(schema, (declaring, field) => declaring.Name + "." + field.Name, []).Run(block, 0, block.Length, 2);

        Assert.True(walk.Exact, walk.Error);
        var captures = walk.Captures.ToDictionary(c => c.Key);
        Assert.Equal(0x1234, captures["ClassDefinitionRef.m_ref"].Integer);
        Assert.Equal(77, captures["Header.m_next"].Integer);
    }

    [Fact]
    public void Walk_ConsumesAllFieldKindsToTheLastByte()
    {
        var block = DerivedBlock(withStore: true);
        var walk = Walker().Run(block, 0, block.Length, DerivedId);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal([StoreId], walk.Queue);
        var captures = walk.Captures.ToDictionary(c => c.Key);
        Assert.Equal(4711, captures["Base.m_id"].Integer);
        Assert.Equal(1, captures["Base.m_flag"].Integer);
        Assert.Equal("Wall", captures["Derived.m_name"].Text);
        Assert.Equal(2.5, captures["Derived.m_point@1"].Real);
        Assert.Equal(2, captures["Derived.m_ids#"].Integer);
        Assert.Equal(StoreId, captures["Base.m_pStore"].Integer);
        Assert.Equal(7, captures["Derived.m_short"].Integer);
        Assert.Equal(42, captures["Store.m_value"].Integer);
        var backReference = captures["Derived.m_back"];
        Assert.Equal(1, backReference.Integer);
        Assert.Equal(1u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(backReference.ValueOffset)));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public void CapturedFixedArrayKeepsItsKeysAndValuesAcrossWalks(int count)
    {
        var schema = new SchemaDocument
        {
            Classes = [new(1, "Mesh", 0, 1, [Field("fixed", 4, 16, fixedCount: count)], [])],
        };
        var walker = new WideBlockWalker(schema, (_, field) => field.Name, []);
        var bytes = Block(1, writer =>
        {
            for (int index = 0; index < count; index++) writer.Write(index);
        });

        var first = walker.Run(bytes, 0, bytes.Length, 1);
        var second = walker.Run(bytes, 0, bytes.Length, 1);

        Assert.True(first.Exact, first.Error);
        Assert.Equal(first.Captures, second.Captures);
        Assert.Equal(count, second.Captures.Count);
        Assert.Equal($"fixed@{count - 1}", second.Captures[^1].Key);
        Assert.Equal(count - 1, second.Captures[^1].Integer);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UncapturedFixedWidthArraysKeepTheFollowingFieldAndTheFailureOffset(bool truncated, bool captureFirst)
    {
        var schema = new SchemaDocument
        {
            Classes = [new(1, "Mesh", 0, 1,
                [Field("fixed", 7, 16, fixedCount: 2),
                 Field("triangles", 13, 80) with { Args = [Field("", 3, 16, fixedCount: 3)] },
                 Field("tail", 4)], [])],
        };
        var block = Block(1, writer =>
        {
            writer.Write(1.5);
            writer.Write(2.5);
            writer.Write(2u);
            for (short index = 0; index < (truncated ? 5 : 6); index++) writer.Write(index);
            if (!truncated) writer.Write(77);
        });
        var walker = new WideBlockWalker(schema, (_, field) =>
            field.Name == "tail" || (captureFirst && field.Name == "triangles") ? field.Name : null, []);
        var fast = walker.Run(block, 0, block.Length, 1);
        walker.StepBudget = 100;
        var scalar = walker.Run(block, 0, block.Length, 1);

        Assert.Equal(!truncated, fast.Exact);
        Assert.Equal(scalar.Position, fast.Position);
        Assert.Equal(scalar.Error, fast.Error);
        Assert.Equal(scalar.StopField, fast.StopField);
        Assert.Equal(scalar.Captures, fast.Captures);
        if (!truncated) Assert.Equal(77, Assert.Single(fast.Captures, v => v.Key == "tail").Integer);
        if (captureFirst)
        {
            Assert.Equal(2, Assert.Single(fast.Captures, v => v.Key == "triangles#").Integer);
            Assert.Equal(2, Assert.Single(fast.Captures, v => v.Key == "triangles@0/2").Integer);
            Assert.DoesNotContain(fast.Captures, v => v.Key.StartsWith("triangles@1", StringComparison.Ordinal));
        }

        walker.StepBudget = 1;
        Assert.Equal("step budget", walker.Run(block, 0, block.Length, 1).Error);
    }

    [Fact]
    public void WalkCanOmitQueueBoundariesAndUncapturedText()
    {
        var block = DerivedBlock(withStore: true);
        var walker = new WideBlockWalker(Schema(), (declaring, field) => declaring.Name + "." + field.Name, []);
        var full = walker.Run(block, 0, block.Length, DerivedId, trackQueueLinks: true);
        walker = new WideBlockWalker(Schema(), (declaring, field) =>
            field.Name == "m_name" ? null : declaring.Name + "." + field.Name, []);
        var lean = walker.Run(block, 0, block.Length, DerivedId, trackQueueLinks: true, recordQueueBoundaries: false);

        Assert.True(lean.Exact, lean.Error);
        Assert.Equal(full.Position, lean.Position);
        Assert.Equal(full.Queue, lean.Queue);
        Assert.Equal(full.QueueStart, lean.QueueStart);
        Assert.Equal(full.QueueLinks, lean.QueueLinks);
        Assert.Single(full.QueueCountAtStart);
        Assert.Single(full.QueueEnd);
        Assert.Empty(lean.QueueCountAtStart);
        Assert.Empty(lean.QueueEnd);
        Assert.Equal(full.Captures.Where(value => value.Key != "Derived.m_name"), lean.Captures);
    }

    [Theory]
    [InlineData(3u, 4u, 3u, true)]
    [InlineData(4u, 3u, 4u, false)]
    [InlineData(3u, 4u, 5u, false)]
    [InlineData(3u, 3u, 3u, false)]
    public void GeometryArchiveHandlesFollowTheFirstReferenceBeforeTheOwningPointer(uint forward, uint firstOwner, uint secondOwner,
        bool canonical)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Geometry", 0, 1,
                    [Field("m_document", 14, 3), Field("m_forward", 14, 3), Field("m_first", 14, 1), Field("m_second", 14, 1)], []),
                new(2, "Node", 0, 1, [Field("m_value", 4)], []),
            ],
        };
        var block = Block(1, writer =>
        {
            writer.Write(1u);
            writer.Write(forward);
            writer.Write(firstOwner);
            writer.Write((ushort)2);
            writer.Write(secondOwner);
            writer.Write((ushort)2);
            writer.Write(17);
            writer.Write(23);
        });
        var walker = new WideBlockWalker(schema, (_, _) => null, []);
        var walk = walker.Run(block, 0, block.Length, 1, traceArchiveReferences: true);

        Assert.True(walk.Exact);
        Assert.Equal(new WideBlockWalker.ArchiveReference[]
        {
            new(2, -1, 1), new(6, -1, forward), new(10, -1, firstOwner, 0), new(16, -1, secondOwner, 1),
        }, walk.ArchiveReferences);
        Assert.Equal(canonical, GElementArchiveHandles.IsCanonical(walk));
    }

    [Fact]
    public void Walk_RecordsWhereEachCapturedValueStartsAndWhereAQueuedObjectIsExpected()
    {
        var block = DerivedBlock(withStore: true);
        var walk = Walker().Run(block, 0, block.Length, DerivedId);
        var captures = walk.Captures.ToDictionary(c => c.Key);
        Assert.Equal(4711L, BitConverter.ToInt64(block, captures["Base.m_id"].ValueOffset));
        Assert.Equal(1, block[captures["Base.m_flag"].ValueOffset]);
        Assert.Equal(2.5, BitConverter.ToDouble(block, captures["Derived.m_point@1"].ValueOffset));
        Assert.Equal(42, BitConverter.ToInt32(block, captures["Store.m_value"].ValueOffset));

        // A text starts at its length, an array at its count.
        var name = captures["Derived.m_name"];
        Assert.Equal(4u, BitConverter.ToUInt32(block, name.ValueOffset));
        Assert.Equal("Wall", Encoding.Unicode.GetString(block, name.ValueOffset + sizeof(uint), 8));
        Assert.Equal(2u, BitConverter.ToUInt32(block, captures["Derived.m_ids#"].ValueOffset));

        // A pointer starts at its handle and names the position of its object in the queue.
        var store = captures["Base.m_pStore"];
        Assert.Equal(uint.MaxValue, BitConverter.ToUInt32(block, store.ValueOffset));
        Assert.Equal(0, store.QueuePosition);
        Assert.Equal(StoreId, walk.Queue[store.QueuePosition]);

        // A capture the walker makes without reading a field of its own has no offset.
        Assert.All(walk.Captures.Where(c => c.Key.EndsWith("m_short")), c => Assert.Equal(-1, c.ValueOffset));
    }

    [Fact]
    public void Walk_CapturesTheOffsetOfThePackedGeometryFlags()
    {
        var schema = new SchemaDocument
        {
            Classes = [new(1, "GInfo", 0, 1, [Field("m_controlCommand", 4), Field("m_flags", 5)], [])],
        };
        var block = Block(1, w => { w.Write(2); w.Write(0x80004000u); });
        var walker = new WideBlockWalker(schema, (declaring, field) => declaring.Name + "." + field.Name, []);
        var walk = walker.Run(block, 0, block.Length, 1);

        Assert.True(walk.Exact, walk.Error);
        var flags = Assert.Single(walk.Captures, c => c.Key == "GInfo.m_flags");
        Assert.Equal(sizeof(ushort) + sizeof(int), flags.ValueOffset);
        Assert.Equal(0x80004000u, BitConverter.ToUInt32(block, flags.ValueOffset));
    }

    [Fact]
    public void Walk_WithRootOnlyReadsTheFieldsOfTheElementAndStopsBeforeItsQueuedObjects()
    {
        var block = DerivedBlock(withStore: true);
        var root = Walker().Run(block, 0, block.Length, DerivedId, rootOnly: true);
        Assert.True(root.RootRead);
        Assert.False(root.Exact);
        Assert.Null(root.Error);
        Assert.Equal([StoreId], root.Queue);
        var captures = root.Captures.ToDictionary(c => c.Key);
        Assert.Equal(4711, captures["Base.m_id"].Integer);
        Assert.Equal(7, captures["Derived.m_short"].Integer);
        Assert.DoesNotContain("Store.m_value", captures.Keys);

        var full = Walker().Run(block, 0, block.Length, DerivedId);
        Assert.True(full.Exact, full.Error);
        Assert.True(full.Captures.Count > root.Captures.Count);
    }

    [Fact]
    public void Walk_CapturesTheGuidOfAnExternalParameterKeyAsText()
    {
        var guid = new Guid("50b3ce53-fa73-47a1-ae3e-75035a1f17dd");
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "GUIDvalue", 0, 1, [Field("m_guid", 9)], []),
                new(2, "ExternalParamKey", 0, 1, [Field("m_guidValue", 14, 0, 1)], []),
                new(3, "Holder", 0, 1, [Field("m_key", 14, 0, 2), Field("m_next", 4)], []),
            ],
        };
        var block = Block(3, w => { w.Write(guid.ToByteArray()); w.Write(77); });
        var walk = new WideBlockWalker(schema, (declaring, field) => declaring.Name + "." + field.Name, []).Run(block, 0, block.Length, 3);

        Assert.True(walk.Exact, walk.Error);
        var key = Assert.Single(walk.Captures, c => c.Key == "Holder.m_key");
        Assert.Equal(CaptureKindText, key.Kind);
        Assert.Equal(guid.ToString(), key.Text);
        Assert.Equal(77, Assert.Single(walk.Captures, c => c.Key == "Holder.m_next").Integer);
    }

    private const WideBlockWalker.CaptureKind CaptureKindText = WideBlockWalker.CaptureKind.Text;

    [Fact]
    public void RoomPhase_IsReadWhenTheFieldIsACapturedKey()
    {
        const int roomId = 3;
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(IdentifierId, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(ElementIdId, "ElementId", 0, 1, [Field("m_id", 14, 0, IdentifierId)], []),
                new(roomId, "RoomElem", 0, 1, [Field("m_phaseId", 14, 0, ElementIdId)], []),
            ],
        };
        var fields = new WideNativeParams(schema);
        var block = Block(roomId, w => w.Write(5L));
        var walk = fields.Walker.Run(block, 0, block.Length, roomId);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(5, fields.RoomPhase(walk, roomId));
    }

    [Fact]
    public void Walk_NullPointerQueuesNothing()
    {
        var block = DerivedBlock(withStore: false);
        var walk = Walker().Run(block, 0, block.Length, DerivedId);
        Assert.True(walk.Exact, walk.Error);
        Assert.Empty(walk.Queue);
        Assert.Equal(0, walk.Captures.Single(c => c.Key == "Base.m_pStore").Integer);
    }

    [Theory]
    [InlineData(0xFFFFFFFFu, 0)]       // an empty array: the host type is zero
    [InlineData(0u, 0)]
    [InlineData(2u, 7)]                // the first entry
    public void Walk_FamilyHostType_IsTheFirstEntryOrZeroForAnEmptyArray(uint count, int first)
    {
        const int familyId = 6;
        var schema = new SchemaDocument { Classes = [new(familyId, "Family", 0, 1, [Field("m_refTypeIds", 4, 80)], [])] };
        var block = Block(familyId, w =>
        {
            w.Write(count);
            for (uint i = 0; i < (count == 0xFFFFFFFFu ? 0 : count); i++) w.Write(i == 0 ? 7 : 9);
        });
        var walk = new WideBlockWalker(schema, (declaring, field) => declaring.Name + "." + field.Name, []).Run(block, 0, block.Length, familyId);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(first, walk.Captures.Single(c => c.Key == "Family.m_refTypeIds@0").Integer);
    }

    [Fact]
    public void Walk_ShortBlockFailsInsteadOfGuessing()
    {
        var block = DerivedBlock(withStore: true);
        var walk = Walker().Run(block, 0, block.Length - 2, DerivedId);
        Assert.False(walk.Exact);
        Assert.NotNull(walk.Error);
        Assert.True(walk.RootRead);       // the root fields were complete, the queued object was not
    }

    [Fact]
    public void Walk_ClassTagOutsideTheSchemaFails()
    {
        var block = DerivedBlock(withStore: true, unknownTag: true);
        var walk = Walker().Run(block, 0, block.Length, DerivedId);
        Assert.False(walk.Exact);
        Assert.Contains("class tag 999", walk.Error);
        Assert.False(walk.RootRead);
    }

    [Fact]
    public void Walk_RecordClassesAreReturnedInStoredOrder()
    {
        var block = DerivedBlock(withStore: true);
        var walk = Walker(["Store"]).Run(block, 0, block.Length, DerivedId);
        var record = Assert.Single(walk.Records);
        Assert.Equal(StoreId, record.ClassId);
        Assert.Equal(0, record.QueueIndex);
        Assert.Equal(42L, record.Values["m_value"]);
    }

    [Fact]
    public void Walk_ThatStopsInTheRootFields_NamesTheFieldAndTheRootClass()
    {
        var block = DerivedBlock(withStore: true);
        // the payload ends inside the text of m_name: tag 2, m_pStore 6, m_id 8, m_flag 1, text length 4, then 3 of the 8 text bytes
        var walk = Walker().Run(block, 0, 24, DerivedId);
        Assert.Equal("end of payload", walk.Error);
        Assert.Equal("Derived.m_name", walk.StopField);
        Assert.Equal(-1, walk.StopQueueIndex);
        Assert.Equal("Derived", walk.StopClass);
    }

    [Fact]
    public void Walk_ThatStopsInAQueuedObject_NamesItsFieldItsIndexAndItsClass()
    {
        var block = DerivedBlock(withStore: true);
        var walk = Walker().Run(block, 0, block.Length - 2, DerivedId);
        Assert.Equal("end of payload", walk.Error);
        Assert.Equal("Store.m_value", walk.StopField);
        Assert.Equal(0, walk.StopQueueIndex);
        Assert.Equal("Store", walk.StopClass);
    }

    [Fact]
    public void Walk_WithoutAnError_OrStoppedBeforeAnyField_HasNoStopField()
    {
        var block = DerivedBlock(withStore: true);
        var exact = Walker().Run(block, 0, block.Length, DerivedId);
        Assert.Null(exact.StopField);
        Assert.Equal(-1, exact.StopQueueIndex);
        Assert.Null(exact.StopClass);

        var unknown = Walker().Run(block, 0, block.Length, 999);
        Assert.Equal("class 999 has no schema", unknown.Error);
        Assert.Null(unknown.StopField);
        Assert.Equal(-1, unknown.StopQueueIndex);
        Assert.Null(unknown.StopClass);
    }

    // nested: every item holds a field of its own, which must not be named as the stop of the array around it
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Walk_StepBudget_StopsACountedArrayOfFieldlessItems_AndTheDefaultChangesNothing(bool limited, bool nested)
    {
        const int emptyId = 1, holderId = 2, pairId = 3;
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(emptyId, "Empty", 0, 1, [], []),
                new(holderId, "Holder", 0, 1, [Field("m_items", 14, 80, nested ? pairId : emptyId)], []),
                new(pairId, "Pair", 0, 1, [Field("a", 14, 0, emptyId)], []),
            ],
        };
        // 1000 items that take no byte: the payload ends right behind the count
        var block = Block(holderId, w => w.Write(1000u));
        var walker = new WideBlockWalker(schema, (_, _) => null, []);
        if (limited) walker.StepBudget = 100;

        var walk = walker.Run(block, 0, block.Length, holderId);

        Assert.Equal(limited ? "step budget" : null, walk.Error);
        Assert.Equal(!limited, walk.Exact);
        Assert.Equal(limited ? "Holder.m_items" : null, walk.StopField);
    }


    private sealed class Test2025Fixture
    {
        public Test2025Fixture()
        {
            var reader = new RvtFileReader();
            Info = reader.Read(TestFileFixture.FindTestFile("Test_2025.rvt"));
            State = reader.LastParsingState!;
        }

        public Model.RevitFileInfo Info { get; }
        public Internal.ParsingState State { get; }
    }

    private static readonly Lazy<Test2025Fixture> Real = new(() => new Test2025Fixture());

    /// <summary>The current profile element names (MeshProbe elems, column elemName) of elements of Test_2025.rvt, one per kind of name owner.</summary>
    [SkippableTheory]
    [InlineData(311u, "Level 1")]
    [InlineData(694u, "Ceiling")]
    [InlineData(23u, "Default")]
    [InlineData(24u, "Default Wall")]
    [InlineData(1049u, "M_Section Head - Filled")]
    [InlineData(1141u, "Metric Callout")]
    [InlineData(1647u, "Overhead Lines")]
    [InlineData(1951u, "Plan Swing")]
    [InlineData(397u, "Exterior - Brick on Mtl. Stud")]
    [InlineData(54538u, "Exterior - Block on Mtl. Stud")]
    [InlineData(195169u, "1")]
    [InlineData(195239u, "2")]
    public void Test2025_OwnNamesEqualReference(uint id, string name)
    {
        Assert.Equal(name, Real.Value.State.WideNames[id]);
    }

    [SkippableFact]
    public void Test2025_EveryElementTableRowHasADecodedRootBlock()
    {
        var state = Real.Value.State;
        // 8,342 of 8,342 root blocks consumed to the last byte; the element table has 8,342 rows
        Assert.Equal(state.ElemTable.Count, state.NativeParams.Count);
        // the stores of a material or property set element sit behind objects of the element (a second set of stores), not in the leading
        // run of the queue: 215 of 8,342 elements
        Assert.InRange(state.NativeParams.Values.Count(np => !np.RootParameterStoresComplete), 1, state.NativeParams.Count / 20);
        Assert.True(state.NativeParams.Values.All(np => np.TailWalkComplete));
        Assert.All(state.NativeParams, pair => Assert.Equal((int)pair.Key, pair.Value.Fields["m_id"]));
    }

    [SkippableFact]
    public void Test2025_DocumentUnitsAreReadFromTheFile()
    {
        var state = Real.Value.State;
        Assert.NotNull(state.OwnDocumentUnitOptions);
        Assert.Equal(136, state.OwnDocumentUnitOptions!.Value.Options.Length);
        Assert.NotNull(state.OwnDocumentUnitConversions);
        Assert.NotNull(Real.Value.Info.SerializedFormatSettings);
    }
}
