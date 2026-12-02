using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class LegacyStairPlanTests
{
    [Theory]
    [InlineData(42, true, false, true)]
    [InlineData(999, true, false, false)]
    [InlineData(42, false, false, false)]
    [InlineData(42, true, true, false)]
    public void ReadsOnlyReciprocallyOwnedStairSketchLines(int owner, bool validLines, bool duplicate, bool expected)
    {
        var state = new ParsingState();
        Record(3111, 42);
        Record(3122, 43);
        if (duplicate) Record(3122, 43);

        var plans = StairComponentSource.LegacyPlans(state);
        if (!expected)
        {
            Assert.Null(plans);
            return;
        }

        var pair = Assert.Single(plans!);
        Assert.Equal(42, pair.Key);
        Assert.Equal(11, pair.Value.TopLevelId);
        Assert.Equal(new TfBlockDeserializer.StairPlanLine[]
        {
            new(0, 1, 2, 1, 0),
            new(0, 2, 2, 2, 0),
            new(0, 3, 2, 3, 0),
        }, pair.Value.Lines);

        void Record(ushort cls, int id)
        {
            var data = Frame(cls, id, owner, validLines);
            StairComponentSource.RecordLegacyPlan(state, data, 0, (uint)(data.Length - 16), cls, (uint)id);
        }
    }

    [Theory]
    [InlineData(11, false, true)]
    [InlineData(11, true, false)]
    [InlineData(10, false, false)]
    public void UpperHiddenLinePlanDrawsSavedStairEvenBelowItsViewDepth(int levelId, bool hidden, bool expected)
    {
        const int stairId = 42, viewId = 30;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 30.0));
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, 8));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, new Element { Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
                BoundingBox = [0, 0, 0, 2, 2, 10] }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            ViewHiddenElements = hidden ? new Dictionary<int, HashSet<int>> { [viewId] = [stairId] } : null,
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(11, [new(0, 1, 2, 1, 2), new(0, 2, 2, 2, 3)]),
            },
        });

        var content = PlanPrinter.CollectLevel(document, levelId, viewId);
        if (!expected)
        {
            Assert.Null(content);
            return;
        }

        Assert.NotNull(content);
        Assert.Equal(2, content.LegacyStairLines!.Count);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.Equal(2, page.Content.Split("0.6667 0.6667 0.6667 RG\n", StringSplitOptions.None).Length - 1);
    }

    private static byte[] Frame(ushort cls, int id, int owner, bool validLines)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const ushort line = 1736;
        writer.Write(id);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(cls);
        foreach (var field in TfBlockDeserializer.SerializationFields(cls)!)
        {
            switch (field.Name)
            {
                case "m_id": writer.Write(id); break;
                case "m_docAccess": writer.Write(1u); break;
                case "m_bottomId": writer.Write(10); break;
                case "m_topId": writer.Write(11); break;
                case "m_stairsSymbolId": writer.Write(43); break;
                case "m_stairsId": writer.Write(owner); break;
                case "m_orderedRisers":
                    writer.Write(1u);
                    foreach (var child in TfBlockDeserializer.SerializationFields(2241)!)
                        if (child.Name == "m_pRiserCurve") Pointer(); else Zero(child);
                    break;
                case "m_leftBoundaryGRepCurves":
                case "m_rightBoundaryGRepCurves":
                    writer.Write(1u);
                    Pointer();
                    break;
                default: Zero(field); break;
            }
        }
        if (cls == 3122)
            for (int i = 1; i <= 3; i++)
            {
                writer.Write(new byte[16]); // GInfo
                writer.Write(0.0); writer.Write(validLines ? 2.0 : 0.0);
                writer.Write(0.0); writer.Write((double)i); writer.Write(0.0);
                writer.Write(1.0); writer.Write(0.0); writer.Write(0.0);
            }
        writer.Write(0u);
        byte[] data = stream.ToArray();
        byte[] size = BitConverter.GetBytes((uint)(data.Length - 16));
        size.CopyTo(data, 8);
        size.CopyTo(data, data.Length - 4);
        return data;

        void Pointer()
        {
            writer.Write(uint.MaxValue);
            writer.Write(line);
        }

        void Zero(TfBlockDeserializer.TfField field)
        {
            if (field.Mods >> 4 is 5 or 6) { writer.Write(0u); return; }
            if (field.Type == 14)
            {
                if (field is { Ref: not null and not 20, Mods: 0 })
                    foreach (var child in TfBlockDeserializer.SerializationFields(field.Ref.Value)!) Zero(child);
                else writer.Write(0u);
                return;
            }
            int width = field.Type switch { 1 or 2 or 3 => 1, 4 or 5 or 6 => 4, 7 or 10 or 13 => 8, 9 => 16,
                _ => throw new InvalidOperationException() };
            writer.Write(new byte[width * (field.Mods == 16 ? field.Cnt!.Value : 1)]);
        }
    }
}
