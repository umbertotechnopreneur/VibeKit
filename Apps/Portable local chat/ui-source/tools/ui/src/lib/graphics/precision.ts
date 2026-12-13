import { glyphMatcher } from './print-match';

export type Rect = { x: number; y: number; width: number; height: number };
export type TextStyle = {
	family: string;
	size: number;
	bold: boolean;
	italic: boolean;
	weight?: number;
	letterSpacing?: number;
	alternatives?: TextStyle[];
	color: string;
	align: 'left' | 'center' | 'right';
};

const candidates = [
	'Arial',
	'Arial Narrow',
	'Arial Black',
	'Segoe UI',
	'Segoe UI Black',
	'Segoe UI Variable',
	'Calibri',
	'Calibri Light',
	'Aptos',
	'Aptos Display',
	'Cambria',
	'Cambria Math',
	'Constantia',
	'Garamond',
	'Palatino Linotype',
	'Book Antiqua',
	'Bookman Old Style',
	'Century',
	'Franklin Gothic Medium',
	'Century Gothic',
	'Tahoma',
	'Trebuchet MS',
	'Verdana',
	'Georgia',
	'Times New Roman',
	'Courier New',
	'Consolas',
	'Lucida Console',
	'Roboto',
	'Open Sans',
	'Inter',
	'Noto Sans',
	'Noto Serif',
	'Liberation Sans',
	'Liberation Serif',
	'Liberation Mono',
	'DejaVu Sans',
	'DejaVu Serif',
	'Impact'
];

// FontFaceSet.check can return true for a missing system font if fallback is available.
// Test multiple fallback stacks locally, without requesting a list of installed fonts.
function availableFamilies() {
	if (typeof document === 'undefined') return candidates;
	const ctx = document.createElement('canvas').getContext('2d');
	if (!ctx) return candidates;
	const probe = 'QWilmf0 12,450.99 %';
	const available = candidates.filter((family) => {
		const face = '64px "' + family + '"';
		if (document.fonts && !document.fonts.check(face, probe)) return false;
		ctx.font = face + ', serif';
		const serif = ctx.measureText(probe).width;
		ctx.font = face + ', monospace';
		return ctx.measureText(probe).width === serif;
	});
	return available.length ? available : ['sans-serif'];
}

export const fontFamilies = availableFamilies();

type Edit = {
	kind: 'text' | 'erase' | 'logo';
	text: string;
	style: TextStyle;
	logo?: HTMLCanvasElement;
	background?: string;
	cleaned?: HTMLCanvasElement;
};

function surface(width: number, height: number, read = false) {
	const canvas = document.createElement('canvas');
	canvas.width = width;
	canvas.height = height;
	const ctx = canvas.getContext('2d', { willReadFrequently: read });
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	return ctx;
}

function bounds(source: HTMLCanvasElement | ImageBitmap, box: Rect): Rect {
	const x = Math.max(0, Math.floor(box.x));
	const y = Math.max(0, Math.floor(box.y));
	const width = Math.min(source.width, Math.ceil(box.x + box.width)) - x;
	const height = Math.min(source.height, Math.ceil(box.y + box.height)) - y;
	if (!(width > 0 && height > 0)) throw new Error('The selection is outside the image.');
	return { x, y, width, height };
}

function median(values: number[]) {
	values.sort((a, b) => a - b);
	return values[Math.floor(values.length / 2)];
}

// Keep analysis local and bounded even on a full-resolution print document.
function sample(source: HTMLCanvasElement | ImageBitmap, box: Rect, dx: number, dy: number) {
	const area = bounds(source, {
		x: box.x - dx,
		y: box.y - dy,
		width: box.width + 2 * dx,
		height: box.height + 2 * dy
	});
	const scale = Math.min(1, 1800 / Math.max(area.width, area.height));
	const w = Math.ceil(area.width * scale);
	const h = Math.ceil(area.height * scale);
	const ctx = surface(w, h, true);
	ctx.imageSmoothingQuality = 'high';
	ctx.drawImage(source, area.x, area.y, area.width, area.height, 0, 0, w, h);
	const pixels = ctx.getImageData(0, 0, w, h).data;
	const edge: number[] = [];
	for (let x = 0; x < w; x++) edge.push(x, (h - 1) * w + x);
	for (let y = 1; y < h - 1; y++) edge.push(y * w, y * w + w - 1);
	const color = (indices: number[]) =>
		[0, 1, 2, 3].map((c) => median(indices.map((i) => pixels[4 * i + c])));
	const bg = color(edge);
	const sx = area.width / w;
	const sy = area.height / h;
	return { area, w, h, sx, sy, pixels, edge, color, bg };
}

export function sampleBackground(source: HTMLCanvasElement | ImageBitmap, box: Rect) {
	return sample(source, box, 1, 1).bg;
}

function ink(frame: ReturnType<typeof sample>) {
	const { w, h, pixels, edge, bg } = frame;
	const contrast = new Uint8Array(w * h);
	const histogram = new Uint32Array(256);
	for (let i = 0; i < contrast.length; i++) {
		const p = i * 4;
		const delta = Math.max(
			Math.abs(pixels[p] - bg[0]),
			Math.abs(pixels[p + 1] - bg[1]),
			Math.abs(pixels[p + 2] - bg[2]),
			Math.abs(pixels[p + 3] - bg[3])
		);
		contrast[i] = delta;
		histogram[delta]++;
	}
	// Ignore isolated compression artifacts and retain partially covered edge pixels.
	let peak = 255;
	let count = 0;
	while (peak > 0 && (count += histogram[peak]) < contrast.length * 0.01) peak--;
	const noise = median(edge.map((i) => contrast[i]));
	const threshold = Math.max(10, noise * 1.6, peak * 0.15);
	return { contrast, peak, threshold };
}

/** Refine a proposed single line only. A user-adjusted rectangle remains authoritative. */
export function refineRegion(source: HTMLCanvasElement, approximate: Rect, printed = false): Rect {
	const box = bounds(source, approximate);
	const frame = sample(source, box, box.height * 1.4, box.height * 0.4);
	// The expanded search window may reach a dark banner or another row.
	// Only the immediate neighbourhood of the OCR line supplies paper colour.
	if (printed) frame.bg = sampleBackground(source, box);
	const { area, w, h, sx, sy } = frame;
	const { contrast, peak, threshold: floor } = ink(frame);
	// Long fold shadows must not join every word on a printed line.
	const threshold = printed ? Math.max(10, peak * 0.66) : floor;
	if (peak <= threshold) return box;
	const left = Math.floor((box.x - area.x) / sx);
	const right = Math.ceil((box.x + box.width - area.x) / sx);
	const top = (box.y - area.y) / sy;
	const bottom = top + box.height / sy;

	// Pick the band of ink overlapping most of the proposed line, then follow strokes
	// past either cut edge. Stop before the whitespace separating neighboring words.
	const rows = new Uint32Array(h);
	for (let y = 0; y < h; y++) {
		for (let x = left; x < right; x++) {
			if (contrast[y * w + x] >= threshold) rows[y]++;
		}
	}
	let y0 = 0;
	let y1 = 0;
	let best = 0;
	let start = 0;
	let end = -h;
	for (let y = 0; y < h; y++) {
		if (rows[y] < (right - left) * 0.008) continue;
		if (y - end > 1 + (bottom - top) * 0.1) start = y;
		end = y;
		const overlap = Math.min(bottom, y + 1) - Math.max(top, start);
		if (overlap >= best && overlap > 0) {
			best = overlap;
			y0 = start;
			y1 = y + 1;
		}
	}
	if (best < (bottom - top) * 0.2 || y1 - y0 > (bottom - top) * 1.6) return box;
	const columns = new Uint32Array(w);
	for (let y = y0; y < y1; y++) {
		for (let x = 0; x < w; x++) {
			if (contrast[y * w + x] >= threshold) columns[x]++;
		}
	}
	let x0 = left;
	let x1 = right;
	if (printed) {
		// Do not extend the text box along one or two dark rows of a shadow.
		const support = Math.min(4, Math.floor((y1 - y0) * 0.075));
		for (let x = 0; x < w; x++) if (columns[x] < support) columns[x] = 0;
	}
	while (x0 < x1 && !columns[x0]) x0++;
	while (x1 > x0 && !columns[x1 - 1]) x1--;
	if (x1 <= x0) return box;
	while (x0 > 0 && columns[x0 - 1]) x0--;
	while (x1 < w && columns[x1]) x1++;

	// A proposed boundary can fall between the last two letters of a word.
	// Bridge one letter-sized gap per side, bounded by the spacing within the line.
	const lineHeight = y1 - y0;
	const gaps: number[] = [];
	for (let x = x0; x < x1; x++) {
		if (columns[x]) continue;
		const first = x;
		while (x < x1 && !columns[x]) x++;
		gaps.push(x - first);
	}
	const gapLimit = Math.max(1, Math.round(lineHeight * 0.2));
	const maxGap = gaps.length >= 3 ? Math.min(gapLimit, median(gaps) + 1) : gapLimit;
	function includeEndGlyph(edge: number, step: -1 | 1) {
		const first = step === -1 ? edge - 1 : edge;
		let x = first;
		while (x >= 0 && x < w && !columns[x] && Math.abs(x - first) < maxGap) x += step;
		if (x < 0 || x >= w || !columns[x]) return edge;
		const start = x;
		let topInk = y1;
		let bottomInk = y0;
		while (x >= 0 && x < w && columns[x]) {
			if (Math.abs(x - start) >= lineHeight * 1.3) return edge;
			for (let y = y0; y < y1; y++) {
				if (contrast[y * w + x] < threshold) continue;
				topInk = Math.min(topInk, y);
				bottomInk = Math.max(bottomInk, y + 1);
			}
			x += step;
		}
		// Exclude dots, rule fragments and a letter still joined to another word.
		if (bottomInk - topInk < lineHeight * 0.4) return edge;
		for (let gap = 1; gap <= maxGap; gap++) {
			if (columns[x + gap * step]) return edge;
		}
		return step === -1 ? x + 1 : x;
	}
	x0 = includeEndGlyph(x0, -1);
	x1 = includeEndGlyph(x1, 1);
	const pad = Math.max(1, Math.round((y1 - y0) * sy * 0.035));
	return bounds(source, {
		x: area.x + x0 * sx - pad,
		y: area.y + y0 * sy - pad,
		width: (x1 - x0) * sx + 2 * pad,
		height: (y1 - y0) * sy + 2 * pad
	});
}

function setFont(ctx: CanvasRenderingContext2D, style: TextStyle) {
	const weight =
		style.weight && style.weight >= 100 && style.weight <= 900 && style.weight >= 600 === style.bold
			? style.weight
			: style.bold
				? 700
				: 400;
	ctx.font = `${style.italic ? 'italic' : 'normal'} ${weight} ${style.size}px "${style.family}", sans-serif`;
	if ('letterSpacing' in ctx) ctx.letterSpacing = (style.letterSpacing || 0) + 'px';
}

function measure(ctx: CanvasRenderingContext2D, text: string) {
	const m = ctx.measureText(text);
	return {
		left: m.actualBoundingBoxLeft,
		top: m.actualBoundingBoxAscent,
		width: Math.max(1, m.actualBoundingBoxLeft + m.actualBoundingBoxRight),
		height: Math.max(1, m.actualBoundingBoxAscent + m.actualBoundingBoxDescent)
	};
}

export function inferStyle(source: HTMLCanvasElement, region: Rect, oldText: string, printed = false): TextStyle {
	const box = bounds(source, region);
	const frame = sample(source, box, 1, 1);
	const { w, h, sx, sy, area, bg, color } = frame;
	const { contrast, peak, threshold: floor } = ink(frame);
	const threshold = printed ? Math.max(floor, peak * 0.66) : floor;
	const style: TextStyle = {
		family: fontFamilies[0],
		size: box.height,
		bold: false,
		italic: false,
		color: bg[0] + bg[1] + bg[2] < 384 ? '#ffffff' : '#000000',
		align: 'center'
	};
	if (peak <= threshold) return style;
	const core: number[] = [];
	let left = w;
	let right = 0;
	let top = h;
	let bottom = 0;
	for (let y = 0; y < h; y++) {
		const py = area.y + (y + 0.5) * sy;
		if (py < box.y || py >= box.y + box.height) continue;
		for (let x = 0; x < w; x++) {
			const px = area.x + (x + 0.5) * sx;
			const i = y * w + x;
			if (px < box.x || px >= box.x + box.width || contrast[i] < threshold) continue;
			left = Math.min(left, x);
			right = Math.max(right, x + 1);
			top = Math.min(top, y);
			bottom = Math.max(bottom, y + 1);
			if (contrast[i] >= peak * 0.85 && core.length < 4096) core.push(i);
		}
	}
	if (right <= left || bottom <= top) return style;
	if (core.length) {
		style.color =
			'#' +
			color(core)
				.slice(0, 3)
				.map((c) => c.toString(16).padStart(2, '0'))
				.join('');
	}
	const offset = (left + right - w) * sx;
	if (Math.abs(offset) > box.width * 0.1) style.align = offset < 0 ? 'left' : 'right';
	const width = (right - left) * sx;
	const height = (bottom - top) * sy;
	if (!oldText.trim()) {
		style.size = Math.max(1, Math.round(height / 0.76));
		return style;
	}

	// Compare the ink in a tight crop. Area sampling retains hairlines on large scans.
	const mw = Math.min(384, Math.max(32, Math.round((width / height) * 36)));
	const mh = 36;
	const ctx = surface(mw, mh, true);
	const compare = printed ? glyphMatcher(ctx, oldText, w, h, contrast, peak) : undefined;
	const target = new Float32Array(mw * mh);
	ctx.imageSmoothingQuality = 'high';
	ctx.drawImage(source, area.x + left * sx, area.y + top * sy, width, height, 0, 0, mw, mh);
	const samplePixels = ctx.getImageData(0, 0, mw, mh).data;
	for (let i = 0; i < target.length; i++) {
		const p = i * 4;
		const delta = Math.max(
			Math.abs(samplePixels[p] - bg[0]),
			Math.abs(samplePixels[p + 1] - bg[1]),
			Math.abs(samplePixels[p + 2] - bg[2]),
			Math.abs(samplePixels[p + 3] - bg[3])
		);
		target[i] = printed ? Math.min(1, Math.max(0, (delta / peak - 0.18) / 0.74)) : Math.min(1, delta / peak);
	}

	const gaps = Array.from(oldText).length - 1;
	const canSpace = gaps > 0 && 'letterSpacing' in ctx;
	function score(family: string, italic: boolean, weight: number, spacing = 0) {
		ctx.clearRect(0, 0, mw, mh);
		const bold = weight >= 600;
		setFont(ctx, { ...style, family, bold, italic, weight, size: 80, letterSpacing: spacing });
		const m = measure(ctx, oldText);
		ctx.setTransform(mw / m.width, 0, 0, mh / m.height, 0, 0);
		ctx.fillText(oldText, m.left, m.top);
		ctx.resetTransform();
		const pixels = ctx.getImageData(0, 0, mw, mh).data;
		let error = 0;
		let density = 0;
		for (let i = 0; i < target.length; i++) {
			const diff = target[i] - pixels[4 * i + 3] / 255;
			error += diff * diff;
			density += diff;
		}
		const aspect = (m.width * height) / (m.height * width);
		const wordCost =
			(error + 0.25 * Math.abs(density)) / target.length +
			0.12 * Math.abs(Math.log(aspect)) +
			0.001 * Math.abs(spacing);
		const cost = compare ? 0.93 * compare(italic) + 0.07 * wordCost
			: wordCost + (printed && italic ? 0.045 : 0);
		const scale = height / m.height;
		const size = Math.max(1, Math.round(80 * scale));
		const letterSpacing = Math.round(spacing * scale * 10) / 10;
		const estimate = canSpace ? Math.min(12, Math.max(-4.8, (width / scale - m.width) / gaps)) : 0;
		return { cost, estimate, match: { family, bold, italic, size, weight, letterSpacing } };
	}

	// Limit the finer weight and tracking search to the strongest shape matches.
	const shortlist = fontFamilies
		.flatMap((family) =>
			[false, true].flatMap((italic) => [400, 700].map((weight) => score(family, italic, weight)))
		)
		.sort((a, b) => a.cost - b.cost);
	let best = shortlist[0];
	const fits = [...shortlist];
	for (const candidate of shortlist.slice(0, 6)) {
		const { family, italic, weight, bold } = candidate.match;
		for (const variant of bold ? [700, 600, 800] : [400, 300, 500]) {
			const plain = variant === weight ? candidate : score(family, italic, variant);
			fits.push(plain);
			if (plain.cost < best.cost) best = plain;
			if (Math.abs(plain.estimate) < 0.3) continue;
			const spaced = score(family, italic, variant, plain.estimate);
			fits.push(spaced);
			if (spaced.cost < best.cost) best = spaced;
		}
	}
	if (!printed) return { ...style, ...best.match };
	const seen = new Set([best.match.family]);
	const alternatives: TextStyle[] = [];
	for (const fit of fits.sort((a, b) => a.cost - b.cost)) {
		if (fit.match.italic !== best.match.italic || seen.has(fit.match.family)) continue;
		seen.add(fit.match.family);
		alternatives.push({ ...style, ...fit.match });
		if (alternatives.length === 4) break;
	}
	return { ...style, ...best.match, alternatives };
}

/** Keep the other words untouched when the match is a separate word on an OCR line. */
export function preparePrintedText(
	source: HTMLCanvasElement, box: Rect, original: string,
	{ offset, before, after }: { offset: number; before: string; after: string }
) {
	const line = refineRegion(source, box, true);
	const style = inferStyle(source, line, original, true);
	const prefix = original.slice(0, offset);
	const suffix = original.slice(offset + before.length);
	if ((prefix || suffix) && (!prefix || /\s$/.test(prefix)) && (!suffix || /^\s/.test(suffix))) {
		const ctx = surface(1, 1);
		setFont(ctx, style);
		const ratio = line.width / Math.max(1, ctx.measureText(original).width);
		const left = line.x + ctx.measureText(prefix).width * ratio;
		const width = ctx.measureText(before).width * ratio;
		// Start inside the proposed word. Follow the actual strokes out to whitespace.
		const inset = Math.min(width * 0.08, line.height * 0.14);
		const word = refineRegion(source, { ...line, x: left + inset, width: width - 2 * inset }, true);
		const tolerance = line.height * 0.25;
		if (Math.abs(word.x - left) <= tolerance && Math.abs(word.x + word.width - left - width) <= tolerance)
			return { box: word, text: after, original: before, style: inferStyle(source, word, before, true) };
	}
	return { box: line, text: prefix + after + suffix, original, style };
}

// Keep the old baseline. New descenders may use empty space below the old ink.
export function printedGlyphs(
	{ box, text, original, style }: ReturnType<typeof preparePrintedText>, area: Rect, stroke = 0
) {
	const ctx = surface(area.width, area.height, true);
	try {
		setFont(ctx, style);
		const old = measure(ctx, original);
		const next = measure(ctx, text);
		const pad = Math.min(box.width / 6, box.height / 6, Math.max(1, Math.round(box.height * 0.035)));
		const scale = Math.min(1, (box.height - pad * 2) / old.height);
		const sy = Math.min(scale, (area.height - pad * 2) / next.height);
		// Keep the measured width of the source face, including condensed
		// or extended print. Use empty space before compressing a longer word.
		const sx = Math.min((box.width - pad * 2) / old.width, (area.width - pad * 2) / next.width);
		const baseline = box.y - area.y + (box.height - old.height * scale) / 2 + old.top * scale;
		const top = Math.min(area.height - pad - next.height * sy, Math.max(pad, baseline - next.top * sy));
		ctx.translate(box.x - area.x + pad, top);
		ctx.scale(sx, sy);
		ctx.fillText(text, next.left, next.top);
		if (stroke) {
			ctx.lineJoin = 'round';
			ctx.lineWidth = Math.abs(stroke) * style.size;
			if (stroke < 0) ctx.globalCompositeOperation = 'destination-out';
			ctx.strokeText(text, next.left, next.top);
		}
		return ctx.getImageData(0, 0, area.width, area.height).data;
	} finally {
		ctx.canvas.width = ctx.canvas.height = 0;
	}
}

/** Reuse the working copy for a batch, sampling every edit from the unchanged source. */
export function paintEdit(source: HTMLCanvasElement, region: Rect, edit: Edit, destination?: HTMLCanvasElement): HTMLCanvasElement {
	const box = bounds(source, region);
	const { x, y, width, height } = box;
	const { cleaned, background, logo, text, style } = edit;
	const ctx = destination ? destination.getContext('2d') : surface(source.width, source.height);
	if (!ctx || source === destination) throw new Error('A separate drawing surface is required.');
	if (!destination) ctx.drawImage(source, 0, 0);
	ctx.save();
	ctx.beginPath();
	ctx.rect(x, y, width, height);
	ctx.clip();
	if (background !== 'original') ctx.clearRect(x, y, width, height);
	if (cleaned) {
		if (cleaned.width !== source.width || cleaned.height !== source.height) {
			throw new Error('The cleaned image must match the original dimensions.');
		}
		ctx.drawImage(cleaned, x, y, width, height, x, y, width, height);
	} else if (background !== 'original') {
		if (background) ctx.fillStyle = background;
		else {
			const [r, g, b, a] = sampleBackground(source, box);
			ctx.fillStyle = `rgba(${r},${g},${b},${a / 255})`;
		}
		ctx.fillRect(x, y, width, height);
	}
	if (edit.kind === 'logo') {
		if (!logo?.width || !logo.height) throw new Error('Select a replacement logo.');
		const scale = Math.min(width / logo.width, height / logo.height);
		const w = logo.width * scale;
		const h = logo.height * scale;
		ctx.imageSmoothingQuality = 'high';
		ctx.drawImage(logo, x + (width - w) / 2, y + (height - h) / 2, w, h);
	} else if (edit.kind === 'text' && text.trim()) {
		setFont(ctx, style);
		ctx.fillStyle = style.color;
		const m = measure(ctx, text);
		const pad = Math.min(width / 6, height / 6, Math.max(1, Math.round(height * 0.035)));
		const scale = Math.min(1, (height - 2 * pad) / m.height, (width - 2 * pad) / m.width);
		const align = style.align === 'left' ? 0 : style.align === 'right' ? 1 : 0.5;
		const dx = pad + (width - 2 * pad - m.width * scale) * align;
		ctx.translate(x + dx, y + (height - m.height * scale) / 2);
		ctx.scale(scale, scale);
		ctx.fillText(text, m.left, m.top);
	}
	ctx.restore();
	return ctx.canvas;
}
