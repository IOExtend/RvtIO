using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>
    /// What decides whether Revit lists "Offset from Host" and "Sill Height" for a family instance: the conditions of the groups of
    /// -1001364 and -1001361 in <c>CompactParameterListRules</c>, whose other facts a scene read does not keep. Also the symbolic
    /// representation and the structural material of a family, which decide on the connections and the stick symbol of its beams and columns.
    /// </summary>
    internal static void ApplyFamilyPlacement(TfBlockDeserializer.NativeParams np, Element element)
    {
        if (np.Fields.TryGetValue("1794:m_pCurveDriver", out int driver) && driver != 0)
            element.FamilyCurveDriver = driver == GenericInstanceCurveDriver
                && (np.Fields.GetValueOrDefault("1794:m_refs#") == 0 || np.Fields.GetValueOrDefault("1794:m_useOffsetPos") == 0)
                    ? FamilyCurveDriverKind.Generic : FamilyCurveDriverKind.Other;
        // The curve class decides whether a beam lists its Orientation (an arc does not); see the scene's framing rule.
        if (np.CapturedStringFields?.TryGetValue("87:m_pCrv", out string? sourceCurve) == true)
            element.FamilyDriverCurveClass = sourceCurve;
        else if (np.Fields.TryGetValue("87:m_pCrv", out int curve))
            element.FamilyDriverCurveClass = curve == 0 ? null : TfClassNames.NameOf(curve) ?? "";
        // A stored driver whose curve was not read is neither a null curve nor a known class: the empty name keeps it unknown.
        else if (driver != 0)
            element.FamilyDriverCurveClass = "";
        if (np.Fields.TryGetValue("1794:m_refs#", out int referenceCount))
        {
            element.InstanceReferenceCount = referenceCount;
            if (referenceCount == 0) element.InstanceIsAdaptiveComponent = false;
            else if (np.Fields.TryGetValue("1794:m_refs@0", out int firstReference))
                element.InstanceIsAdaptiveComponent = firstReference == TfClassNames.IdOf("FlexGeomInstFamRef");
        }

        // A driven, work plane based or connected instance has no "Moves With Nearby Elements"; the flag it shows is m_useOffsetPos.
        // Only a decoded zero counts: a field that was not read is not known to be zero.
        bool StoredZero(string field) => np.Fields.TryGetValue(field, out int value) && value == 0;
        if (np.Fields.TryGetValue("1794:m_refs#", out int references)
            && np.Fields.TryGetValue("1794:m_pCurveDriver", out int decodedDriver) && decodedDriver == 0
            && StoredZero("1794:m_workPlaneBased") && StoredZero("1794:m_useOffsetPos")
            && StoredZero("1794:m_pConnectorManager"))
            element.InstanceIsUnanchored = references == 0;
        element.MiddleElevationAtEnd = np.Fields.GetValueOrDefault("602:m_iEndReference") == 1;
        element.InstanceHasNoConnectors = StoredZero("1794:m_pConnectorManager");
        if (np.Fields.TryGetValue("1773:m_inPlace", out int placed) && np.Fields.TryGetValue("1772:m_refTypeIds@0", out int hostType)
            && (placed != 0 || hostType == 0))
            element.UnhostedFamilyIsInPlace = placed != 0;

        // An id that was not read stays null: it is not the -1 of an instance without a host or level.
        int? Id(string field) => np.Fields.TryGetValue(field, out int id) ? id : null;
        if (np.Fields.ContainsKey("1794:m_masterSymbolId"))
            element.Placement = new Model.InstancePlacement(
                np.CapturedDoubleFields?.TryGetValue("1795:m_elevation", out double elevation) == true && double.IsFinite(elevation) ? elevation : null,
                Id("m_assocLevelId"), Id("m_scheduleOnlyLevelId"), Id("m_hostId"),
                np.Fields.GetValueOrDefault("1794:m_workPlaneBased") != 0) { CurveDriverIsNull = StoredZero("1794:m_pCurveDriver") };
        if (np.Fields.TryGetValue("1773:m_lightSourceDefBits", out int light) && light != 0) element.FamilyLightSourceBits = light;
        element.FamilyElevationIsFixed = np.Fields.GetValueOrDefault("1772:m_elevationFixed") != 0 && np.Fields.GetValueOrDefault("1773:m_inPlace") == 0;

        if (np.Fields.TryGetValue("1773:m_eSymbolicRepType", out int representation)) element.FamilySymbolicRepresentation = representation;
        if (np.Fields.TryGetValue("1773:m_eStructMaterialType", out int material)) element.FamilyStructuralMaterialType = material;

        if (!np.Fields.TryGetValue("1772:m_refTypeIds@0", out int host) || !np.Fields.TryGetValue("1772:m_elevationFixed", out int elevationFixed)
            || !np.Fields.TryGetValue("1772:m_bHasAnyDummyRefs", out int dummyReferences) || !np.Fields.TryGetValue("1773:m_inPlace", out int inPlace)
            || !np.Fields.TryGetValue("1773:m_categoryId", out int category) || !np.Fields.TryGetValue("1773:m_isCurtainPanel", out int curtainPanel)
            || !np.Fields.TryGetValue("1773:m_isCrvDriven", out int curveDriven) || !np.Fields.TryGetValue("1773:m_is2d", out int is2d)
            || !np.Fields.TryGetValue("1773:m_isModel", out int isModel)) return;
        bool isCurtainMember = curtainPanel != 0 || category == CurtainMullionCategory;
        element.FamilyInstancesHaveHostOffset = elevationFixed == 0 && inPlace == 0 && isModel != 0 && is2d == 0 && !isCurtainMember
            && category != ModelGroupCategory && !(category == StructuralFramingCategory && curveDriven != 0)
            && host is 0 or GenericHost && (dummyReferences == 0 || host == GenericHost);
        element.FamilyInstancesHaveSill = elevationFixed == 0 && inPlace == 0 && !isCurtainMember && host == WallHost;
    }

    private const int GenericInstanceCurveDriver = 920, WallHost = 1, GenericHost = 7;
    private const int CurtainMullionCategory = -2000171, ModelGroupCategory = -2000127, StructuralFramingCategory = -2001320;
}
