// SPDX-License-Identifier: MIT
import Clutter from 'gi://Clutter';
import Cogl from 'gi://Cogl';
import GObject from 'gi://GObject';
import Shell from 'gi://Shell';

export const DegaussEffect = GObject.registerClass({GTypeName: 'VibewareDegaussEffect'},
class extends Shell.GLSLEffect {
    vfunc_paint(node, context, flags) {
        const framebuffer = context.get_framebuffer();
        const clip = context.get_redraw_clip();
        const sameClip = clip ? this._clip?.equal(clip) : !this._clip;
        if (framebuffer !== this._framebuffer?.deref() || !sameClip) {
            this._framebuffer = new WeakRef(framebuffer);
            this._clip = clip?.copy() ?? null;
            flags |= Clutter.EffectPaintFlags.ACTOR_DIRTY;
        }
        super.vfunc_paint(node, context, flags);
    }

    vfunc_build_pipeline() {
        this.add_glsl_snippet(Cogl.SnippetHook.VERTEX, 'varying vec2 screenPosition;', `
            vec4 projected = cogl_modelview_projection_matrix * cogl_position_in;
            screenPosition = vec2(0.5) + vec2(0.5, -0.5) * projected.xy / projected.w;
        `, false);
        this.add_glsl_snippet(Cogl.SnippetHook.FRAGMENT, `
            varying vec2 screenPosition;
            uniform sampler2D desktopTexture;
            uniform vec4 displayBounds;
            uniform vec2 displayAspect;
            uniform vec2 effectFrame;
            uniform vec4 greenPatch;
            uniform vec4 redPatch;
            uniform vec3 greenShape;
            uniform vec3 redShape;
            float patchStrength(vec2 uv, vec4 geometry, vec3 shape, float amount) {
                vec2 offset = (uv - geometry.xy) / geometry.zw;
                float distanceSquared = dot(offset, offset);
                vec2 direction = offset * inversesqrt(max(distanceSquared, 0.000001));
                // Keep opposite directions symmetric so growth does not shift the visible center.
                float outline = 1.0 + 0.4 * shape.x * (direction.x * direction.x - direction.y * direction.y) +
                    0.5 * shape.y * direction.x * direction.y;
                float size = mix(0.12, 1.0, amount) * outline;
                return amount * exp2(-4.0 * distanceSquared / (size * size));
            }
        `, `
            vec2 uv = cogl_tex_coord_in[0].xy;
            vec2 local = (screenPosition - displayBounds.xy) / displayBounds.zw;
            if (any(lessThan(local, vec2(0.0))) || any(greaterThanEqual(local, vec2(1.0)))) {
                cogl_color_out = texture2D(desktopTexture, uv) * cogl_color_in;
                return;
            }

            vec2 textureScale = displayBounds.zw;
            float phase = effectFrame.y;
            vec4 pixel;
            if (phase >= 0.0) {
                float envelope = smoothstep(0.0, 0.035, phase) * (1.0 - phase) * exp(-3.0 * phase);
                float swing = envelope * sin(phase * 72.0);
                float angle = 0.065 * swing;
                float aspect = displayAspect.x / displayAspect.y;
                vec2 point = (local - 0.5) * vec2(aspect, 1.0);
                vec2 rotated = vec2(cos(angle) * point.x - sin(angle) * point.y,
                    sin(angle) * point.x + cos(angle) * point.y) / vec2(aspect, 1.0) + 0.5;
                rotated.y += swing * (0.058 + 0.023 * sin(local.x * 6.2831853));
                vec2 split = vec2(0.007, 0.002) * swing;
                vec2 minimum = 0.5 / displayAspect;
                vec2 maximum = 1.0 - minimum;
                pixel = texture2D(desktopTexture, uv + (clamp(rotated, minimum, maximum) - local) * textureScale);
                pixel.r = texture2D(desktopTexture, uv + (clamp(rotated + split, minimum, maximum) - local) * textureScale).r;
                pixel.b = texture2D(desktopTexture, uv + (clamp(rotated - split, minimum, maximum) - local) * textureScale).b;
            } else {
                pixel = texture2D(desktopTexture, uv);
            }

            float amount = clamp(effectFrame.x, 0.0, 1.0);
            float saturation = 0.35 + 0.65 * amount;
            vec3 green = mix(vec3(0.57), vec3(0.22, 0.90, 0.32), saturation);
            vec3 red = mix(vec3(0.57), vec3(0.96, 0.20, 0.15), saturation);
            pixel.rgb = mix(pixel.rgb, pixel.a * green, 0.35 * patchStrength(local, greenPatch, greenShape, amount));
            pixel.rgb = mix(pixel.rgb, pixel.a * red, 0.35 * patchStrength(local, redPatch, redShape, amount));
            cogl_color_out = pixel * cogl_color_in;
        `, true);
    }

    setDisplay(monitor, stageWidth, stageHeight) {
        this._set('displayBounds', [monitor.x / stageWidth, monitor.y / stageHeight,
            monitor.width / stageWidth, monitor.height / stageHeight]);
        this._set('displayAspect', [monitor.width, monitor.height]);
    }

    setFrame(amount, pulse) {
        this._set('effectFrame', [amount, pulse]);
        // The changed transform can sample beyond the compositor's last damage region.
        this.get_actor()?.queue_redraw();
    }

    newAppearance() {
        let side = Math.floor(Math.random() * 4);
        for (const name of ['green', 'red']) {
            const along = 0.3 + 0.4 * Math.random();
            const centers = [[along, 0.25], [0.75, along], [along, 0.75], [0.25, along]];
            this._set(name + 'Patch', [...centers[side], 0.18 + 0.22 * Math.random(), 0.18 + 0.25 * Math.random()]);
            this._set(name + 'Shape', [Math.random() - 0.5, Math.random() - 0.5, Math.random() - 0.5]);
            side = (side + 2) % 4;
        }
    }

    _set(name, values) {
        this.set_uniform_float(this.get_uniform_location(name), values.length, values);
    }
});
