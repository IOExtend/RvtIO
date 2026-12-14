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
- copies of the name that other elements keep with the parameter's element ID: schedule field headings, table cells and
  combined parameters, named parameter references, shared parameter filter rules and system browser columns. A copy is
  renamed only when it is bound to the parameter's element ID and holds the old name exactly, so a heading someone
  changed by hand keeps its text.

## What is refused

The command writes nothing and exits with code `5` when:

| Kind | Reason |
| --- | --- |
| `parameter-not-found` | The model has no shared parameter with the old GUID. |
| `parameter-type-mismatch` | The FOP row has another data type or family type category. |
| `parameter-merge` | The new GUID belongs to another parameter of the model, or two swaps would give one GUID. Two parameters may trade GUIDs in one run. |
| `parameter-name-collision` | A renamed parameter would share its name with another shared parameter. A clash the model already has is kept when the name does not change. |
| `invalid-parameter-value` | An empty GUID, a GUID listed twice, or a name Revit does not accept. |
| `unverified-parameter-storage` | The old GUID is also kept somewhere the writer does not revise, for example in a family loaded into the project, or a record could not be read back exactly. |

Exit code `2` reports an unreadable model, FOP or map, `3` a reader limit, and `1` wrong arguments.

## Limits

- A family loaded into a project keeps its own copy of the shared parameters it uses. The swap refuses rather than leave
  that copy behind: swap the family file itself and reload it, then swap the project.
- Only the name copies listed above are revised. Text that merely equals the old name (a note, a label someone typed) is
  left alone.
- The swap was run on the Revit 2022 sample projects. Other versions, templates and standalone families were not run
  against Revit; open the result in Revit and check it before you rely on it.
