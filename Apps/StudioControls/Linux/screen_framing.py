"""Vignette metadata and filter settings used to generate the offline scene template."""

import math

from lab_catalog import CATALOG

VIGNETTE_FILTER = CATALOG["vignetteFilter"]
VIGNETTES = {
    item["key"]: (item["sourceName"], item["targetSource"], item["label"])
    for item in CATALOG["vignettes"]
}


def bounded(value, low, high):
    value = float(value)
    if not math.isfinite(value):
        raise ValueError("Framing values must be finite")
    return max(low, min(high, value))


def vignette_settings(enabled, strength):
    strength = round(bounded(strength, 0, 100))
    return {
        "opacity": strength / 100 if enabled else 0.0,
        "lab_enabled": bool(enabled),
        "lab_strength": strength,
    }
