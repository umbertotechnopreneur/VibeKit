import { traceFolds } from './paper-folds';
import { repair, type RepairSession } from './engines';
import { printedGlyphs, sampleBackground, type preparePrintedText, type Rect, type TextStyle } from './precision';

type Layout = ReturnType<typeof preparePrintedText>;
type Pixels = Uint8ClampedArray;
const unit = (x: number) => Math.max(0, Math.min(1, x));
const luminance = (data: ArrayLike<number>, p = 0) =>
	0.2126 * data[p] + 0.7152 * data[p + 1] + 0.0722 * data[p + 2];

function context(width: number, height: number) {
	const canvas = document.createElement('canvas');
	canvas.width = width;
	canvas.height = height;
	const ctx = canvas.getContext('2d', { willReadFrequently: true });
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	return ctx;
}

// Project each pixel onto the paper-to-ink colour vector. A fold shadow alone
// rarely reaches the ink core. Admit weak edges only beside a strong stroke.
function separate(data: Pixels, w: number, h: number, box: Rect, bg: number[], ink: number[]) {
	const v = ink.map((c, i) => c - bg[i]);
	const length = Math.max(1, v.reduce((sum, c) => sum + c * c, 0));
	const density = new Float32Array(w * h);
	const mask = new Uint8Array(w * h);
	const cracks = new Float32Array(w * h);
	for (let i = 0; i < density.length; i++) {
		let dot = 0;
		for (let c = 0; c < 4; c++) dot += (data[i * 4 + c] - bg[c]) * v[c];
		density[i] = unit(dot / length);
	}
	const radius = Math.max(1, Math.min(3, Math.round(box.height * 0.04)));
	const axes = [1, w, w + 1, w - 1];
	let count = 0;
	for (let y = box.y; y < box.y + box.height; y++) {
		for (let x = box.x; x < box.x + box.width; x++) {
			const i = y * w + x;
			const d = density[i];
			if (d > 0.64 || (d > 0.08 && axes.some(s => density[i - s] > 0.64 || density[i + s] > 0.64))) {
				mask[i] = 1;
				count++;
			}
			// Preserve the loss of toner in fine fractures even when the repair
			// network smooths the paper it infers behind the printed strokes.
			if (d > 0.9 || x < radius || y < radius || x >= w - radius || y >= h - radius) continue;
			for (const step of axes) {
				for (let r = 1; r <= radius; r++) {
					const sides = Math.min(density[i - r * step], density[i + r * step]);
					if (sides > 0.73) cracks[i] = Math.max(cracks[i], unit((sides - d - 0.1) * 1.15));
				}
			}
		}
	}
	return { mask, cracks, density, count };
}

// Give LaMa a slightly wider stencil for antialiasing and downsampling.
// Only the original stroke mask ever contributes repaired pixels to the page.
async function reconstruct(
	data: ImageData, box: Rect, mask: Uint8Array, session: RepairSession, signal: AbortSignal
) {
	const { width: w, height: h } = data;
	const patch = context(w, h);
	const stencil = context(w, h);
	let result: HTMLCanvasElement | undefined;
	try {
		patch.putImageData(data, 0, 0);
		const shape = stencil.createImageData(w, h);
		const pad = Math.max(1, Math.ceil(Math.max(w, h) / 512));
		for (let y = box.y; y < box.y + box.height; y++) {
			for (let x = box.x; x < box.x + box.width; x++) {
				if (!mask[y * w + x]) continue;
				for (let row = Math.max(0, y - pad); row <= Math.min(h - 1, y + pad); row++) {
					shape.data.fill(255, 4 * (row * w + Math.max(0, x - pad)), 4 * (row * w + Math.min(w, x + pad + 1)));
				}
			}
		}
		stencil.putImageData(shape, 0, 0);
		result = await repair(patch.canvas, box, signal, stencil.canvas, session);
		signal.throwIfAborted();
		const pixels = result.getContext('2d')!.getImageData(0, 0, w, h).data;
		for (let i = 0; i < mask.length; i++) {
			if (!mask[i]) continue;
			for (let c = 0; c < 3; c++) data.data[i * 4 + c] = pixels[i * 4 + c];
		}
	} finally {
		for (const canvas of [patch.canvas, stencil.canvas, result]) {
			if (canvas) canvas.width = canvas.height = 0;
		}
	}
}

// Offline fallback. Interpolate between the nearest visible paper samples
// across the narrower span of a stroke. Do not fill a rectangular background.
function interpolate(data: ImageData, mask: Uint8Array, bg: number[]) {
	const { width: w, height: h } = data;
	const span = new Uint16Array(mask.length);
	span.fill(65535);
	for (let i = 0; i < mask.length; i++) {
		if (mask[i]) data.data.set(bg, 4 * i);
	}
	function pass(rows: number, length: number, stride: number, advance: number) {
		for (let row = 0; row < rows; row++) {
			const start = row * advance;
			for (let j = 0; j < length; j++) {
				if (!mask[start + stride * j]) continue;
				const left = j - 1;
				while (j < length && mask[start + stride * j]) j++;
				if (left < 0 || j === length) continue;
				const a = 4 * (start + left * stride);
				const b = 4 * (start + j * stride);
				for (let k = left + 1; k < j; k++) {
					const i = start + k * stride;
					if (j - left >= span[i]) continue;
					span[i] = j - left;
					const t = (k - left) / (j - left);
					for (let c = 0; c < 4; c++)
						data.data[4 * i + c] = data.data[a + c] * (1 - t) + data.data[b + c] * t;
				}
			}
		}
	}
	pass(h, w, 1, w);
	pass(w, h, w, 1);
}

// Separable running mean in source pixels. The two scales separate local
// illumination from fibres and the bright ridge next to a fold shadow.
function smooth(values: Float32Array, w: number, h: number, radius: number) {
	const temp = new Float32Array(values.length);
	const out = new Float32Array(values.length);
	function pass(src: Float32Array, dst: Float32Array, rows: number, n: number, step: number, advance: number) {
		for (let row = 0; row < rows; row++) {
			const start = row * advance;
			let sum = 0;
			for (let x = -radius; x < n; x++) {
				if (x + radius < n) sum += src[start + (x + radius) * step];
				if (x > radius) sum -= src[start + (x - radius - 1) * step];
				if (x >= 0) dst[start + x * step] = sum / (Math.min(n - 1, x + radius) - Math.max(0, x - radius) + 1);
			}
		}
	}
	pass(values, temp, h, w, 1, w);
	pass(temp, out, w, h, w, 1);
	return out;
}

function coverage(glyphs: Pixels, w: number, h: number, x: number, y: number) {
	if (x < 0 || y < 0 || x > w - 1 || y > h - 1) return 0;
	const u = Math.floor(x), v = Math.floor(y);
	const dx = x - u, dy = y - v;
	const row = (j: number) => (1 - dx) * glyphs[(j * w + u) * 4 + 3] +
		dx * glyphs[(j * w + Math.min(w - 1, u + 1)) * 4 + 3];
	return ((1 - dy) * row(v) + dy * row(Math.min(h - 1, v + 1))) / 255;
}

export async function prepareSurface(
	source: HTMLCanvasElement, destination: HTMLCanvasElement, layout: Layout,
	session: RepairSession | undefined, signal: AbortSignal, it: boolean
) {
	const { box, style } = layout;
	const pad = Math.min(192, Math.max(12, Math.ceil(Math.max(box.height * 0.6, box.width * 0.18))));
	const x = Math.max(0, box.x - pad), y = Math.max(0, box.y - pad);
	const w = Math.min(source.width, box.x + box.width + pad) - x;
	const h = Math.min(source.height, box.y + box.height + pad) - y;
	if (w * h > 4_000_000) throw new Error(it
		? 'La zona di testo è troppo grande. Invia una pagina più piccola.'
		: 'The text region is too large. Please send a smaller page.');
	const local = { ...box, x: box.x - x, y: box.y - y };
	const paper = source.getContext('2d')!.getImageData(x, y, w, h);
	const bg = sampleBackground(source, box);
	const ink = [1, 3, 5].map(i => parseInt(style.color.slice(i, i + 2), 16)).concat(255);
	const { mask, cracks, density, count } = separate(paper.data, w, h, local, bg, ink);
	if (!count) throw new Error(it
		? 'Non riesco a separare la scritta dalla carta. Invia una scansione più nitida.'
		: 'I could not separate the print from the paper. Please send a clearer scan.');
	const base = Math.max(35, luminance(bg));
	const { wear, light } = traceFolds(paper, local, cracks, base);
	let neural = false;
	if (session && bg[3] === 255) {
		try {
			await reconstruct(paper, local, mask, session, signal);
			neural = true;
		} catch {
			signal.throwIfAborted();
		}
	}
	if (!neural) interpolate(paper, mask, bg);
	signal.throwIfAborted();

	// Extend only into clear rows, so a descender cannot overwrite a table
	// rule or a neighbouring line. Coordinates stay in the original page.
	const free = (start: number, step: number) => {
		let n = 0;
		while (n < Math.round(box.height * 0.3)) {
			const row = start + n * step;
			if (row < 0 || row >= h) break;
			const offset = row * w + local.x;
			if (density.subarray(offset, offset + box.width).some(d => d > 0.5)) break;
			n++;
		}
		return n;
	};
	const above = free(local.y - 1, -1), below = free(local.y + box.height, 1);
	// Longer words retain the source proportions if there is room in the
	// same field. Leave a gutter before a rule, adjacent value or page edge.
	const right = local.x + box.width;
	let blank = 0;
	const maxSpace = Math.min(w - right, Math.ceil(box.height * 0.9));
	while (blank < maxSpace) {
		let blocked = false;
		for (let row = local.y - above; row < local.y + box.height + below; row++) {
			if (density[row * w + right + blank] > 0.54) { blocked = true; break; }
		}
		if (blocked) break;
		blank++;
	}
	const extra = Math.max(0, blank - Math.ceil(box.height * 0.2));
	const area = { ...box, y: box.y - above, width: box.width + extra, height: box.height + above + below };
	const lum = new Float32Array(w * h);
	for (let i = 0; i < lum.length; i++) lum[i] = luminance(paper.data, 4 * i);
	const radius = Math.min(6, Math.max(2, Math.round(box.height * 0.055)));
	const fine = smooth(lum, w, h, Math.max(1, Math.floor(radius / 2)));
	const wide = smooth(lum, w, h, radius * 3);
	const strength = Math.min(3, box.height * 0.038);
	const target = destination.getContext('2d')!;
	const original = target.getImageData(area.x, area.y, area.width, area.height);
	const slope = (delta: number) => Math.sign(delta) * unit((Math.abs(delta) - 7) / 44);

	// Each trial starts from the same unmodified paper and glyph geometry.
	// No output from a rejected trial can leak into the next attempt.
	function render(face: TextStyle, fold: number, stroke: number, calibration = false) {
		signal.throwIfAborted();
		const glyphs = printedGlyphs({ ...layout, style: face, text: calibration ? layout.original : layout.text }, area, stroke);
		const result = new ImageData(original.data.slice(), area.width, area.height);
		for (let v = 0; v < area.height; v++) {
			for (let u = 0; u < area.width; u++) {
				const px = local.x + u, py = local.y - above + v;
				const i = py * w + px;
				const dx = Math.min(radius, px, w - 1 - px), dy = Math.min(radius, py, h - 1 - py) * w;
				const gx = fine[i + dx] - fine[i - dx], gy = fine[i + dy] - fine[i - dy];
				const a = coverage(glyphs, area.width, area.height, u - slope(gx) * strength, v - slope(gy) * strength);
				if (!mask[i] && !a) continue;
				const grain = lum[i] - fine[i];
				// A bright line can peak exactly between two equally dark sides.
				// Measure the darker shoulder as well as the signed displacement.
				const shoulder = fine[i] - Math.min(fine[i - dx], fine[i + dx], fine[i - dy], fine[i + dy]);
				const relief = unit((Math.max(shoulder, Math.hypot(gx, gy)) - 6) / 22);
				const ridge = unit((lum[i] - wide[i] - 8) / 30) * relief;
				// Plain white gaps between old letters must not cut holes in new ones.
				const fracture = cracks[i] * Math.max(relief, unit((density[i] - 0.08) / 0.22));
				const loss = unit(Math.max(fracture, ridge * 0.48, wear[i]) * fold);
				const opacity = a * (1 - loss);
				const shade = Math.min(1.45, Math.max(0.45, fine[i] / base));
				const p = (v * area.width + u) * 4;
				const alpha = paper.data[i * 4 + 3] / 255 * (1 - opacity);
				for (let c = 0; c < 3; c++) {
					const toner = ink[c] * shade + grain * 0.58 + Math.max(0, light[i]) * 0.25;
					const fibre = paper.data[i * 4 + c] + (mask[i] ? (fracture * 13 * relief + light[i]) * fold : 0);
					result.data[p + c] = (fibre * alpha + toner * opacity) / (alpha + opacity || 1);
				}
				result.data[p + 3] = 255 * (alpha + opacity);
			}
		}
		target.putImageData(result, area.x, area.y);
		return result;
	}
	return { area, neural, render, restore: (pixels: ImageData) => target.putImageData(pixels, area.x, area.y) };
}
