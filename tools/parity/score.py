#!/usr/bin/env python3
"""Line-parity score between a Revit reference PDF and an RvtIO print.

The metric is the one the print journal was measured with:

* render both pages at 100 dpi in grayscale;
* ink is a pixel darker than 140;
* line ink is the ink that a 3x3 erosion removes, ``ink & ~erosion(ink, 3x3)``,
  so thin strokes count and solid fills do not dominate;
* a line-ink pixel matches when the other page has line ink within a 5x5
  square (0.5 mm at 100 dpi).

recall    = reference line ink matched by our line ink / reference line ink
precision = our line ink matched by reference line ink / our line ink

Usage:
    python tools/parity/score.py REF.pdf OURS.pdf [--sheet A103] [--crop X0 Y0 X1 Y1] [--self-check]

Without ``--sheet`` every sheet found in both files is scored. A page is
identified by the sheet number printed on it (A001, A101..A105); a one-page
OURS file is matched to the reference page carrying the same sheet number.

``--crop`` is in PDF points and applies to both pages; use it for the block
checks (for example the A103 panel block 330 1040 405 1120).

``--self-check`` erases the thin line ink from our page and fails unless the
recall drops: it proves the metric actually reads thin strokes.
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import fitz
import numpy as np
from scipy import ndimage

DPI = 100
INK_THRESHOLD = 140
SHEETS = ("A001", "A101", "A102", "A103", "A104", "A105")


def render(page: fitz.Page) -> np.ndarray:
    scale = DPI / 72.0
    pix = page.get_pixmap(matrix=fitz.Matrix(scale, scale), colorspace=fitz.csGRAY)
    return np.frombuffer(pix.samples, dtype=np.uint8).reshape(pix.height, pix.width)


def sheet_of(page: fitz.Page) -> str | None:
    text = page.get_text()
    for sheet in SHEETS:
        if sheet in text:
            return sheet
    return None


def line_ink(gray: np.ndarray) -> np.ndarray:
    ink = gray < INK_THRESHOLD
    return ink & ~ndimage.binary_erosion(ink, np.ones((3, 3), dtype=bool))


def score(ref: np.ndarray, ours: np.ndarray) -> tuple[float, float, int, int]:
    height = min(ref.shape[0], ours.shape[0])
    width = min(ref.shape[1], ours.shape[1])
    ref = ref[:height, :width]
    ours = ours[:height, :width]
    ref_line = line_ink(ref)
    ours_line = line_ink(ours)
    near_ref = ndimage.binary_dilation(ref_line, np.ones((5, 5), dtype=bool))
    near_ours = ndimage.binary_dilation(ours_line, np.ones((5, 5), dtype=bool))
    recall = (ref_line & near_ours).sum() / max(1, ref_line.sum())
    precision = (ours_line & near_ref).sum() / max(1, ours_line.sum())
    return recall, precision, int(ref_line.sum()), int(ours_line.sum())


def crop_pages(ref: fitz.Page, ours: fitz.Page, crop: tuple[float, float, float, float]):
    x0, y0, x1, y1 = crop
    scale = DPI / 72.0
    clip = fitz.Rect(x0, y0, x1, y1)
    ref_pix = ref.get_pixmap(matrix=fitz.Matrix(scale, scale), colorspace=fitz.csGRAY, clip=clip)
    ours_pix = ours.get_pixmap(matrix=fitz.Matrix(scale, scale), colorspace=fitz.csGRAY, clip=clip)
    return (np.frombuffer(ref_pix.samples, dtype=np.uint8).reshape(ref_pix.height, ref_pix.width),
            np.frombuffer(ours_pix.samples, dtype=np.uint8).reshape(ours_pix.height, ours_pix.width))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("reference", type=Path)
    parser.add_argument("ours", type=Path)
    parser.add_argument("--sheet", choices=SHEETS, help="score only this sheet")
    parser.add_argument("--crop", nargs=4, type=float, metavar=("X0", "Y0", "X1", "Y1"),
                        help="crop rectangle in PDF points")
    parser.add_argument("--self-check", action="store_true",
                        help="erase our thin lines and fail unless recall drops")
    args = parser.parse_args()

    ref_doc = fitz.open(str(args.reference))
    ours_doc = fitz.open(str(args.ours))

    pairs: list[tuple[str, fitz.Page, fitz.Page]] = []
    if args.sheet:
        ref_page = next((ref_doc[i] for i in range(ref_doc.page_count) if sheet_of(ref_doc[i]) == args.sheet), None)
        ours_page = next((ours_doc[i] for i in range(ours_doc.page_count) if sheet_of(ours_doc[i]) == args.sheet), None)
        if ref_page is None or ours_page is None:
            print(f"sheet {args.sheet} not found in both files", file=sys.stderr)
            return 2
        pairs.append((args.sheet, ref_page, ours_page))
    else:
        ref_pages = {sheet_of(ref_doc[i]): i for i in range(ref_doc.page_count) if sheet_of(ref_doc[i])}
        ours_pages = {sheet_of(ours_doc[i]): i for i in range(ours_doc.page_count) if sheet_of(ours_doc[i])}
        for sheet in SHEETS:
            if sheet in ref_pages and sheet in ours_pages:
                pairs.append((sheet, ref_doc[ref_pages[sheet]], ours_doc[ours_pages[sheet]]))
        if not pairs:
            print("no matching sheets; pass --sheet for a one-page print", file=sys.stderr)
            return 2

    failed = False
    for sheet, ref_page, ours_page in pairs:
        if args.crop:
            ref, ours = crop_pages(ref_page, ours_page, tuple(args.crop))
        else:
            ref, ours = render(ref_page), render(ours_page)
        recall, precision, ref_px, ours_px = score(ref, ours)
        print(f"{sheet}: recall={recall * 100:.2f}% precision={precision * 100:.2f}% "
              f"line_ink ref={ref_px} ours={ours_px}")
        if args.self_check:
            erased = ours.copy()
            erased[line_ink(ours)] = 255
            erased_recall, _, _, _ = score(ref, erased)
            status = "ok" if erased_recall < recall else "FAIL"
            print(f"  self-check: recall without our thin lines {erased_recall * 100:.2f}% "
                  f"(was {recall * 100:.2f}%) {status}")
            failed |= erased_recall >= recall
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
