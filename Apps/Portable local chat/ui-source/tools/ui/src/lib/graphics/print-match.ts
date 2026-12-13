// Match glyphs at the same ink bounds. Whole-word pixel distance alone
// penalises a one-pixel tracking error once for every subsequent letter.
type Shape = {
	pixels: Float32Array; aspect: number; height: number; density: number;
	contrast: number; terminals: number;
};
const size = 28;

function describe(
	width: number, height: number, left: number, right: number,
	value: (x: number, y: number) => number
): Shape | undefined {
	let top = height, bottom = 0, a = width, b = 0;
	for (let y = 0; y < height; y++) {
		for (let x = left; x < right; x++) {
			if (value(x, y) < 0.61) continue;
			a = Math.min(a, x);
			b = Math.max(b, x + 1);
			top = Math.min(top, y);
			bottom = Math.max(bottom, y + 1);
		}
	}
	if (b <= a || bottom <= top) return;
	const w = b - a, h = bottom - top;
	const pixels = new Float32Array(size * size);
	let density = 0;
	for (let y = 0; y < size * 2; y++) {
		for (let x = 0; x < size * 2; x++) {
			const ink = value(a + Math.floor((x + 0.5) * w / (size * 2)), top + Math.floor((y + 0.5) * h / (size * 2)));
			pixels[(y >> 1) * size + (x >> 1)] += ink / 4;
			density += ink / 4;
		}
	}
	// Thin crossbars against thick stems and flared terminals distinguish
	// similar-looking families even when the overall ink coverage matches.
	const rows = new Float32Array(size), cols = new Float32Array(size);
	for (let y = 0; y < size; y++) {
		for (let x = 0; x < size; x++) {
			rows[y] += pixels[y * size + x] / size;
			cols[x] += pixels[y * size + x] / size;
		}
	}
	const middle = (a: Float32Array) => a.slice(10, 18).sort()[4];
	const stems = middle(rows);
	const contrast = Math.log((middle(cols) + 0.04) / (stems + 0.04));
	const terminals = Math.max(...rows.slice(size - 4)) - stems;
	return { pixels, density: density / pixels.length, aspect: w / h, height: h, contrast, terminals };
}

// A real italic stem drifts sideways consistently across many scan lines.
// Ignore isolated horizontal damage, separate words and tracking entirely.
function slant(shapes: Shape[]) {
	const costs: number[] = [];
	for (let shift = -4; shift <= 4; shift++) {
		let error = 0;
		for (const { pixels } of shapes) {
			for (let y = 2; y < size - 9; y++) {
				for (let x = 2; x < size - 2; x++) {
					const j = x + shift;
					const next = j < 0 || j >= size ? 0 : pixels[(y + 7) * size + j];
					error += Math.abs(pixels[y * size + x] - next);
				}
			}
		}
		costs.push(error);
	}
	return Math.min(...costs.slice(0, 4)) < costs[4] * 0.94;
}

export function glyphMatcher(
	ctx: CanvasRenderingContext2D, text: string, w: number, h: number,
	contrast: Uint8Array, peak: number
) {
	const chars = Array.from(text.replace(/\s/gu, ''));
	if (chars.length < 2 || chars.length > 24 || h < 12 || peak < 16) return;
	// Cast shadows can cover almost half the ink-to-paper range on a
	// folded scan. Fit the dense part of the stroke before scoring width.
	const ink = (x: number, y: number) =>
		Math.max(0, Math.min(1, (contrast[y * w + x] / peak - 0.46) / 0.42));
	const bands: Shape[] = [];
	let start = -1;
	const minRows = Math.max(2, Math.floor(h * 0.055));
	for (let x = 0; x <= w; x++) {
		let count = 0;
		if (x < w) for (let y = 1; y < h - 1; y++) if (ink(x, y) > 0.68) count++;
		if (count >= minRows) {
			if (start < 0) start = x;
		} else if (start >= 0) {
			const shape = describe(w, h, start, x, ink);
			if (shape && shape.height >= h * 0.1) bands.push(shape);
			start = -1;
		}
	}
	// Joining scripts, ligatures and touching characters retain the word fit.
	if (bands.length !== chars.length) return;
	const maxHeight = Math.max(...bands.map(s => s.height));
	const italic = slant(bands);
	const cache = new Map<string, number>();
	const glyph = document.createElement('canvas');
	glyph.width = 160;
	glyph.height = 136;
	const pen = glyph.getContext('2d', { willReadFrequently: true })!;
	return (oblique: boolean) => {
		const key = ctx.font;
		if (cache.has(key)) return cache.get(key)!;
		pen.font = key;
		const rendered = new Map<string, Shape>();
		for (const char of new Set(chars)) {
			pen.clearRect(0, 0, glyph.width, glyph.height);
			pen.fillText(char, 24, 96);
			const data = pen.getImageData(0, 0, glyph.width, glyph.height).data;
			const shape = describe(glyph.width, glyph.height, 0, glyph.width,
				(x, y) => data[4 * (y * glyph.width + x) + 3] / 255);
			if (!shape) return 1;
			rendered.set(char, shape);
		}
		const tallest = Math.max(...Array.from(rendered.values(), s => s.height));
		let cost = 0;
		for (let n = 0; n < bands.length; n++) {
			const a = bands[n], b = rendered.get(chars[n])!;
			let distance = 0;
			for (let j = 0; j < a.pixels.length; j++) {
				const d = a.pixels[j] - b.pixels[j];
				distance += d * d;
			}
			cost += distance / a.pixels.length + 0.32 * Math.abs(a.density - b.density)
				+ 0.13 * Math.abs(Math.log(a.aspect / b.aspect))
				+ 0.13 * Math.min(1, Math.abs(a.contrast - b.contrast))
				+ 0.14 * Math.abs(a.terminals - b.terminals)
				+ 0.24 * Math.abs(a.height / maxHeight - b.height / tallest);
		}
		const score = cost / bands.length + (oblique && !italic ? 0.18 : 0);
		cache.set(key, score);
		return score;
	};
}
