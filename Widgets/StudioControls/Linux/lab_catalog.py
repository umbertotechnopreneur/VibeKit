"""GTK and the offline scene generator read the same catalog that the .NET core embeds."""

import json
from pathlib import Path

CATALOG = json.loads(
    (Path(__file__).resolve().parents[1] / "Shared/scene-catalog.json").read_text(encoding="utf-8")
)
CANVAS = CATALOG["canvasWidth"], CATALOG["canvasHeight"]
FULL_FRAME = (0, 0, *CANVAS)


def _rectangle(bounds):
    return tuple(bounds[key] for key in ("x", "y", "width", "height"))


OUTRO_CAMERA_RECT = _rectangle(CATALOG["outroCameraBounds"])
COMPARISON_RECTS = tuple(_rectangle(bounds) for bounds in CATALOG["comparisonBounds"])
CARD_SOURCES = tuple((card["sourceName"], card["fileName"]) for card in CATALOG["cardSources"])
