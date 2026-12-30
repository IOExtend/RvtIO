using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file with its own schema stores the GUID of a shared parameter in ParamElemExternal.m_externalParamKey.</summary>
public class SharedParameterGuidTests
{
    [Theory]
    [InlineData("00112233-4455-6677-8899-aabbccddeeff", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)] // some models hold a definition with an empty key
    public void TheGuidIsTheStoredKeyAndNotTheUniqueIdInTheTypeId(string stored, bool given)
    {
        static SchemaField Field(string name, byte type, int? reference = null) => new(name, type, 0, 0, null, reference, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "GUIDvalue", 0, 1, [Field("m_guid", 9)], []),
                new(2, "ExternalParamKey", 0, 1, [Field("m_guidValue", 14, reference: 1)], []),
                new(3, "ParamElemExternal", 0, 1, [Field("m_externalParamKey", 14, reference: 2)], []),
            ],
        };
        byte[] payload = [3, 0, .. Guid.Parse(stored).ToByteArray()];
        var reader = new WideNativeParams(schema);
        var walk = reader.Walker.Run(payload, 0, payload.Length, 3);
        Assert.True(walk.Exact, walk.Error);
        var definition = reader.Build(walk, 3)!;
        definition.Fields["2870:m_pParamDef.class"] = 606;
        definition.Fields["301:m_paramElemId"] = 501;
        definition.Fields["301:m_groupElemId"] = -1;
        definition.StringFields["301:m_caption"] = "Mark";
        definition.StringFields["301:m_typeId"] = "revit.local.shared:ffeeddccbbaa99887766554433221100000001f5-1.0.0";
        var state = new ParsingState();
        state.ElemClassIdx[501] = 2873;
        state.NativeParams[501] = definition;

        Assert.Equal(given ? Guid.Parse(stored) : null, UserParameterCatalog.Build(state).Definitions[501].SharedGuid);
    }
}
