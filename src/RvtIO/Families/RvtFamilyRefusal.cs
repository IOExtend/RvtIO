namespace RvtIO.Families;

/// <summary>Why a type of a family has no geometry.</summary>
/// <param name="Code">A stable code, such as <c>not-computed</c>.</param>
/// <param name="Detail">What in the family it names, empty when there is nothing to name.</param>
public sealed record RvtFamilyRefusal(string Code, string Detail = "");
