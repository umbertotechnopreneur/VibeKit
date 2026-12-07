#!/usr/bin/env python3
"""Exercise the actual GNOME fragment shader in hidden Windows OpenGL/WGL.

Run from WaterRipple with Python 3: python tests/windows-gnome-shader.py
Uses only synthetic pixels, no desktop capture and no external Python packages.
This verifies GLSL rendering, not GNOME's compositor, actor clipping or input.
"""
import ctypes as c
from ctypes import wintypes as w
from pathlib import Path
import re
import sys

if sys.platform != 'win32':
    raise SystemExit('This check requires Windows and a working OpenGL driver.')

user = c.WinDLL('user32', use_last_error=True)
gdi = c.WinDLL('gdi32', use_last_error=True)
gl = c.WinDLL('opengl32', use_last_error=True)
P = c.c_void_p
U = c.c_uint
I = c.c_int
F = c.c_float
S = c.c_size_t


def api(dll, name, result, *args):
    fn = getattr(dll, name)
    fn.restype, fn.argtypes = result, args
    return fn


create_window = api(user, 'CreateWindowExW', w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR,
                    w.DWORD, I, I, I, I, w.HWND, w.HMENU, w.HINSTANCE, P)
get_dc = api(user, 'GetDC', w.HDC, w.HWND)
release_dc = api(user, 'ReleaseDC', I, w.HWND, w.HDC)
destroy_window = api(user, 'DestroyWindow', w.BOOL, w.HWND)


class PixelFormat(c.Structure):
    _fields_ = [('nSize', w.WORD), ('nVersion', w.WORD), ('dwFlags', w.DWORD),
                ('iPixelType', c.c_ubyte), ('cColorBits', c.c_ubyte),
                ('cRedBits', c.c_ubyte), ('cRedShift', c.c_ubyte),
                ('cGreenBits', c.c_ubyte), ('cGreenShift', c.c_ubyte),
                ('cBlueBits', c.c_ubyte), ('cBlueShift', c.c_ubyte),
                ('cAlphaBits', c.c_ubyte), ('cAlphaShift', c.c_ubyte),
                ('cAccumBits', c.c_ubyte), ('cAccumRedBits', c.c_ubyte),
                ('cAccumGreenBits', c.c_ubyte), ('cAccumBlueBits', c.c_ubyte),
                ('cAccumAlphaBits', c.c_ubyte), ('cDepthBits', c.c_ubyte),
                ('cStencilBits', c.c_ubyte), ('cAuxBuffers', c.c_ubyte),
                ('iLayerType', c.c_ubyte), ('bReserved', c.c_ubyte),
                ('dwLayerMask', w.DWORD), ('dwVisibleMask', w.DWORD), ('dwDamageMask', w.DWORD)]


choose_format = api(gdi, 'ChoosePixelFormat', I, w.HDC, c.POINTER(PixelFormat))
set_format = api(gdi, 'SetPixelFormat', w.BOOL, w.HDC, I, c.POINTER(PixelFormat))
make_context = api(gl, 'wglCreateContext', P, w.HDC)
make_current = api(gl, 'wglMakeCurrent', w.BOOL, w.HDC, P)
delete_context = api(gl, 'wglDeleteContext', w.BOOL, P)
get_proc = api(gl, 'wglGetProcAddress', P, c.c_char_p)


def extension(name, result, *args):
    address = get_proc(name.encode('ascii'))
    if not address or address in (1, 2, 3, c.c_void_p(-1).value):
        raise RuntimeError(f'OpenGL function {name} is unavailable')
    return c.WINFUNCTYPE(result, *args)(address)


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def main():
    size = 256
    source = (Path(__file__).resolve().parents[1] /
              'Linux/extension/ripple@vibeware.local/effect.js').read_text(encoding='utf-8')
    declarations = re.search(r'const DECLARATIONS = `(.*?)`;', source, re.S)
    body = re.search(r'const CODE = `(.*?)`;', source, re.S)
    require(declarations is not None and body is not None, 'Could not extract production GLSL snippets')
    fragment = ('#version 120\n' + declarations.group(1) + '\nvoid main() {\n' +
                body.group(1).replace('cogl_tex_coord_in[0].xy', 'gl_TexCoord[0].xy')
                .replace('cogl_color_out', 'gl_FragColor').replace('cogl_color_in', 'gl_Color') + '\n}\n')

    # WS_POPUP without WS_VISIBLE creates a window with an exact 256x256 client area.
    hwnd = create_window(0, 'STATIC', 'WaterRipple GLSL check', 0x80000000,
                         0, 0, size, size, None, None, None, None)
    require(hwnd, 'Could not create hidden window')
    dc = get_dc(hwnd)
    require(dc, 'Could not obtain hidden-window device context')
    context = None
    try:
        pfd = PixelFormat()
        pfd.nSize, pfd.nVersion = c.sizeof(pfd), 1
        pfd.dwFlags = 0x00000004 | 0x00000020 | 0x00000001  # window, OpenGL, double buffer
        pfd.cColorBits, pfd.cAlphaBits = 32, 8
        chosen = choose_format(dc, c.byref(pfd))
        require(chosen and set_format(dc, chosen, c.byref(pfd)), 'Could not set OpenGL pixel format')
        context = make_context(dc)
        require(context and make_current(dc, context), 'Could not activate OpenGL context')

        create_shader = extension('glCreateShader', U, U)
        shader_source = extension('glShaderSource', None, U, I, c.POINTER(c.c_char_p), c.POINTER(I))
        compile_shader = extension('glCompileShader', None, U)
        shader_iv = extension('glGetShaderiv', None, U, U, c.POINTER(I))
        shader_log = extension('glGetShaderInfoLog', None, U, I, c.POINTER(I), c.c_char_p)
        create_program = extension('glCreateProgram', U)
        attach_shader = extension('glAttachShader', None, U, U)
        link_program = extension('glLinkProgram', None, U)
        program_iv = extension('glGetProgramiv', None, U, U, c.POINTER(I))
        program_log = extension('glGetProgramInfoLog', None, U, I, c.POINTER(I), c.c_char_p)
        use_program = extension('glUseProgram', None, U)
        uniform_location = extension('glGetUniformLocation', I, U, c.c_char_p)
        uniform1i = extension('glUniform1i', None, I, I)
        uniform1f = extension('glUniform1f', None, I, F)
        uniform2f = extension('glUniform2f', None, I, F, F)
        uniform4f = extension('glUniform4f', None, I, F, F, F, F)
        shader = create_shader(0x8B30)  # GL_FRAGMENT_SHADER
        encoded = c.c_char_p(fragment.encode('utf-8'))
        shader_source(shader, 1, c.byref(encoded), None)
        compile_shader(shader)
        status = I()
        shader_iv(shader, 0x8B81, c.byref(status))  # GL_COMPILE_STATUS
        if not status.value:
            log = c.create_string_buffer(16384)
            shader_log(shader, len(log), None, log)
            raise RuntimeError('Production GLSL compile failed: ' + log.value.decode(errors='replace'))
        program = create_program()
        attach_shader(program, shader)
        link_program(program)
        program_iv(program, 0x8B82, c.byref(status))  # GL_LINK_STATUS
        if not status.value:
            log = c.create_string_buffer(16384)
            program_log(program, len(log), None, log)
            raise RuntimeError('Production GLSL link failed: ' + log.value.decode(errors='replace'))
        use_program(program)

        gen_textures = api(gl, 'glGenTextures', None, I, c.POINTER(U))
        bind_texture = api(gl, 'glBindTexture', None, U, U)
        texture_parameter = api(gl, 'glTexParameteri', None, U, U, I)
        texture_image = api(gl, 'glTexImage2D', None, U, I, I, I, I, I, U, U, P)
        gen_framebuffers = extension('glGenFramebuffers', None, I, c.POINTER(U))
        bind_framebuffer = extension('glBindFramebuffer', None, U, U)
        framebuffer_texture = extension('glFramebufferTexture2D', None, U, U, U, U, I)
        framebuffer_status = extension('glCheckFramebufferStatus', U, U)
        viewport = api(gl, 'glViewport', None, I, I, I, I)
        begin = api(gl, 'glBegin', None, U)
        end = api(gl, 'glEnd', None)
        texcoord = api(gl, 'glTexCoord2f', None, F, F)
        vertex = api(gl, 'glVertex2f', None, F, F)
        color = api(gl, 'glColor4f', None, F, F, F, F)
        draw_buffer = api(gl, 'glDrawBuffer', None, U)
        read_buffer = api(gl, 'glReadBuffer', None, U)
        read_pixels = api(gl, 'glReadPixels', None, I, I, I, I, U, U, P)
        gl_finish = api(gl, 'glFinish', None)
        gl_error = api(gl, 'glGetError', U)
        texture = U()
        gen_textures(1, c.byref(texture))
        bind_texture(0x0DE1, texture)  # GL_TEXTURE_2D
        for parameter in (0x2801, 0x2800):  # min/mag filter
            texture_parameter(0x0DE1, parameter, 0x2601)  # GL_LINEAR
        for parameter in (0x2802, 0x2803):  # S/T wrap
            texture_parameter(0x0DE1, parameter, 0x812F)  # GL_CLAMP_TO_EDGE
        image = bytearray()
        for y in range(size):
            for x in range(size):
                image.extend((x, y, (3 * x + 5 * y) % 256, 255))
        pixels = (c.c_ubyte * len(image)).from_buffer(image)
        texture_image(0x0DE1, 0, 0x8058, size, size, 0, 0x1908, 0x1401, pixels)
        # Render to an FBO: a hidden window's default back buffer can be clipped.
        destination, framebuffer = U(), U()
        gen_textures(1, c.byref(destination))
        bind_texture(0x0DE1, destination)
        texture_parameter(0x0DE1, 0x2801, 0x2601)
        texture_parameter(0x0DE1, 0x2800, 0x2601)
        texture_image(0x0DE1, 0, 0x8058, size, size, 0, 0x1908, 0x1401, None)
        gen_framebuffers(1, c.byref(framebuffer))
        bind_framebuffer(0x8D40, framebuffer)  # GL_FRAMEBUFFER
        framebuffer_texture(0x8D40, 0x8CE0, 0x0DE1, destination, 0)
        require(framebuffer_status(0x8D40) == 0x8CD5, 'Offscreen framebuffer is incomplete')
        bind_texture(0x0DE1, texture)
        viewport(0, 0, size, size)
        draw_buffer(0x8CE0)  # GL_COLOR_ATTACHMENT0
        read_buffer(0x8CE0)
        color(1, 1, 1, 1)

        def location(name):
            loc = uniform_location(program, name.encode('ascii'))
            require(loc >= 0, f'Missing production uniform {name}')
            return loc

        uniform1i(location('rippleTexture'), 0)
        uniform2f(location('rippleSize'), size, size)
        uniform4f(location('rippleShape'), 40, 100, 24, 2)
        uniform4f(location('rippleFade'), 3.2, 1.2, 0, 0)
        uniform2f(location('rippleExtra'), 1, 0)
        uniform4f(location('rippleFilters'), 0, 0, 0, 0)
        uniform1f(location('rippleLiquid'), 0)

        def render(x, y, age, monitor):
            uniform2f(location('rippleCenter'), x, y)
            uniform1f(location('rippleAge'), age)
            uniform4f(location('rippleMonitor'), *monitor)
            begin(0x0007)  # GL_QUADS
            for u, v in ((0, 0), (1, 0), (1, 1), (0, 1)):
                texcoord(u, v)
                vertex(2 * u - 1, 2 * v - 1)
            end()
            gl_finish()
            output = (c.c_ubyte * (size * size * 4))()
            read_pixels(0, 0, size, size, 0x1908, 0x1401, output)
            require(gl_error() == 0, 'OpenGL rendering or readback failed')
            return bytes(output)

        close = (0, 0, size, size)
        distant = (-1000, -1000, size + 1000, size + 1000)
        a, b = render(80, 128, .1, close), render(80, 128, .1, distant)
        # Compare only the interior: the monitor boundary deliberately changes edge taper.
        for y in range(40, 216):
            start, stop = (y * size + 40) * 4, (y * size + 216) * 4
            require(a[start:stop] == b[start:stop], 'Reflection appeared before reaching the monitor')
        for name, x, y, px, py in (
                ('left', 32, 128, 56, 128), ('right', 224, 128, 200, 128),
                ('top', 128, 32, 128, 56), ('bottom', 128, 224, 128, 200)):
            near, far = render(x, y, .8, close), render(x, y, .8, distant)
            index = (py * size + px) * 4
            require(any(abs(near[index + i] - far[index + i]) > 1 for i in range(3)),
                    f'No reflected front detected at the {name} monitor edge')
        print('PASS production GNOME GLSL via hidden WGL: no early reflection and four monitor edges')
    finally:
        if context:
            make_current(None, None)
            delete_context(context)
        release_dc(hwnd, dc)
        destroy_window(hwnd)


if __name__ == '__main__':
    main()
