#!/usr/bin/env python3
"""Vector precision of an RvtIO print against a Revit reference PDF, with and without the reference's raster layer.

Some reference pages carry the whole drawing as raster tiles (A101, A103, A104 and A105 of the rac_basic
reference: 81 tiles of 300 dpi covering the page). A comparison that reads only the reference's vector layer
(`page.get_drawings()`) then calls every correct line of ours that lies inside a tile "unmatched", so more
drawing reads as lower precision. This script reports both numbers side by side.

For each sheet found in both files, our stroked paths are sampled every 1.5 pt. A sample is matched when the
reference has ink within the tolerance (0.03 in, the tolerance of the vector comparison):

* "vector layer": ink of the reference with its raster images removed;
* "whole page": ink of the reference rendered whole, raster tiles included.

It also reports how much of the reference's own vector strokes our rendered page covers.

Usage:
    python tools/parity/vector_precision.py REF.pdf OURS.pdf [--sheet A103] [--dpi 200]
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import fitz
import numpy as np
from scipy import ndimage

SHEETS = ("A001", "A101", "A102", "A103", "A104", "A105")
TOLERANCE_PT = 0.03 * 72
STEP_PT = 1.5
INK_THRESHOLD = 160


def sheet_of(page: fitz.Page) -> str | None:
    text = page.get_text()
    for sheet in SHEETS:
        if sheet in text:
            return sheet
    return None


def ink(page: fitz.Page, dpi: int) -> np.ndarray:
    scale = dpi / 72.0
    pix = page.get_pixmap(matrix=fitz.Matrix(scale, scale), colorspace=fitz.csGRAY)
    return np.frombuffer(pix.samples, dtype=np.uint8).reshape(pix.height, pix.width) < INK_THRESHOLD


def stroke_segments(page: fitz.Page) -> np.ndarray:
    """Straight pieces of every stroked path; curves are cut into eight pieces."""
    segments: list[tuple[float, float, float, float]] = []
    t = np.linspace(0.0, 1.0, 9)
    for path in page.get_drawings():
        if path.get("type") not in ("s", "fs"):
            continue
        for item in path["items"]:
            kind = item[0]
            if kind == "l":
                segments.append((item[1].x, item[1].y, item[2].x, item[2].y))
            elif kind == "c":
                p0, p1, p2, p3 = item[1:5]
                xs = (1 - t) ** 3 * p0.x + 3 * (1 - t) ** 2 * t * p1.x + 3 * (1 - t) * t ** 2 * p2.x + t ** 3 * p3.x
                ys = (1 - t) ** 3 * p0.y + 3 * (1 - t) ** 2 * t * p1.y + 3 * (1 - t) * t ** 2 * p2.y + t ** 3 * p3.y
                segments.extend((xs[i], ys[i], xs[i + 1], ys[i + 1]) for i in range(8))
            elif kind == "re":
                r = item[1]
                segments += [(r.x0, r.y0, r.x1, r.y0), (r.x1, r.y0, r.x1, r.y1),
                             (r.x1, r.y1, r.x0, r.y1), (r.x0, r.y1, r.x0, r.y0)]
            elif kind == "qu":
                q = item[1]
                corners = [q.ul, q.ur, q.lr, q.ll, q.ul]
                segments.extend((corners[i].x, corners[i].y, corners[i + 1].x, corners[i + 1].y) for i in range(4))
    return np.array(segments, dtype=np.float64).reshape(-1, 4)


def sample_points(segments: np.ndarray) -> np.ndarray:
    if len(segments) == 0:
        return np.zeros((0, 2))
    lengths = np.hypot(segments[:, 2] - segments[:, 0], segments[:, 3] - segments[:, 1])
    counts = np.maximum(1, np.ceil(lengths / STEP_PT).astype(int))
    points = []
    for (x0, y0, x1, y1), count in zip(segments, counts):
        u = (np.arange(count) + 0.5) / count
        points.append(np.stack([x0 + (x1 - x0) * u, y0 + (y1 - y0) * u], axis=1))
    return np.concatenate(points)


def matched_share(points: np.ndarray, reference_ink: np.ndarray, dpi: int) -> tuple[float, int]:
    if len(points) == 0:
        return 0.0, 0
    distance_pt = ndimage.distance_transform_edt(~reference_ink) * 72.0 / dpi
    scale = dpi / 72.0
    cols = np.clip((points[:, 0] * scale).astype(int), 0, reference_ink.shape[1] - 1)
    rows = np.clip((points[:, 1] * scale).astype(int), 0, reference_ink.shape[0] - 1)
    return float((distance_pt[rows, cols] <= TOLERANCE_PT).mean()), len(points)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("reference", type=Path)
    parser.add_argument("ours", type=Path)
    parser.add_argument("--sheet", choices=SHEETS, help="score only this sheet")
    parser.add_argument("--dpi", type=int, default=200, help="render resolution for the ink masks (default 200)")
    args = parser.parse_args()

    ref_doc = fitz.open(str(args.reference))
    ours_doc = fitz.open(str(args.ours))
    ref_pages = {sheet_of(p): p for p in ref_doc if sheet_of(p)}
    ours_pages = {sheet_of(p): p for p in ours_doc if sheet_of(p)}
    sheets = [args.sheet] if args.sheet else [s for s in SHEETS if s in ref_pages and s in ours_pages]
    if not sheets or any(s not in ref_pages or s not in ours_pages for s in sheets):
        print("no matching sheets in both files", file=sys.stderr)
        return 2

    print(f"tolerance {TOLERANCE_PT:.2f} pt, {args.dpi} dpi, ink below {INK_THRESHOLD}")
    print("sheet  our samples  precision vs reference vector layer  precision vs whole page  "
          "reference vector strokes covered by our ink")
    for sheet in sheets:
        ref_page, ours_page = ref_pages[sheet], ours_pages[sheet]
        whole_page_ink = ink(ref_page, args.dpi)
        ref_vector_points = sample_points(stroke_segments(ref_page))
        for image in ref_page.get_images(full=True):
            ref_page.delete_image(image[0])
        vector_layer_ink = ink(ref_page, args.dpi)
        ours_points = sample_points(stroke_segments(ours_page))
        vector_share, count = matched_share(ours_points, vector_layer_ink, args.dpi)
        whole_share, _ = matched_share(ours_points, whole_page_ink, args.dpi)
        covered, ref_count = matched_share(ref_vector_points, ink(ours_page, args.dpi), args.dpi)
        print(f"{sheet}  {count:11d}  {vector_share * 100:34.2f}%  {whole_share * 100:22.2f}%  "
              f"{covered * 100:6.2f}% of {ref_count}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
