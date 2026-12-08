# Shared parameter audit

Run the audit against a Revit project, template, or standalone family and a Revit shared parameter file (FOP):

```sh
rvtio audit-shared-parameters project.rvt shared-parameters.txt --report shared-parameter-audit.json
```

Omit `--report` to print the JSON to standard output. The command opens both inputs for reading. It reads the
parameter definitions of the selected document, including definitions with no assigned values. Audit a standalone
family file separately to check its own definitions. The shared parameter file follows the
[Autodesk definition file format](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Basic_Interaction_with_Revit_Elements/Parameters/Shared_Parameters/Revit_API_Revit_API_Developers_Guide_Basic_Interaction_with_Revit_Elements_Parameters_Shared_Parameters_Definition_File_html.html).
The command accepts UTF-8 and UTF-16 with a byte-order mark for UTF-16.

The `rvtio-shared-parameter-audit/1` report lists both sides for each GUID in `parameters`, with model element IDs
and FOP line numbers. A one-to-one match compares the exact name, description when the FOP supplies it, and data type.
For `FAMILYTYPE`, it also compares the target category ID. Empty descriptions in the FOP are compared as empty text.
An empty `findings` array means all comparable fields of the pair agree.

| Finding | Meaning |
| --- | --- |
| `model-only`, `fop-only` | The GUID appears on one side. A FOP can legitimately contain definitions the document does not use. |
| `name-mismatch`, `description-mismatch` | The GUID matches and the names or descriptions differ. |
| `incompatible-type` | The verified data types differ, or the verified family type category differs. |
| `type-unverified`, `description-unverified` | The comparison needs a type, category, or description the reader could not establish. Unsupported data types keep their raw definition class and spec ID when available. |
| `duplicate-model-guid`, `duplicate-fop-guid` | More than one definition or FOP row on the same side uses this GUID. All candidates are listed. |
| `not-confirmed-in-model` | A FOP GUID was absent from the readable model definitions and the model inventory is partial. |

The separate `nameCollisions` array lists case-insensitive names used by more than one GUID across either input.
The `unreadableDefinitions` array lists model element IDs whose records were unreadable or ambiguous.

Exit codes are `0` for a completed audit even when it reports differences, `1` for bad arguments or a report that
cannot be written, `2` for unreadable inputs or invalid FOP syntax, `3` for a reader limit, and `6` for a report
with unreadable or ambiguous definitions.
