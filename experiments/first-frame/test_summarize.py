import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from summarize import summarize


class TestSummary(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name)

    def add(self, i, web, native, model="A", **changes):
        counts = dict(elements=3, instances=3, geometries=2)
        for kind, ms in [("native", native), ("web", web)]:
            label = f"{kind}-{model}-{i}"
            row = dict(label=label, manifest="1"*64, cpu30=10, freeBefore=40, diskBefore=25, ms=ms, rssSumPeak=1)
            if kind == "native":
                data = dict(**counts, readMs=1, exportMs=ms)
            else:
                row.update(changes)
                data = dict(firstFrameMs=ms, settledMs=ms + 5, idsSha256="ids",
                            scene=dict(**counts, errors=0), opfsCleaned=True, externalBlocked=[],
                            render=dict(firstDraw=dict(draws=2, triangles=3, failures=[]), propertyRead=True),
                            initial=dict(settled=True, pending=0, failures=[], fallback=0),
                            peaks=dict(wasmBytes=1, scratchBytes=2),
                            pageHashes=dict.fromkeys(["manifest.json", "meshes.bin", "shapes.bin", "elements.bin"], "x"))
            (self.path / (label + ".verified")).write_text(json.dumps(row))
            (self.path / (label + ".json")).write_text(json.dumps(data))

    def test_ratio_of_medians_and_exact_boundary(self):
        for i, (web, native) in enumerate([(120, 80), (100, 100), (200, 130)], 1):
            self.add(i, web, native)
            self.add(i, web + 1, native, model="B")
        data = summarize(self.path)
        self.assertEqual(data["A"]["ratio"], 1.2)
        self.assertEqual(data["A"]["timing"], "within target")
        self.assertEqual(data["B"]["timing"], "over target")
        self.assertEqual(data["C"]["timing"], "incomplete")

    def test_unpaired_receipt_does_not_count(self):
        self.add(1, 90, 100)
        self.add(2, 95, 100)
        (self.path / "native-A-1.verified").unlink()
        data = summarize(self.path)
        self.assertEqual(data["A"]["pairs"], 1)
        self.assertEqual(data["A"]["webMs"], 95)
        self.assertEqual(data["A"]["timing"], "incomplete")

    def test_reject_mixed_receipts(self):
        for change in (dict(manifest="2"*64), dict(scratchRoot="other")):
            self.add(1, 120, 100, **change)
            with self.assertRaisesRegex(ValueError, "mixed"):
                summarize(self.path)

    def test_reject_missing_property_read(self):
        self.add(1, 120, 100)
        p = self.path / "web-A-1.json"
        data = json.loads(p.read_text())
        data["render"]["propertyRead"] = False
        p.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "Incomplete first frame"):
            summarize(self.path)


if __name__ == "__main__":
    unittest.main()
