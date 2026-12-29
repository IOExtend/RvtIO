# Shared parameter swap

Replace the GUID, name and description of shared parameters that a Revit project, template or standalone family already
holds, and write the result to a new file:

```sh
rvtio swap-shared-parameters project.rvt project-swapped.rvt shared-parameters.txt map.txt
```

The source is never changed, and the output must have the same extension as the source (`.rvt`, `.rte` or `.rfa`). The
shared parameter file (FOP) is read as for the [shared parameter audit](shared-parameter-audit.md). Each line of the map
names a GUID the model has and, when it changes, the GUID it gets; `#` starts a comment:

```text
# model GUID                          new GUID
00725736-7356-407d-8c19-f9ee67ba8552  d394ba57-5b75-4f8c-9c42-27c14e0331ae
cad7fc17-998b-480d-8a71-715e926023f6
```

The FOP row of the new GUID (of the same GUID on a line with one GUID) gives the name and the description. Its data type
and, for `FAMILYTYPE`, its category must equal the model's: a swap never changes what a parameter holds, so values stay
valid. When the FOP has no `DESCRIPTION` column the description is kept.

From C#, `RvtWriter.SwapSharedParameters(source, output, swaps)` takes a list of `RvtSharedParameterSwap` values. A swap
without `DataType` skips the type check.

## What is revised

Every location is found through the class schema the file carries, so the same code reads the layout of each Revit version:

- the parameter element: its external key (the GUID), its name, its description and the GUID inside the type identifier
  of its definition;
- the document's table from GUID to parameter element (`Global/Latest`), kept in its sorted order;
- the list of shared parameters in the project information (`ProjectInformation`) or in the family metadata
  (`PartAtom`): the GUID and the name of each entry; its value stays;
- copies of the name that other elements keep with the parameter's element ID: schedule field headings, combined
  parameters, shared parameter filter rules and system browser columns. A copy is renamed only when it is bound to the
  parameter's element ID and holds the old name exactly, so a heading someone changed by hand keeps its text.

Parameter values are never rewritten, not even a text that reads the same as the old name. The sample text that a tag or
label keeps for its preview also stays as it is.

## What is refused

The command writes nothing and exits with code `5` when:

| Kind | Reason |
| --- | --- |
| `parameter-not-found` | The model has no shared parameter with the old GUID. |
| `parameter-type-mismatch` | The FOP row has another data type or family type category. |
| `parameter-merge` | The new GUID belongs to another parameter of the model, or two swaps would give one GUID. Two parameters may trade GUIDs in one run. |
| `parameter-name-collision` | A renamed parameter would share its name with another shared parameter, or with another parameter of a family that lists it (the file's own or a loaded one). A clash the model already has is kept when the name does not change. |
| `invalid-parameter-value` | An empty GUID, a GUID listed twice, or a name Revit does not accept. |
| `unverified-parameter-storage` | The old GUID is kept somewhere the writer does not revise (a nested document that holds it refuses a change of name or description too), or a record could not be read back exactly. |

Exit code `2` reports an unreadable model, FOP or map, `3` a reader limit, and `1` wrong arguments.

## Limits

- A family loaded into a model lists a shared parameter by the model's own parameter element, so the swap reaches it
  with no second copy to revise. The family file it was loaded from is not changed: swap that file too, or loading it
  again brings the old parameter back.
- Some models hold a shared parameter whose GUID is empty. No map line can name it, so it stays as it is; it does not
  stop the swap of other parameters, and its name still counts for a name clash.
- Only the name copies listed above are revised. Text that merely equals the old name (a note, a label someone typed) is
  left alone.
- The swap was run on the Revit 2022 sample projects. Other versions, templates and standalone families were not run
  against Revit; open the result in Revit and check it before you rely on it.
