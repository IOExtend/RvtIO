using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Checks a written file before it is published: every planned record is in it, and every built-in value that was asked for
/// is in the place the reader takes it from. A value in a place the reader ignores is a failed edit, not a saved one.</summary>
internal static class ParameterReadBack
{
    internal static void Verify(string path, PartitionFraming.Tags tags, int idWidth, IReadOnlyList<ParameterWriter.Edit> edits,
        ParameterWriter.Pending planned)
    {
        // Edits apply in order, so the last one for a parameter is the value the file has to show.
        var final = edits.Where(HasElementValue).GroupBy(edit => (edit.ElementId, edit.ParameterId)).Select(group => group.Last()).ToArray();
        var owners = final.Select(edit => (ulong)edit.ElementId).ToHashSet();
        var records = new Dictionary<ulong, (int Partition, byte[] Body)>();
        var headers = new Dictionary<(ulong Owner, int Partition), byte[]>();
        var missing = planned.Records.Keys.ToHashSet();

        using var root = RootStorage.OpenRead(path);
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            var key = (partition, record.Block, record.Channel, record.Owner);
            if (planned.Records.TryGetValue(key, out var edit) && record.Body.Span.SequenceEqual(edit.Body.Span))
                missing.Remove(key);
            if (record.Block != 0 || !owners.Contains(record.Owner))
                return;
            if (record.Channel == 101)
                headers[(record.Owner, partition)] = record.Body.ToArray();
            else if (record.Channel == 102 && (!records.TryGetValue(record.Owner, out var latest) || partition > latest.Partition))
                records[record.Owner] = (partition, record.Body.ToArray());
        }, new ParameterWriter.Pending());

        if (missing.Count != 0)
            throw ParameterWriter.Unverified($"The edited record of element {missing.First().Owner} is not in the written file.");
        if (final.Length == 0)
            return;
        var schema = TfSchemaReader.Read(root) ?? throw ParameterWriter.Unverified("The schema of the written file could not be read.");
        foreach (var edit in final)
            edit.NameRefusal(() =>
            {
                if (!records.TryGetValue((ulong)edit.ElementId, out var record))
                    throw ParameterWriter.Unverified("The element is not in the written file.");
                if (!Shows(schema, record.Body, headers.GetValueOrDefault(((ulong)edit.ElementId, record.Partition)), edit))
                    throw ParameterWriter.Unverified("The written file does not show the requested value.");
            });
    }

    // Walls, openings, levels and names of datums have writers of their own that check the geometry they change.
    private static bool HasElementValue(ParameterWriter.Edit edit) => !edit.UserDefined && edit.Value is not null
        && edit.Parameter is not (BuiltInParameter.DATUM_TEXT or BuiltInParameter.LEVEL_ELEV)
        && !WallHeightWriter.IsWallOrOpeningParameter(edit.Parameter);

    private static bool Shows(SchemaDocument schema, byte[] body, byte[]? header, ParameterWriter.Edit edit)
    {
        var walker = new WideBlockWalker(schema, (c, f) => (c.Name, f.Name) switch
        {
            ("Element", "m_pParamValueSetAString" or "m_pParamValueSetDouble" or "m_pParamValueSetElementId") => f.Name,
            ("ParamValueDouble" or "ParamValueInt" or "ParamValueAString" or "ParamValueElementId", "m_paramId" or "m_value") => f.Name,
            ("ElementHeader", "m_categroryId") => f.Name,
            _ => NativeTextField.CaptureKey(edit.ParameterId, c, f) ?? LoadedFamilyParameterWriter.CaptureKey(c, f),
        }, []);
        int tag = body.Length < 2 ? -1 : BinaryPrimitives.ReadUInt16LittleEndian(body);
        var walk = walker.Run(body, 0, body.Length, tag);
        int? category = null;
        if (header is { Length: >= 2 })
            category = (int?)UserParameterWriter.Integer(walker.Run(header, 0, header.Length,
                BinaryPrimitives.ReadUInt16LittleEndian(header), rootOnly: true), "m_categroryId");

        var (storage, matches) = Expected(edit);
        var values = new List<WideBlockWalker.Capture>();
        if (ParameterWriter.FindValue(walker, walk, edit, storage) is { } row)
        {
            if (row.Id.QueueIndex >= WideNativeParams.LeadingParameterStoreCount(walker, walk))
                return false;
            values.Add(row.Value);
        }
        if (NativeTextField.Find(walker, walk, edit.ParameterId, walker.Class(tag)?.Name, category) is { } field)
            values.Add(field);
        // The reader takes a built-in value from the family store only for the parameters in this list.
        if (NativeNamedParameters.VerifiedIds.Contains((int)edit.ParameterId)
            && walk.Captures.Any(c => c.DeclaringClass == "NamedParam" && c.Field == "m_paramId" && c.Integer == edit.ParameterId))
            values.Add(LoadedFamilyParameterWriter.FindRow(
                LoadedFamilyParameterWriter.ReadStore(walker, walk, "FamilySymbol.m_pParams"), edit.ParameterId, 0)!.Value(storage));
        // Two places with different values are refused too: which one Revit shows is not known.
        return values.Count != 0 && values.TrueForAll(matches);
    }

    private static (StorageType Storage, Predicate<WideBlockWalker.Capture> Matches) Expected(ParameterWriter.Edit edit)
    {
        if (edit.Parameter == BuiltInParameter.ALL_MODEL_COST)
        {
            double cost = BinaryPrimitives.ReadDoubleLittleEndian(ParameterWriter.EncodeCost(edit.Value!));
            return (StorageType.Double, value => value.Real == cost && Parameter.IsSetDouble(value.Real));
        }
        if (edit.Parameter is BuiltInParameter.ALL_MODEL_IMAGE or BuiltInParameter.ALL_MODEL_TYPE_IMAGE)
        {
            long image = ImportedImageReference.ReadId(edit.Value!);
            return (StorageType.ElementId, value => value.Integer == image);
        }
        return (StorageType.String, value => value.Text == edit.Value);
    }
}
