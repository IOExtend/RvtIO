"""Summarize one local series of verified native and browser receipts. No models or network access."""
import json
import math
from pathlib import Path
import re
from statistics import median
import sys


def check(condition, message):
    if not condition:
        raise ValueError(message)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def summarize(folder):
    records = {}
    builds = set()
    for path in sorted(folder.glob("*.verified")):
        match = re.fullmatch(r"(native|web)-([ABC])-([123])", path.stem)
        check(match, "Unexpected receipt")
        kind, model, cycle = match.groups()
        row = read(path)
        data = read(path.with_suffix(".json"))
        check(row["label"] == path.stem, "Label mismatch")
        check(re.fullmatch("[0-9a-f]{64}", row["manifest"]), "Invalid build ID")
        builds.add((row["manifest"], row.get("scratchRoot")))
        check(0 <= row["cpu30"] <= 30 and row["freeBefore"] >= 28 and row["diskBefore"] >= 16,
              "Unexpected start conditions")
        check(math.isfinite(row["ms"]) and row["ms"] > 0, "Invalid duration")
        if kind == "native":
            check(0 < data["readMs"] <= data["exportMs"] == row["ms"], "Native timing mismatch")
        else:
            first = data["render"]["firstDraw"]
            check(data["firstFrameMs"] == row["ms"] and first["draws"] > 0 and first["triangles"] > 0
                  and not first["failures"] and data["render"]["propertyRead"], "Incomplete first frame")
            check(data["opfsCleaned"] and not data["externalBlocked"] and not data["scene"]["errors"],
                  "Scene or isolation failure")
            view = data["initial"]
            check(view["settled"] and not view["pending"] and not view["failures"] and not view["fallback"],
                  "View did not settle")
            check(set(data["pageHashes"]) == {"manifest.json", "meshes.bin", "shapes.bin", "elements.bin"},
                  "Missing package member")
        records[model, cycle, kind] = row, data
    check(len(builds) == 1, "Empty series or mixed build or scratch volume")
    result = {}
    for model in "ABC":
        cycles = [i for i in "123" if all((model, i, kind) in records for kind in ("native", "web"))]
        result[model] = {"pairs": len(cycles), "timing": "incomplete"}
        if not cycles:
            continue
        browser = [records[model, i, "web"] for i in cycles]
        native = [records[model, i, "native"] for i in cycles]
        for (_, w), (_, n) in zip(browser, native):
            check(all(w["scene"][k] == n[k] for k in ("elements", "instances", "geometries")), "Scene counts")
            check(all(w[k] == browser[0][1][k] for k in ("scene", "idsSha256", "pageHashes")), "Scene drift")
        web_ms = median(row["ms"] for row, _ in browser)
        native_ms = median(row["ms"] for row, _ in native)
        result[model].update(
            nativeMs=native_ms, webMs=web_ms, ratio=web_ms / native_ms,
            settledMs=median(d["settledMs"] for _, d in browser),
            peakWasmBytes=max(d["peaks"]["wasmBytes"] for _, d in browser),
            peakScratchBytes=max(d["peaks"]["scratchBytes"] for _, d in browser),
            peakBrowserRssGiB=max(row["rssSumPeak"] for row, _ in browser))
        if len(cycles) == 3:
            result[model]["timing"] = "within target" if web_ms * 5 <= native_ms * 6 else "over target"
    return result


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python summarize.py <one-series-results-directory>")
    print(json.dumps(summarize(Path(sys.argv[1])), indent=2))
