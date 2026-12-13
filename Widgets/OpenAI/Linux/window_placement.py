"""GTK window coordinates are logical pixels. Only X11 exposes the desktop origin."""
import ctypes
import ctypes.util
from contextlib import contextmanager
from functools import lru_cache

import gi
try:
    gi.require_version("GdkX11", "4.0")
    from gi.repository import GdkX11
except (ImportError, ValueError):
    GdkX11 = None


def is_x11(surface):
    return GdkX11 is not None and isinstance(surface, GdkX11.X11Surface)


class XClientMessage(ctypes.Structure):
    _fields_ = [("type", ctypes.c_int), ("serial", ctypes.c_ulong), ("send_event", ctypes.c_int),
                ("display", ctypes.c_void_p), ("window", ctypes.c_ulong), ("message_type", ctypes.c_ulong),
                ("format", ctypes.c_int), ("data", ctypes.c_long * 5)]


class XEvent(ctypes.Union):
    _fields_ = [("client", XClientMessage), ("pad", ctypes.c_long * 24)]


@lru_cache(maxsize=1)
def x11_library():
    library = ctypes.util.find_library("X11")
    if not library:
        raise RuntimeError("X11 library is unavailable.")
    x11 = ctypes.CDLL(library)
    ptr, xid, number = ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int
    x11.XOpenDisplay.argtypes, x11.XOpenDisplay.restype = [ctypes.c_char_p], ptr
    x11.XCloseDisplay.argtypes = [ptr]
    x11.XDefaultRootWindow.argtypes, x11.XDefaultRootWindow.restype = [ptr], xid
    x11.XInternAtom.argtypes, x11.XInternAtom.restype = [ptr, ctypes.c_char_p, number], xid
    x11.XSendEvent.argtypes = [ptr, xid, number, ctypes.c_long, ctypes.POINTER(XEvent)]
    x11.XTranslateCoordinates.argtypes = [ptr, xid, xid, number, number, ctypes.POINTER(number),
                                          ctypes.POINTER(number), ctypes.POINTER(xid)]
    x11.XMoveWindow.argtypes = [ptr, xid, number, number]
    return x11


@contextmanager
def x11_window(surface):
    x11 = x11_library()
    display = x11.XOpenDisplay(surface.get_display().get_name().encode())
    if not display:
        raise RuntimeError("Cannot connect to the X11 display.")
    try:
        yield x11, display, surface.get_xid(), x11.XDefaultRootWindow(display)
    finally:
        x11.XCloseDisplay(display)


def request_x11_state(surface, enabled, atom):
    with x11_window(surface) as (x11, display, window, root):
        event = XEvent()
        event.client.type, event.client.display, event.client.window = 33, display, window
        event.client.message_type = x11.XInternAtom(display, b"_NET_WM_STATE", False)
        event.client.format = 32
        event.client.data[0] = int(enabled)
        event.client.data[1] = x11.XInternAtom(display, atom, False)
        event.client.data[3] = 1
        if not x11.XSendEvent(display, root, False, (1 << 19) | (1 << 20), ctypes.byref(event)):
            raise RuntimeError("Could not request the X11 window state.")


def work_area(monitor):
    if monitor is None:
        return None
    if hasattr(monitor, "get_workarea"):
        area = monitor.get_workarea()
        if area and area.width > 0 and area.height > 0:
            return area
    return monitor.get_geometry()


def monitor_id(monitor):
    return "x11:" + (monitor.get_connector() or monitor.get_model() or "default")


def placement_area(surface, saved=None):
    display = surface.get_display()
    current = display.get_monitor_at_surface(surface)
    if saved and is_x11(surface) and saved.get("monitorId"):
        monitors = display.get_monitors()
        for index in range(monitors.get_n_items()):
            monitor = monitors.get_item(index)
            if monitor_id(monitor) == saved["monitorId"]:
                return work_area(monitor), (saved["x"], saved["y"])
        # The previous display was disconnected. Keep the entire widget on a live display.
        return work_area(current), (24, 24)
    return work_area(current), None


def move_inside(surface, area, offset, width, height):
    if not is_x11(surface) or area is None or offset is None:
        return
    x = area.x + max(0, min(offset[0], area.width - width))
    y = area.y + max(0, min(offset[1], area.height - height))
    scale = surface.get_scale_factor()
    with x11_window(surface) as (x11, display, window, _):
        x11.XMoveWindow(display, window, x * scale, y * scale)


def capture_placement(surface, previous):
    # Preserve the last known X11 location when running a Wayland session.
    saved = dict(previous or {"monitorId": "", "x": 0, "y": 0})
    saved.update(width=surface.get_width(), height=surface.get_height())
    if is_x11(surface):
        monitor = surface.get_display().get_monitor_at_surface(surface)
        area = work_area(monitor)
        if area is not None:
            x, y, child = ctypes.c_int(), ctypes.c_int(), ctypes.c_ulong()
            with x11_window(surface) as (x11, display, window, root):
                if x11.XTranslateCoordinates(display, window, root, 0, 0, ctypes.byref(x),
                                             ctypes.byref(y), ctypes.byref(child)):
                    scale = surface.get_scale_factor()
                    saved.update(monitorId=monitor_id(monitor), x=round(x.value / scale) - area.x,
                                 y=round(y.value / scale) - area.y)
    return saved
