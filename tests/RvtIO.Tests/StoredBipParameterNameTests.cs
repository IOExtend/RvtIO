using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A stored built-in id that has no name is named by its number in a Revit 2022 file, and has no name in a file read by its own
/// schema (the exports write it as Param_&lt;id&gt;).</summary>
public class StoredBipParameterNameTests
{
    private const int UnnamedBuiltIn = -1140313;

    [Fact]
    public void MakeStoredBipParam_OfAnUnnamedBuiltIn_KeepsTheNumberAsNameByDefault()
    {
        var parameter = BipHelpers.MakeStoredBipParam(UnnamedBuiltIn, StorageType.Double, 1.0, hasNoRevitValue: false);

        Assert.Equal(UnnamedBuiltIn.ToString(), parameter.DefinitionName);
    }

    [Fact]
    public void MakeStoredBipParam_OfAnUnnamedBuiltIn_HasNoNameWhenTheFileHasItsOwnSchema()
    {
        var parameter = BipHelpers.MakeStoredBipParam(UnnamedBuiltIn, StorageType.Double, 1.0, hasNoRevitValue: false, unnamedBuiltIn: true);

        Assert.Null(parameter.DefinitionName);
    }
}
