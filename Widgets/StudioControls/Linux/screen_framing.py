"""Vignette metadata and filter settings used to generate the offline scene template."""

import math

SCREEN_SOURCE = "ASUS ProArt"
VIGNETTE_FILTER = "Vignette intensity"
VIGNETTES = {
    "screen": ("Screen vignette", SCREEN_SOURCE, "Screen"),
    "camera": ("Webcam vignette", "Logitech Brio", "Webcam"),
    "hardware": ("Hardware vignette", "Sony", "Hardware"),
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
