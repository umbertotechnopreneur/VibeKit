// SPDX-License-Identifier: GPL-3.0-or-later
import GObject from 'gi://GObject';
import Shell from 'gi://Shell';
import Cogl from 'gi://Cogl';

const DECLARATIONS = `
uniform sampler2D rippleTexture;
uniform vec2 rippleSize;
uniform vec2 rippleCenter;
uniform vec4 rippleMonitor; // left, top, right, bottom, in patch coordinates
uniform vec4 rippleShape; // strength, speed, wavelength, number of rings
uniform vec4 rippleFade;  // lifetime, damping, light, initial radius
uniform vec2 rippleExtra; // aspect, inverted
uniform vec4 rippleFilters; // chromatic separation, blend, crest, secondary waves
uniform float rippleLiquid;
uniform float rippleAge;

// A reflected source contributes only within the existing clipped patch.
// Its center is mirrored across a real monitor edge, never a window edge.
vec4 reflectedWave(vec2 p, vec2 center, float sigma) {
    float aspect = rippleExtra.x;
    vec2 delta = p - center;
    vec2 ellipse = vec2(delta.x, delta.y / aspect);
    float r = length(ellipse);
    float q = r - rippleFade.w - rippleAge * rippleShape.y;
    float envelope = exp(-q*q/(2.0*sigma*sigma));
    float phase = q * 6.28318530718 / rippleShape.z;
    float shape = sin(phase) + rippleFilters.w * 0.35 * sin(phase * 3.0)
        + rippleLiquid * 0.65 * clamp(q / max(sigma * 3.0, 1.0), -1.0, 1.0);
    vec2 normal = vec2(ellipse.x, ellipse.y / aspect) / max(r, 0.001);
    return vec4(normal * shape * envelope,
        envelope * pow(max(cos(phase), 0.0), 4.0), cos(phase) * envelope);
}
`;

const CODE = `
vec2 uv = cogl_tex_coord_in[0].xy;
vec2 p = uv * rippleSize;
vec2 delta = p - rippleCenter;
float aspect = rippleExtra.x;
vec2 ellipse = vec2(delta.x, delta.y / aspect);
float r = length(ellipse);
float sigma = max(2.0, rippleShape.z * rippleShape.w / 6.0);
float q = r - rippleFade.w - rippleAge * rippleShape.y;
float envelope = exp(-q*q/(2.0*sigma*sigma));
float fade = pow(max(0.0,1.0-rippleAge/rippleFade.x),rippleFade.y)
           * min(1.0,rippleAge/0.09);
// Taper at crop edges, except at the actual monitor boundary, where there is
// no adjacent screen pixel to match. A zero monitor uniform disables reflection.
bool validMonitor = rippleMonitor.z > rippleMonitor.x && rippleMonitor.w > rippleMonitor.y;
vec4 edgeDistance = vec4(p.x, p.y, rippleSize.x-p.x, rippleSize.y-p.y);
if (validMonitor) {
    if (abs(rippleMonitor.x) < 0.01) edgeDistance.x = 100000.0;
    if (abs(rippleMonitor.y) < 0.01) edgeDistance.y = 100000.0;
    if (abs(rippleMonitor.z-rippleSize.x) < 0.01) edgeDistance.z = 100000.0;
    if (abs(rippleMonitor.w-rippleSize.y) < 0.01) edgeDistance.w = 100000.0;
}
float edge = min(min(edgeDistance.x,edgeDistance.y),min(edgeDistance.z,edgeDistance.w));
float taper = min(40.0, 0.25 * min(rippleSize.x, rippleSize.y));
float border = smoothstep(0.1 * taper, taper, edge);
float phase = q * 6.28318530718 / rippleShape.z;
float shape = sin(phase) + rippleFilters.w * 0.35 * sin(phase * 3.0)
    + rippleLiquid * 0.65 * clamp(q / max(sigma * 3.0, 1.0), -1.0, 1.0);
float amount = rippleShape.x * fade * shape * envelope * border;
amount *= mix(1.0,-1.0,rippleExtra.y);
vec2 normal = vec2(ellipse.x,ellipse.y/aspect)/max(r,0.001);
vec2 displacement = normal * amount;
float reflectedCrest = 0.0;
float reflectedLight = 0.0;
if (validMonitor) {
    // Skip mirrors until the wave is close enough to the monitor edge. Three
    // sigma includes the visible Gaussian tail and avoids a hard leading edge.
    float reach = rippleFade.w + rippleAge * rippleShape.y + 3.0 * sigma;
    bool left = reach >= rippleCenter.x - rippleMonitor.x;
    bool right = reach >= rippleMonitor.z - rippleCenter.x;
    bool top = reach >= (rippleCenter.y - rippleMonitor.y) / aspect;
    bool bottom = reach >= (rippleMonitor.w - rippleCenter.y) / aspect;
    float mx = 2.0 * rippleMonitor.x - rippleCenter.x;
    float px = 2.0 * rippleMonitor.z - rippleCenter.x;
    float my = 2.0 * rippleMonitor.y - rippleCenter.y;
    float py = 2.0 * rippleMonitor.w - rippleCenter.y;
    vec4 reflections = vec4(0.0);
    if (left) reflections += reflectedWave(p, vec2(mx, rippleCenter.y), sigma);
    if (right) reflections += reflectedWave(p, vec2(px, rippleCenter.y), sigma);
    if (top) reflections += reflectedWave(p, vec2(rippleCenter.x, my), sigma);
    if (bottom) reflections += reflectedWave(p, vec2(rippleCenter.x, py), sigma);
    if (left && top) reflections += reflectedWave(p, vec2(mx, my), sigma);
    if (right && top) reflections += reflectedWave(p, vec2(px, my), sigma);
    if (left && bottom) reflections += reflectedWave(p, vec2(mx, py), sigma);
    if (right && bottom) reflections += reflectedWave(p, vec2(px, py), sigma);
    float reflectionStrength = 0.7;
    displacement += reflections.xy * rippleShape.x * fade * border *
        mix(1.0, -1.0, rippleExtra.y) * reflectionStrength;
    reflectedCrest = reflections.z * reflectionStrength;
    reflectedLight = reflections.w * reflectionStrength;
}
vec2 uvShift = displacement/rippleSize;
vec2 displaced = clamp(uv+uvShift,vec2(0.001),vec2(0.999));
vec4 color = texture2D(rippleTexture,displaced);
if (rippleFilters.x > 0.0 && rippleFilters.y > 0.0) {
    float red = texture2D(rippleTexture,clamp(displaced+uvShift*rippleFilters.x,vec2(0.001),vec2(0.999))).r;
    float blue = texture2D(rippleTexture,clamp(displaced-uvShift*rippleFilters.x,vec2(0.001),vec2(0.999))).b;
    color.rgb = vec3(mix(color.r,red,rippleFilters.y),color.g,mix(color.b,blue,rippleFilters.y));
}
float crest = fade * fade * (envelope * pow(max(cos(phase), 0.0), 4.0) + reflectedCrest) * border;
color.rgb += (1.0 - color.rgb) * clamp(crest * rippleFilters.z * 0.5, 0.0, 1.0);
float light = 1.0+rippleFade.z*fade*(cos(phase)*envelope + reflectedLight)*border;
cogl_color_out = vec4(color.rgb*light,color.a) * cogl_color_in;
`;

export const RippleEffect = GObject.registerClass({GTypeName: 'VibewareRippleEffect'},
class RippleEffect extends Shell.GLSLEffect {
    vfunc_build_pipeline() {
        this.add_glsl_snippet(Cogl.SnippetHook.FRAGMENT, DECLARATIONS, CODE, true);
    }

    _init(width, height, center, values, monitor) {
        super._init();
        this._ageLocation = this.get_uniform_location('rippleAge');
        this._set('rippleSize', [width, height]);
        this._set('rippleCenter', center);
        this._set('rippleMonitor', monitor);
        this.configure(values);
        this.setAge(0);
        // Samplers default to texture unit 0, matching the OffscreenEffect input.
    }

    _set(name, values) {
        this.set_uniform_float(this.get_uniform_location(name), values.length, values);
    }

    configure(p) {
        this._set('rippleShape', [p.strength, p.speed, p.wavelength, p.rings]);
        this._set('rippleFade', [p.lifetime, p.damping, p.light / 100, p.radius]);
        this._set('rippleExtra', [p.aspect, p.invert ? 1 : 0]);
        this._set('rippleFilters', [
            p['chromatic-enabled'] ? p['chromatic-separation'] / 100 : 0,
            p['chromatic-blend'] / 100,
            p['crest-enabled'] ? p['crest-intensity'] / 100 : 0,
            p['ripples-enabled'] ? p['ripples-intensity'] / 100 : 0,
        ]);
        this._set('rippleLiquid', [p['liquid-enabled'] ? p['liquid-intensity'] / 100 : 0]);
    }

    setAge(age) {
        this.set_uniform_float(this._ageLocation, 1, [age]);
        this.queue_repaint();
    }
});
