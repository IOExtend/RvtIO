using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A null Parameters list must keep failing element parameter lookups instead of reading as empty.</summary>
public class ElementParameterLookupTests
{
    [Fact]
    public void NullParameterListThrowsInLookups()
    {
        var element = new Element { Parameters = null! };
        Assert.Throws<NullReferenceException>(() => element.LookupParameter("ELEM_TYPE_PARAM"));
        Assert.Throws<NullReferenceException>(() => element.LookupParameter(BuiltIns.BuiltInParameter.WALL_KEY_REF_PARAM));
        Assert.Throws<NullReferenceException>(() => element.GetParameters("ELEM_TYPE_PARAM"));
        Assert.Throws<NullReferenceException>(() => element.FamilyTypeId);
    }

    [Fact]
    public void NullParameterListThrowsWhenResolvingZeroElementIds()
    {
        var info = new RevitFileInfo { Elements = [new Element { Id = 1, Parameters = null! }] };
        Assert.Throws<NullReferenceException>(() => Parameter.ResolveZeroElementIds(info));
    }
}
