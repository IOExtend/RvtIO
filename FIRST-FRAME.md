# Local RVT first-frame handoff

**Status: paused, performance target open.** Open 600 MB to 2 GB RVT files entirely in the browser without a processing server or an installed helper. For each workload, divide the median time from file selection to the first visible frame of the complete model by the median native read plus HTML export time. Target at most 1.2× per workload, ideally 1.0–1.1×. Preserve geometry, identities, parameters, export and downgrade behavior.

## Start with the right sources

The three branches contain different experiments. **For the unfinished joint comparison use the three linked revisions in the joint row.** Checking out all three branch tips together would create a new, unmeasured combination.

| Series | RvtIO | [IOExtend.Web](https://github.com/IOExtend/IOExtend.Web/blob/codex/rvt-first-frame-handoff/FIRST-FRAME.md) | [IOViewer](https://github.com/IOExtend/IOViewer/blob/codex/rvt-first-frame-handoff/FIRST-FRAME.md) |
|---|---|---|---|
| next | [routing and reuse](https://github.com/IOExtend/RvtIO/commit/bd9482ee0dadc92c2bdd2ad0e97512b1a9d6d7c7) | [combined](https://github.com/IOExtend/IOExtend.Web/commit/70757f9dfcff1eb8455b8cfd0eeb328d33ee6ad0) | [baseline](https://github.com/IOExtend/IOViewer/commit/aa0ecf940e488086e2ca55dde9f8b78cb88986f9) |
| pair | [labels and rings](https://github.com/IOExtend/RvtIO/commit/77cf590e8844ce553224a8e71efba8267f981876) | [combined](https://github.com/IOExtend/IOExtend.Web/commit/70757f9dfcff1eb8455b8cfd0eeb328d33ee6ad0) | [baseline](https://github.com/IOExtend/IOViewer/commit/aa0ecf940e488086e2ca55dde9f8b78cb88986f9) |
| joint | [next kernel](https://github.com/IOExtend/RvtIO/commit/bd9482ee0dadc92c2bdd2ad0e97512b1a9d6d7c7) | [joint](https://github.com/IOExtend/IOExtend.Web/commit/76a2e11949d190ed100d76cf271dde243b3d0cef) | [baseline](https://github.com/IOExtend/IOViewer/commit/aa0ecf940e488086e2ca55dde9f8b78cb88986f9) |

RvtIO starts from `b4dbeb61ec4655e482f8b5b5c0e33acf5b785d1f`. The first commit indexes document increments, reuses decoded references and avoids redundant face page reads. The second adds deferred host labels and reuses contour lookup storage. Both changes include regression tests. Run the Release checks in [AGENTS.md](AGENTS.md) on .NET 8 and 10. The native comparison runner and AOT browser viewer used .NET 11 with the same kernel, scene adapter and IOViewer sources.

## Evidence and next action

The completed next and pair comparisons missed the target. Pair did not consistently improve elapsed time. Do not treat any branch as a production recommendation. The joint comparison was stopped between runs. The earlier series on a different volume must stay separate. The latest ledger contains five verified runs out of eighteen. Resume only after the owner requests it. On a new machine, start a fresh series. The private data, raw receipts, harness configuration and exact per-model results remain on the measurement machine.

1. Finish the missing paired measurements with the pinned builds and unchanged machine preflight. Never overwrite a verified receipt. Keep the repacked boundary workload distinct from representative production workloads.
2. Compare time spent reading and recovering geometry, assembling elements, finalizing parameters, and building and displaying the scene. The first two representative workloads already exceeded the target before scene construction in the earlier joint series. A faster overview alone cannot close that gap.
3. Evaluate the [independent IOViewer candidate](https://github.com/IOExtend/IOViewer/commit/e69b0aa2b5b21a5a4376797c65db43e20daa590b) against the baseline viewer with the same closed geometry stream. Alternate control and trial order. Verify all package digests and measure total package time before scheduling a new first-frame series.
4. Recheck the large browser exports and downgrade. Historical browser and native output can differ. Compare each implementation to its own baseline, including property sections, normalized IFC and full omission reports. Earlier browser IFC runs reached the harness timeout on some inputs. Treat missing output as unverified. Matching a baseline does not prove lossless conversion.

## Measurement contract

Use three complete native/browser pairs for each of A, B and C. Alternate the order and run sequentially with the same scratch volume. The local preflight required a 30-second CPU average at or below 30%, at least 28 GiB available RAM and 16 GiB free scratch space. Record load during the run, peak WASM memory, peak browser process RSS sum, and scratch bytes. Compare unrounded medians independently per workload.

- Native starts before opening the source. Read with `RvtSceneReader.ReadStream`, source scene geometry and scratch enabled, then call `HtmlViewerExporter.Export`. Stop after closing the HTML stream. The cumulative export time already includes reading. GLB and OBJ checks come afterwards.
- Browser starts with file selection. Include all runtime retries. Check the main viewer after painting, excluding the optional partial preview. Keep elapsed time until page substitutions settle as a second measure. Verify positive draws and triangles, property retrieval, no pending pages or failures after settling, OPFS cleanup and no outside requests.
- Compare the scene counts and diagnostics, element identifiers, triangle counts and SHA-256 of `manifest.json`, `meshes.bin`, `shapes.bin` and `elements.bin` to the trusted control. Preserve existing warnings. Repeat the standalone operation checks even if their binaries did not change.

[The portable summary script](experiments/first-frame/summarize.py) consumes a single existing local results directory with matched `web-A-1.verified` and `.json` records and the analogous native records. It checks consistency and excludes incomplete pairs. It assumes the original harness already validated the reference artifacts, worker logs and build provenance. It cannot launch the harness or certify export parity. Keep its output local.

```sh
python -B experiments/first-frame/test_summarize.py
python -B experiments/first-frame/summarize.py "$RESULTS"
```

## Independent kernel experiments

The [patches](experiments/first-frame) each apply to the pair commit `77cf590e8844ce553224a8e71efba8267f981876`. Use a separate clean checkout for each and run `git apply --check` against the absolute path to that patch. Avoid stacking these alternatives without a fresh comparison.

| Patch | Scope |
|---|---|
| definitions | Compare immutable definitions after an archive round trip. Public sample byte savings were small. |
| editable | Reuse a decoded parameter array while editing. |
| heights | Batch structural elevation defaults and delay writable wall parameter lists. |
| meshing | Avoid redundant face state reads after triangulation. |
| typekey | Distinguish missing and zero type values explicitly in archive facts. |
| values | Reuse the unchanged definition when a scalar changes. |
| wire | Reuse geometry wire decoder callbacks and preserve field order. |

The definitions change passed 482 focused tests on each runtime and the heights change passed 511 on each. Public HTML, GLB and OBJ checks matched their controls. These checks do not establish large-model first-frame speedups. No branch has been merged or deployed.
