namespace RvtIO.Model
{
    /// <summary>Everything the reader decodes from one Revit file.</summary>
    public partial class RevitFileInfo
    {
        /// <summary>A copy that shares all members with this instance; the caller replaces what it changes.</summary>
        internal RevitFileInfo ShallowCopy() => (RevitFileInfo)MemberwiseClone();

        internal IReadOnlyList<GridAxis> CurvedGridAxes { get; set; } = [];
        internal IReadOnlySet<int>? GridChainMemberIds { get; set; }
        /// <summary>The decoded internal elevation of the project base point, in feet; null if not read.</summary>
        internal double? ProjectBasePointElevationFeet { get; set; }
        /// <summary>Levels whose elevation <c>ApplyComputedHeights</c> inferred from the walls based on them. The value is an
        /// estimate, not a stored Revit value, so the placement of stair copies does not use it.</summary>
        internal HashSet<int> InferredLevelElevationIds { get; } = [];
        internal bool IsStandaloneFamily { get; set; }
        /// <summary>The owner family of a family document, as a key of <see cref="Elements"/>; null for a project.</summary>
        internal int? FamilyOwnerId { get; set; }
        /// <summary>What the family document records about its own elements; null for a project.</summary>
        internal Families.FamilyData? Family { get; set; }

        /// <summary>The type catalogue given for a family document (<see cref="RvtReaderOptions.FamilyTypeCatalog"/>).</summary>
        internal Families.FamilyCatalog? FamilyCatalog { get; set; }
        /// <summary>The elements of the records outside the element table of a family file that lists those of its table only
        /// (one of another release than 2022 read in the 2022 layout): the forms of the families loaded into it, for the
        /// computation of its types. Null otherwise.</summary>
        internal List<Element>? LoadedFamilyElements { get; set; }
        /// <summary>Where the computation of the family types looks for an element.</summary>
        internal IEnumerable<Element> ElementsWithLoadedFamilies =>
            LoadedFamilyElements is { } loaded ? Elements.Concat(loaded) : Elements;
        /// <summary>Whether the faces were read with the points the file stores for their circles
        /// (<see cref="RvtReaderOptions.FineCircularEdges"/>).</summary>
        internal bool FineCircularEdges { get; set; }

        /// <summary>The basic file information.</summary>
        public FileMetadata Metadata { get; set; } = new();
        /// <summary>The project information.</summary>
        public ProjectInfo ProjectInfo { get; set; } = new();
        /// <summary>The transmission data, null when the file has none.</summary>
        public TransmissionInfo? TransmissionData { get; set; }

        /// <summary>
        /// Shared parameter-definition table, keyed by parameter definition id
        /// (negative for built-in params, positive for user/shared params).
        /// Every <see cref="Parameter"/> on an element references an entry here by its
        /// <see cref="Parameter.Id"/>; only the per-element <see cref="Parameter.Value"/>
        /// is stored inline. Populated by <see cref="BuildParameterDefinitionTable"/>
        /// before serialization to avoid repeating definitions across millions of params.
        /// </summary>
        public Dictionary<int, ParameterDefinition>? ParameterDefinitions { get; set; }

        /// <summary>All elements of the file.</summary>
        public List<Element> Elements { get; set; } = new();

        /// <summary>Public Extensible Storage on elements of loaded family documents, outside the main element collection.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<EmbeddedFamilyElementStorage>? EmbeddedFamilyExtensibleStorage { get; internal set; }

        internal Parsing.ElementIdMap? ElementIds { get; set; }

        /// <summary>Resolves any document-local element key to its original signed 64-bit ID.</summary>
        public long GetSourceElementId(int key) => ElementIds?.SourceId(key) ?? key;

        /// <summary>Exact decimal source IDs for keys remapped while reading the model.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<int, string>? SourceElementIds => ElementIds?.SourceIdsAsText();

        internal void AttachSourceElementIds(Action<Element>? archiveParameters = null)
        {
            if (ElementIds is not { } ids) return;
            long? WhenRemapped(int key)
            {
                long sourceId = ids.SourceId(key);
                return key == sourceId ? null : sourceId;
            }
            foreach (var element in Elements)
            {
                element.NativeId = WhenRemapped(element.Id);
                element.NativeTypeId = WhenRemapped(element.TypeId);
                element.NativeHostId = element.HostId is int host ? WhenRemapped(host) : null;
                int index = -1;
                foreach (var parameter in element.ReadParameters)
                {
                    index++;
                    if (parameter.StorageType == StorageType.ElementId && parameter.Value is int key)
                    {
                        long? sourceId = WhenRemapped(key);
                        if (parameter.NativeElementId != sourceId)
                            element.Parameters[index].NativeElementId = sourceId;
                    }
                }
                archiveParameters?.Invoke(element);
            }
        }

        /// <summary>The whole ElemTable was decoded and verified, so a parsed record without a row is a
        /// record the exporter never iterates (a deleted or embedded element), not an element lost to a damaged stream.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool ElemTableIsExact { get; set; }

        /// <summary>The file is of the 64-bit-id layout, whose element geometry is not decoded: the IFC exporter writes the products
        /// that have no bounding box as they are, without a representation.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool GeometryUndecoded { get; set; }

        /// <summary>The elements were read by the Revit 2022 layout, the only one that gives every asset reference of a material, so
        /// a material without one has no asset. The release is that of the stored layouts, which may be older than the saving
        /// release in <see cref="FileMetadata.RevitVersion"/>.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool MaterialAssetsComplete { get; set; }

        /// <summary>Puts the faces of an element back in the archive the reader left them in, once a reader has taken them out of it
        /// (<see cref="GeometryData.Faces"/> keeps a list it restores); null when the read archived no geometry.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal Action<Element>? ExportGeometryArchive { get; set; }

        /// <summary>The file has its own class schema that could not be read, so no element
        /// geometry was decoded.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool WideLayoutNotRewritten { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal bool SourceSchemaSceneGeometry { get; set; }

        /// <summary>GStyleElem id -> the ElementId of its GStyle material (-1 or 0 stand for no material) and the
        /// ElementId of its category, for the graphics styles whose block decoded exactly once. The material
        /// of a solid whose faces carry none comes from the style of the solid,
        /// and the solid is named after the category of that style.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (int Material, int Category)>? GraphicsStyles { get; set; }

        /// <summary>GStyleElem id -> the Object Styles row (category, owner, projection/cut type, pen number,
        /// color 0xBBGGRR, line pattern id), for the styles whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (int CategoryId, int OwnerId, int GStyleType, int PenNumber, int Color, int LinePatternId)>? GraphicsStylePens { get; set; }
        internal IReadOnlyDictionary<int, IReadOnlyList<Internal.ImportedCadGraphic>>? ImportedCadGraphics { get; set; }
        internal IReadOnlyDictionary<int, IReadOnlyList<Internal.StyledModelLine>>? AnalyticalMemberGraphics { get; set; }
        internal IReadOnlyDictionary<int, string>? ImportedCadFontNames { get; set; }

        /// <summary>The document's Line Weights table (the lowest-id PenWidthTableElem whose block decoded exactly
        /// once): model rows by inverted scale and the annotation pens, all widths in feet. Null when no table decoded.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal (Dictionary<int, double[]> ModelRows, double[] DraftPens)? PenWidthTable { get; set; }

        /// <summary>LinePatternElem id -> the line pattern (name and segments: data in feet, type 0 dash / 1 space /
        /// 2 dot), for the patterns whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (string Name, List<(double Data, int Type)> Segs)>? LinePatterns { get; set; }

        /// <summary>How the file stores its image blocks, for a file read by its own class schema; null for a Revit 2022 file.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal Parsing.ImageBlockLayout? ImageBlocks { get; set; }

        /// <summary>FamilySymbol id -> the linework of a title block family symbol in symbol feet, for the symbols
        /// whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, IReadOnlyList<(double X0, double Y0, double X1, double Y1, int StyleId)>>? TitleBlockLines { get; set; }

        /// <summary>FamilySymbol id -> the fixed texts of a title block family symbol in symbol feet, for the
        /// symbols whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockText>>? TitleBlockTexts { get; set; }

        /// <summary>FamilySymbol id -> annotation labels in symbol feet, for the symbols
        /// whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLabel>>? TitleBlockLabels { get; set; }
        internal IReadOnlyDictionary<int, double>? TitleBlockCapHeightsFeet { get; set; }
        internal IReadOnlyDictionary<int, double>? CircularDatumHeadRadiiFeet { get; set; }
        internal IReadOnlySet<int>? OpaqueSymbolLabelStyles { get; set; }
        internal IReadOnlySet<int>? RegularArialSymbolLabelStyles { get; set; }
        internal IReadOnlyList<PlanElevationMark>? PlanElevationMarks { get; set; }
        internal IReadOnlyDictionary<int, (int Head, int Tail)>? SectionMarkerSymbols { get; set; }

        internal sealed record PlanElevationMark(int Id, double X, double Y, int BodyId, double ArrowHalfAngle, bool Filled,
            IReadOnlyList<PlanElevationArrow> Arrows);

        /// <summary>One pointer of an elevation marker and the view it opens. The slot is its place among the four,
        /// counted clockwise from the one that points left on a marker that is not turned.</summary>
        internal sealed record PlanElevationArrow(int Slot, int Id, int ViewId, int SymbolId, double CoarserScale);

        /// <summary>ScheduleInstance element id -> the DBViewSchedule it shows and its top-left origin in sheet
        /// feet, for the instances whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (int ScheduleId, double Ox, double Oy)>? ScheduleInstances { get; set; }

        /// <summary>DBViewSchedule id -> its table definition (visible columns, category, show flags, grid and
        /// outline line styles, title-area rows and body sections), for the views whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, Parsing.TfBlockDeserializer.ScheduleTableDef>? ScheduleTables { get; set; }
        internal IReadOnlyDictionary<int, List<List<ScheduleCellValue>>>? EvaluatedScheduleRows { get; set; }

        internal readonly record struct ScheduleCellValue(string Text, bool? Boolean = null);

        /// <summary>Sheet element id -> the revision ids explicitly present on it, for the sheets whose block
        /// decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, IReadOnlyList<int>>? ScheduleSheetRevisions { get; set; }

        /// <summary>Section annotation element id -> its parent view and coarsest scale, for the sections whose
        /// block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (int ParentViewId, double CoarserScale, IReadOnlyList<double[]>? FrontCut)>? SectionViews { get; set; }

        /// <summary>Project site graphics from TrueNorth: the base elevation in feet and cut material element id.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal (double BaseFeet, int MaterialId)? SiteCutGraphics { get; set; }
        internal (int Method, int Units)? PropertyBearingFormat { get; set; }
        internal IReadOnlyDictionary<int, List<Parsing.TfBlockDeserializer.SiteContour>>? SiteContours { get; set; }
        internal sealed record SiteContourLabel(int ElementId, int SurfaceId, double[] Position, double[] Direction,
            double TextHeightFeet);
        internal IReadOnlyDictionary<int, List<SiteContourLabel>>? SiteContourLabels { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, Parsing.TfBlockDeserializer.ViewDatumExtents>? DatumExtents { get; set; }
        internal IReadOnlyDictionary<int, (double X, double Y)>? SectionTraceOrigins { get; set; }

        /// <summary>Upright view id -> section annotation id -> the ends of that section line the view moved.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, IReadOnlyDictionary<int, (double Head, double Tail)>>? SectionViewEnds { get; set; }

        /// <summary>Section annotation element id -> the view the section was drawn in, which keeps a section line of
        /// its own there.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, int>? SectionCreationViews { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, Parsing.TfBlockDeserializer.DatumHead>? DatumHeads { get; set; }

        /// <summary>Material element id -> its cut and surface fill pattern element ids (-1 when the material
        /// has no pattern of that kind), for the materials whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (int CutPatternId, int SurfacePatternId, int? SurfacePatternColor)>? MaterialPatterns { get; set; }
        internal IReadOnlyDictionary<int, int>? MaterialCutPatternColors { get; set; }

        /// <summary>Fill pattern element id -> its name and line families (angle, origin, shift/offset, dash list
        /// in the pattern's own feet), for the patterns whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (string Name, IReadOnlyList<Parsing.TfBlockDeserializer.PatternGrid> Grids)>? FillPatterns { get; set; }

        /// <summary>Plan view id -> its view range: five offsets in feet (cut plane, top clip, bottom clip, view
        /// depth, reserved) and the five level ids they are measured from, for the views whose PlanViewRange2
        /// block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, (double[] Offsets, int[] LevelIds)>? PlanViewRanges { get; set; }

        /// <summary>Grid type element id (GridAttributes root) -> the center-segment category id whose
        /// projection graphics style inks the grid's center line, for the types whose block decoded
        /// exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, int>? GridCenterCategories { get; set; }
        // An empty map records a decoded view without a room color scheme.
        internal IReadOnlyDictionary<int, IReadOnlyDictionary<string, uint>>? ViewRoomColors { get; set; }
        internal IReadOnlyDictionary<int, List<PlanDimension>>? PlanDimensions { get; set; }

        internal sealed record PlanDimension(int ElementId, int StyleId, double[] Origin, double[] Direction,
            IReadOnlyList<double[]> References, IReadOnlyList<double> Values)
        {
            internal IReadOnlyDictionary<int, PlanDimensionLabel>? Labels { get; init; }
            internal IReadOnlyDictionary<int, double>? WitnessGaps { get; init; }
            internal bool LeaderEnabled { get; init; }
            internal string? EqualityText { get; init; }
        }
        internal readonly record struct PlanDimensionLabel(double Along, double Across, string? Below);
        internal IReadOnlyDictionary<int, PlanDimensionStyle>? PlanDimensionStyles { get; set; }

        internal sealed record PlanDimensionStyle(double TextHeightFeet, int LineCategory, int TickCategory,
            double LineExtensionFeet, double WitnessExtensionFeet, double WitnessGapFeet, double TextGapFeet,
            double TickSizeFeet)
        {
            internal bool CurvedLeaderForMovedText { get; init; }
            /// <summary>The labels hide what is behind them.</summary>
            internal bool OpaqueText { get; init; }
            internal Parsing.TfBlockDeserializer.UnitFormatOption? AlternateFormatBelow { get; init; }
            /// <summary>The angle between the two strokes of an open arrow, in radians; 0 for diagonal ticks. The
            /// tick size is then the length of the arrow along the dimension line.</summary>
            internal double ArrowAngle { get; init; }
        }

        /// <summary>Plan view id -> the spot coordinates it shows.</summary>
        internal IReadOnlyDictionary<int, List<SpotCoordinate>>? SpotCoordinates { get; set; }

        /// <summary>A spot coordinate: the point it marks and the bend of its leader in model feet, the length of the
        /// horizontal shoulder from the bend to its symbol in model feet, and the north and east coordinates Revit
        /// saved for the point, in feet. Its text shows the north coordinate above the east one.</summary>
        internal sealed record SpotCoordinate(int ElementId, double[] Point, double[] Bend, double ShoulderLength,
            double North, double East, SpotCoordinateStyle Style);

        /// <summary>The type of a spot coordinate. Lengths are paper feet: the cap height of the text, its gap above the
        /// shoulder and the distance of its middle back from the symbol, and the length of the filled arrowhead, whose
        /// width angle is in radians. The symbol's curves and filled faces are in paper feet of its own plane.
        /// RegularArial tells that the text is in regular Arial, which Revit lays out with the system's metrics.</summary>
        internal sealed record SpotCoordinateStyle(double TextHeightFeet, double TextGapFeet, double TextOffsetFeet,
            string NorthIndicator, string EastIndicator, bool OpaqueText, bool RegularArial, int LineCategory,
            double ArrowSizeFeet, double ArrowAngle,
            IReadOnlyList<Internal.DetailSymbolCurve> SymbolCurves, IReadOnlyList<Internal.DetailSymbolFill> SymbolFills);

        internal IReadOnlyDictionary<int, List<CircularAnnotation>>? CircularAnnotations { get; set; }
        internal sealed record CircularAnnotation(double[] Transform, CircularAnnotationStyle Style);
        internal sealed record CircularAnnotationStyle(
            Parsing.TfBlockDeserializer.FamilyAnnotationArc Outline, int FillColor, int BorderColor, int BorderPen,
            Parsing.TfBlockDeserializer.TitleBlockText Text, string Value, double FontPoints, int TextColor, bool Bold)
        {
            internal bool UsesArialLayout { get; init; }
        }

        internal IReadOnlyDictionary<int, ViewportTitle>? ViewportTitles { get; set; }
        internal IReadOnlyDictionary<int, ViewportTitleStyle>? ViewportTitleStyles { get; set; }
        internal IReadOnlySet<int>? CircularCalloutHeads { get; set; }
        internal sealed record ViewportTitle(int SymbolId, bool ShowLabel, bool ShowExtensionLine, string? CustomScale);
        internal sealed record ViewportTitleStyle(
            IReadOnlyList<(Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints, bool Wrap)> Labels,
            IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLine> Lines,
            IReadOnlyList<Parsing.TfBlockDeserializer.FamilyAnnotationArc> Arcs);

        internal IReadOnlyDictionary<int, List<PlanOpeningTag>>? PlanOpeningTags { get; set; }
        internal IReadOnlyDictionary<int, PlanOpeningTagStyle>? PlanOpeningTagStyles { get; set; }
        // A saved tag of a door, window or wall. LeaderOffset is set for a wall tag with a straight leader: the signed
        // distance of the head from the wall line the leader runs back to.
        internal sealed record PlanOpeningTag(int ElementId, int SymbolId, double X, double Y, double? LeaderOffset = null);
        internal IReadOnlyDictionary<int, List<PlanLightingTag>>? PlanLightingTags { get; set; }
        internal sealed record PlanLightingTag(int ElementId, int SymbolId, double X, double Y);
        internal IReadOnlyDictionary<int, List<PlanWireTag>>? PlanWireTags { get; set; }
        internal sealed record PlanWireTag(int WireId, int SymbolId, double X, double Y);
        internal IReadOnlyDictionary<int, List<ElectricalEquipmentTag>>? ElectricalEquipmentTags { get; set; }
        internal sealed record ElectricalEquipmentTag(int ElementId, int SymbolId, double X, double Y, double Z);
        internal IReadOnlyDictionary<int, List<StructuralSectionTag>>? StructuralSectionTags { get; set; }
        internal IReadOnlyDictionary<int, StructuralSectionTagStyle>? StructuralSectionTagStyles { get; set; }
        internal sealed record StructuralSectionTag(int TagId, int TargetId, int SymbolId, int CategoryId, double[] Head,
            bool Vertical, double? StraightVerticalOffset, double[]? ElbowOffset, double[]? BoxAttachment);
        internal sealed record StructuralSectionTagStyle(Parsing.TfBlockDeserializer.TitleBlockLabel Label,
            double FontPoints, bool RegularArial, double LeaderGap, double ArrowSize, double ArrowAngle);
        internal IReadOnlyDictionary<int, List<SectionKeynote>>? SectionKeynotes { get; set; }
        internal IReadOnlyDictionary<int, SectionKeynoteStyle>? SectionKeynoteStyles { get; set; }
        internal sealed record SectionKeynote(int Id, int SymbolId, string Number, string Text, double[] Head,
            double[]? Elbow, double[]? End);
        internal sealed record SectionKeynoteStyle(Parsing.TfBlockDeserializer.TitleBlockLabel Label,
            double FontPoints, double[] Frame);
        internal IReadOnlyDictionary<int, List<SitePlantingTag>>? SitePlantingTags { get; set; }
        internal IReadOnlyDictionary<int, List<PlanOpeningTag>>? SitePropertyTags { get; set; }
        internal IReadOnlyDictionary<int, IReadOnlyList<(Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints)>>?
            SitePropertyTagStyles { get; set; }
        internal IReadOnlyDictionary<int, List<PlanOutlineAnnotation>>? PlanOutlineAnnotations { get; set; }
        internal sealed record PlanOutlineAnnotation(double[] Transform,
            IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLine> Lines,
            IReadOnlyList<Parsing.TfBlockDeserializer.FamilyAnnotationArc> Arcs);
        internal IReadOnlyDictionary<int, List<LegendSymbol>>? LegendSymbols { get; set; }
        internal sealed record LegendSymbol(int ElementId, double[] Transform,
            IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLine> Lines,
            IReadOnlyList<Parsing.TfBlockDeserializer.FamilyAnnotationArc> Arcs,
            IReadOnlyList<(Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints, string Sample)> Labels,
            IReadOnlyList<LegendFill> Fills);
        internal sealed record LegendFill(IReadOnlyList<(double X, double Y)> Ring, int Color);
        internal sealed record SitePlantingTag(int ElementId, int SymbolId, double X, double Y,
            (double X, double Y) Elbow, (double X, double Y) End);
        internal sealed record PlanOpeningTagStyle(
            Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints,
            IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLine> Lines,
            IReadOnlyList<Parsing.TfBlockDeserializer.FamilyAnnotationArc> Arcs);

        internal IReadOnlyDictionary<int, List<PlanRoomTag>>? PlanRoomTags { get; set; }
        internal IReadOnlyDictionary<int, PlanRoomTagStyle>? PlanRoomTagStyles { get; set; }
        internal sealed record PlanRoomTag(int RoomId, int SymbolId, double X, double Y,
            (double X, double Y)? LeaderAnchor, (double X, double Y)? LeaderEnd);
        internal sealed record PlanRoomTagStyle(
            IReadOnlyList<(Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints)> Labels,
            IReadOnlyList<Parsing.TfBlockDeserializer.TitleBlockLine> Lines);

        internal IReadOnlyDictionary<int, List<PlanNote>>? PlanNotes { get; set; }
        internal IReadOnlyDictionary<int, List<PlanStairPath>>? PlanStairPaths { get; set; }
        internal sealed record LegacyStairPlan(Parsing.TfBlockDeserializer.LegacyStairRoot Root,
            Parsing.TfBlockDeserializer.LegacyStairSymbol Symbol);
        internal IReadOnlyDictionary<int, Parsing.TfBlockDeserializer.SavedRailingPlanLoop[]>? LegacyRailingPlans { get; set; }
        internal IReadOnlyDictionary<int, LegacyStairPlan>? LegacyStairPlans { get; set; }
        /// <summary>By stair type id: the cap height in feet of the up and down labels and whether they hide what is behind them.</summary>
        internal IReadOnlyDictionary<int, (double CapHeight, bool Opaque)>? LegacyStairTextStyles { get; set; }
        internal sealed record PlanStairPath(int Id, int HostId, double ArrowSize, double ArrowAngle,
            string? DownText, double CapHeight, double TextX, double TextY, bool OpaqueText);
        internal IReadOnlyDictionary<int, HashSet<int>>? ViewHiddenElements { get; set; }
        internal IReadOnlyDictionary<int, HashSet<int>>? ViewHiddenCategories { get; set; }
        /// <summary>The detail items of each drafting or legend view from back to front, as the view stores them.</summary>
        internal IReadOnlyDictionary<int, IReadOnlyList<int>>? ViewDrawOrder { get; set; }
        /// <summary>The filters each view lists, in the stored order, with whether the view shows what they select.</summary>
        internal IReadOnlyDictionary<int, IReadOnlyList<ViewFilterSetting>>? ViewFilters { get; set; }
        /// <summary>The view filters of the file (ParameterFilterElement) by element id, those whose stored rules were read completely.</summary>
        internal IReadOnlyDictionary<int, ParameterFilter>? ParameterFilters { get; set; }
        /// <summary>A view's own design option choices (DesignOptionViewSettings.m_mOverridingOptions2), as stored id pairs.</summary>
        internal IReadOnlyDictionary<int, IReadOnlyList<(int, int)>>? ViewDesignOptionOverrides { get; set; }
        /// <summary>What each view leaves out for its phase and design options, computed once (<see cref="ViewPhaseVisibility"/>).</summary>
        internal System.Collections.Concurrent.ConcurrentDictionary<int, HashSet<int>> LeftOutByView { get; } = new();
        internal ViewPhaseVisibility.ElementGroups? PhaseGroups { get; set; }
        internal IReadOnlySet<int>? OpaquePlanViews { get; set; }
        /// <summary>The views that do not show analytical model categories.</summary>
        internal IReadOnlySet<int>? ViewsWithoutAnalyticalModels { get; set; }

        /// <summary>The members the structural connections join; read for a scene, null where not all connections were read.</summary>
        internal IReadOnlySet<int>? ConnectedMembers { get; set; }
        /// <summary>Wireframe plan ids paired with their model surface-pattern setting.</summary>
        internal IReadOnlyDictionary<int, bool>? WireframePlans { get; set; }
        internal IReadOnlyDictionary<int, GraphicalColumnSchedule>? GraphicalColumnSchedules { get; set; }
        internal IReadOnlyDictionary<int, GraphicalColumnPlacement>? GraphicalColumnPlacements { get; set; }
        internal IReadOnlyDictionary<int, List<GraphicalColumnTag>>? GraphicalColumnTags { get; set; }
        internal IReadOnlyDictionary<int, (Parsing.TfBlockDeserializer.TitleBlockLabel Label, double FontPoints)>?
            GraphicalColumnTagStyles { get; set; }
        internal IReadOnlyDictionary<int, (int Sky, int Horizon, int? Ground)>? ViewSkyGradients { get; set; }
        internal IReadOnlyDictionary<int, (double Azimuth, double Altitude, int GroundLevel, int Intensity)>? ViewGroundShadows { get; set; }
        internal IReadOnlyDictionary<int, uint>? ViewStillSunDates { get; set; }
        internal IReadOnlyDictionary<int, double>? ViewAmbientLight { get; set; }
        internal IReadOnlyDictionary<int, double>? ViewAmbientFractions { get; set; }
        internal IReadOnlySet<int>? UnshadedHiddenLineViews { get; set; }
        internal IReadOnlyDictionary<int, int>? ViewHiddenLineModes { get; set; }
        /// <summary>The document's MEP hidden-line settings (Mechanical Settings, Hidden Line): whether the parts of ducts
        /// and pipes that other services hide are drawn, the line style (a subcategory id) they are drawn with, and the
        /// gaps in feet. Null when the file holds no single such record.</summary>
        internal MepHiddenLineSettings? MepHiddenLines { get; set; }
        internal sealed record MepHiddenLineSettings(bool Draw, int LineStyleId, double InsideGap, double OutsideGap,
            double SingleLineGap);
        internal IReadOnlySet<int>? OpaqueViewsWithSurfacePatterns { get; set; }
        /// <summary>Section-based detail views identified by the saved section view kind.</summary>
        internal IReadOnlySet<int>? DetailSectionViews { get; set; }
        internal IReadOnlyDictionary<int, bool>? SectionMaterialPatternViews { get; set; }
        /// <summary>The sections among <see cref="SectionMaterialPatternViews"/> saved with the Consistent Colors style,
        /// which fills each visible face with its material's shading colour.</summary>
        internal IReadOnlySet<int>? ConsistentColorSectionViews { get; set; }
        internal IReadOnlySet<int>? ShadedPlansWithSurfacePatterns { get; set; }
        /// <summary>The opaque plans saved with the Shading style and edges, lit by ambient light alone (30 and no sun),
        /// keyed by view id with their Show Hidden Lines value (0 none, 1 by discipline, 2 all).</summary>
        internal IReadOnlyDictionary<int, int>? AmbientShadedPlans { get; set; }
        // Saved Shading with Edges views, keyed by view id with their native DBViewSection kind.
        internal IReadOnlyDictionary<int, int>? ShadedVerticalViewKinds { get; set; }
        internal IReadOnlySet<int>? ShadedVerticalViewsWithSurfacePatterns { get; set; }
        internal IReadOnlySet<int>? ShadedVerticalViewsWithAmbientLighting { get; set; }
        internal (int Brightness, int PenNumber)? HalftoneUnderlay { get; set; }
        /// <summary>The stored assembly code table, read for a scene only.</summary>
        internal IReadOnlyDictionary<string, string?>? AssemblyDescriptions { get; set; }
        /// <summary>The captions of the fill patterns by the file's own class schema, read for a scene only.</summary>
        internal IReadOnlyDictionary<int, string?>? FillPatternCaptions { get; set; }
        /// <summary>The names of the key schedule rows, read for a scene only.</summary>
        internal IReadOnlyDictionary<int, string?>? KeyNames { get; set; }
        internal double? PipeFittingAnnotationSize { get; set; }
        internal double? DuctFittingAnnotationSize { get; set; }
        /// <summary>The one-line symbols of conduits and cable trays seen end-on: the size on paper in feet and the saved
        /// symbol types of a run going away from the viewer (drop) and coming toward it (rise).</summary>
        internal (double PaperSize, int Drop, int Rise)? ConduitRiseDropSymbol { get; set; }
        internal (double PaperSize, int Drop, int Rise)? CableTrayRiseDropSymbol { get; set; }
        internal Parsing.HomeRunArrowSettings? HomeRunArrows { get; set; }
        internal sealed record PlanNote(string Text, double FontPoints, double X, double Y,
            double WidthFeet, double HeightFeet, bool Wrap, bool HasBorder, bool Opaque, double PaddingFeet,
            int CategoryId, bool ArcLeaders, IReadOnlyList<Parsing.TfBlockDeserializer.PlanNoteLeader> Leaders,
            double ArrowSizeFeet, double ArrowAngle, int ElementId, (double Angle, bool Centered, bool Bottom)? DraftingLayout = null,
            bool Centered = false, bool Bold = false, bool Underlined = false)
        {
            internal SpatialNoteLayout? SpatialLayout { get; init; }
            internal DraftingNoteAnchor? DraftingAnchor { get; init; }
            internal bool RegularArial { get; init; }
            internal bool ArrowFilled { get; init; }
            internal NoteAnchor? Anchor { get; init; }
        }

        /// <summary>Where a note's box sits on its saved point and how its lines align, each from 0 to 1: left to
        /// right, top to bottom, left to right.</summary>
        internal sealed record NoteAnchor(double Side, double Level, double Alignment);

        internal sealed record SpatialNoteLayout(double[] Origin, double[] Base, double[] Up, bool RightAligned,
            bool RegularArial = false);
        internal sealed record DraftingNoteAnchor(bool Bottom, bool RightAligned, bool RegularArial, int PenNumber);
        /// <summary>CategoryElem id -> its name, for the category elements whose block decoded exactly once.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<int, string>? CategoryNames { get; set; }

        /// <summary>Project, shared and family parameters of the file: definitions, bindings and per-element values
        /// (<see cref="Parsing.UserParameterCatalog"/>). Null for a file that did not go through the full reader.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal Parsing.UserParameterCatalog? UserParameters { get; set; }

        /// <summary>The stored parameter values of reinforcement bars, containers and bar types, by element id. The parameter lists
        /// of the elements do not hold them in every layout.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyDictionary<uint, IReadOnlyList<Parsing.StoredRebarValue>>? RebarStoredValues { get; set; }

        /// <summary>Last authored project phase, when the unique ordered source is known.
        /// The phase of the command line option <c>--ifc-phase last</c>. The exporter's default instead selects the last phase element.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal int? SerializedDefaultExportPhaseId { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal int[]? SerializedProjectPhaseIds { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal bool SerializedHasZeroProjectPhase { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        internal bool SerializedHasZeroDimensionStyle { get; set; }

        /// <summary>DocumentHistory.m_detachGUID of Global/History: the document GUID that
        /// is combined with project-level ids and level ids to form export ids.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal Guid? SerializedDocumentGuid { get; set; }

        /// <summary>The unit id of the document's stored Length format option (for example "autodesk.unit.unit:feetFractionalInches-1.0.1");
        /// null when the units element has no single, non-default Length option.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? SerializedLengthUnit { get; set; }

        /// <summary>Why <see cref="SerializedLengthUnit"/> is null; null when it is set.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? SerializedLengthUnitIssue { get; set; }

        /// <summary>Whether the document is workshared, from the BasicFileInfo "Worksharing" line ("Not enabled" is false,
        /// "Local" and "Central" are true); null when the line is missing or says something else.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool? SerializedIsWorkshared { get; set; }

        /// <summary>Tf class schema registry from Formats/Latest. Maps class name -> field list.</summary>
        public Dictionary<string, ClassSchema>? ClassSchemas { get; set; }

        /// <summary>Shared-coordinates / true-north placement, when the project is rotated
        /// or offset from its internal origin. 12 doubles [basisX(3), basisY(3), basisZ(3),
        /// origin(3)] in feet - maps project-internal coords to shared coords, exactly like
        /// a GInstance transform. Applied to the IFCSITE placement so every element inherits
        /// it. Null = axis-aligned.</summary>
        public double[]? SharedTransform { get; set; }

        /// <summary>True when <see cref="SharedTransform"/> is the exactly resolved active project location (not the older fallback).</summary>
        internal bool SharedTransformIsActiveLocation { get; set; }

        /// <summary>Latitude and longitude (radians) of the GeoSite of the active project location;
        /// null when the file has no readable active location.</summary>
        public double? SiteLatitudeRadians { get; set; }

        /// <summary>See <see cref="SiteLatitudeRadians"/>.</summary>
        public double? SiteLongitudeRadians { get; set; }

        internal double? SiteTimeZoneHours { get; set; }

        /// <summary>Elevation (feet) of the project base point in shared coordinates; 0 when unknown.</summary>
        public double SiteElevationFeet { get; set; }

        /// <summary>The place name of the GeoSite of the active project location (GeoSite.m_placeName, such as
        /// "Boston, MA"); null when the file has no readable active location or the site names no place.</summary>
        public string? SitePlaceName { get; set; }

        /// <summary>
        /// Build the shared <see cref="ParameterDefinitions"/> table from all element
        /// parameters. The invariant fields of each parameter (name, storage type,
        /// read-only flag, ForgeId, unit symbol, GUID) are de-duplicated by definition id.
        /// </summary>
        public void BuildParameterDefinitionTable()
        {
            var table = new Dictionary<int, ParameterDefinition>();
            foreach (var e in Elements)
            {
                if (e.Parameters == null) continue;
                foreach (var p in e.Parameters)
                {
                    if (!table.TryGetValue(p.Id, out var def))
                    {
                        table[p.Id] = new ParameterDefinition
                        {
                            Name = p.DefinitionName,
                            BuiltInParameter = p.DefinitionBuiltIn,
                            StorageType = p.StorageType,
                            IsReadOnly = p.IsReadOnly,
                            ForgeId = p.ForgeId,
                            UnitSymbol = p.UnitSymbol,
                            Guid = p.Guid,
                        };
                    }
                    else
                    {
                        // Fill nullable fields that a later instance resolved but an earlier one missed.
                        def.Name ??= p.DefinitionName;
                        def.BuiltInParameter ??= p.DefinitionBuiltIn;
                        def.ForgeId ??= p.ForgeId;
                        def.UnitSymbol ??= p.UnitSymbol;
                        def.Guid ??= p.Guid;
                    }
                }
            }
            ParameterDefinitions = table;
        }
    }

    /// <summary>
    /// A de-duplicated parameter definition shared across all element instances that
    /// carry this parameter. Referenced by <see cref="Parameter.Id"/>.
    /// </summary>
    public class ParameterDefinition
    {
        /// <summary>Display name. For BIPs this equals <see cref="BuiltInParameter"/>.</summary>
        public string? Name { get; set; }

        /// <summary>BuiltInParameter enum name (e.g. "WALL_USER_HEIGHT_PARAM"); null for user/shared params.</summary>
        public string? BuiltInParameter { get; set; }

        /// <summary>How the value of the parameter is stored.</summary>
        public StorageType StorageType { get; set; }

        /// <summary>Whether the parameter cannot be changed.</summary>
        public bool IsReadOnly { get; set; }

        /// <summary>Forge TypeId string for user/shared params.</summary>
        public string? ForgeId { get; set; }

        /// <summary>Display unit symbol (e.g. "mm", "m^2").</summary>
        public string? UnitSymbol { get; set; }

        /// <summary>GUID for shared/external parameters.</summary>
        public System.Guid? Guid { get; set; }
    }

    /// <summary>A class definition from the Formats/Latest schema table.</summary>
    public class ClassSchema
    {
        /// <summary>The class name.</summary>
        public string Name { get; set; } = "";
        /// <summary>The fields of the class.</summary>
        public List<ClassField> Fields { get; set; } = new();
    }

    /// <summary>A field in a class schema.</summary>
    public class ClassField
    {
        /// <summary>The field name.</summary>
        public string Name { get; set; } = "";
        /// <summary>The stored type of the field.</summary>
        public string Type { get; set; } = "";
    }

    /// <summary>The transmission data of a file that was sent for exchange.</summary>
    public class TransmissionInfo
    {
        /// <summary>Whether the file is transmitted.</summary>
        public bool IsTransmitted { get; set; }
        /// <summary>The user data of the transmission.</summary>
        public string? UserData { get; set; }
        /// <summary>The version of the transmission data.</summary>
        public int Version { get; set; }
        /// <summary>The external files the document refers to.</summary>
        public List<ExternalFileRef> ExternalReferences { get; set; } = new();
    }

    /// <summary>A reference to an external file.</summary>
    public class ExternalFileRef
    {
        /// <summary>The id of the element that holds the reference.</summary>
        public int ElementId { get; set; }
        /// <summary>The kind of the reference.</summary>
        public string? ReferenceType { get; set; }
        /// <summary>The stored path.</summary>
        public string? Path { get; set; }
        /// <summary>The absolute path.</summary>
        public string? AbsolutePath { get; set; }
        /// <summary>The kind of the path.</summary>
        public string? PathType { get; set; }
        /// <summary>The load state of the reference.</summary>
        public string? LoadState { get; set; }
        /// <summary>The server location.</summary>
        public string? ServerLocation { get; set; }
    }
}
