import { measureHandVariation, variationField, type SampleBand } from './hand-variation';
import { glyph, type Point } from './pen-paths';
import type { Rect } from './precision';

const clamp = (n: number, low: number, high: number) => Math.max(low, Math.min(high, n));
const median = (a: number[]) => a.sort((x, y) => x - y)[Math.floor(a.length / 2)];
type Band = SampleBand & { rule: number };

// Locate the printed ruling independently of the handwriting. A long
// horizontal intensity dip is a ruling. Short dark strokes belong to ink.
export function readNotebook(source: HTMLCanvasElement, it: boolean) {
	const scale = Math.min(1, 1500 / source.width, 2200 / source.height);
	const tile = document.createElement('canvas');
	const w = (tile.width = Math.round(source.width * scale));
	const h = (tile.height = Math.round(source.height * scale));
	const ctx = tile.getContext('2d', { willReadFrequently: true })!;
	ctx.drawImage(source, 0, 0, w, h);
	const pixels = ctx.getImageData(0, 0, w, h).data;
	tile.width = tile.height = 0;
	const ink = new Uint8Array(w * h),
		density = new Uint32Array(h);
	const scores = new Float32Array(h);
	const edge = Math.max(4, Math.round(w * 0.055));
	const r = Math.max(3, Math.round(w * 0.005));
	for (let y = r; y < h - r; y++) {
		for (let x = edge; x < w - edge; x++) {
			const i = y * w + x,
				p = i * 4;
			const g = pixels[p + 1];
			const contrast = (pixels[p - 4 * r * w + 1] + pixels[p + 4 * r * w + 1]) / 2 - g;
			if (g > 110 && contrast > 13) scores[y]++;
			if (pixels[p + 3] > 180 && pixels[p] + 2 * g + pixels[p + 2] < 540) {
				ink[i] = 1;
				density[y]++;
			}
		}
	}
	const fail = () =>
		new Error(
			it
				? 'Serve una pagina a righe ben visibile con spazio libero sotto il testo.'
				: 'Use a clear scan of lined paper with room below the writing.'
		);
	const rules: number[] = [];
	for (let y = r; y < h - r; y++) {
		if (scores[y] < w * 0.18) continue;
		const prev = rules.at(-1);
		if (prev !== undefined && y - prev < r * 2.5) {
			if (scores[y] > scores[prev]) rules[rules.length - 1] = y;
		} else rules.push(y);
	}
	if (rules.length < 4) throw fail();
	const pitch = median(rules.slice(1).map((y, i) => y - rules[i]));
	if (pitch < 13 || pitch > h / 3) throw fail();
	const bands: Band[] = [],
		colors: number[][] = [],
		widths: number[] = [];
	const energy = new Float64Array(31);
	const span = Math.max(3, Math.round(pitch * 0.146));
	for (const rule of rules) {
		const top = Math.max(0, rule - Math.round(pitch * 0.71));
		const end = Math.min(h - 1, rule + Math.round(pitch * 0.06));
		let peak = 0,
			total = 0,
			left = w,
			right = 0;
		for (let y = top; y <= end; y++) {
			peak = Math.max(peak, density[y]);
			total += density[y];
		}
		if (peak < w * 0.023 || total < w * pitch * 0.006) continue;
		let baseline = end;
		while (baseline > top && density[baseline] < peak * 0.32) baseline--;
		let roof = baseline;
		for (let y = baseline; y >= Math.max(top, baseline - Math.round(0.45 * pitch)); y--)
			if (density[y] > peak * 0.33) roof = y;
		for (let y = top; y <= end; y++) {
			let run = 0;
			for (let x = edge; x < w - edge; x++) {
				const i = y * w + x;
				if (!ink[i]) {
					if (run && run < pitch * 0.14) widths.push(run);
					run = 0;
					continue;
				}
				run++;
				left = Math.min(left, x);
				right = Math.max(right, x);
				if (colors.length < 24000 && i % 3 === 0)
					colors.push([pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]]);
				if (y < top + span) continue;
				for (let k = 0; k < energy.length; k++) {
					const above = i - span * w + Math.round(((k - 6) * span) / 24);
					energy[k] += ink[above] + (ink[above - 1] + ink[above + 1]) * 0.5;
				}
			}
		}
		bands.push({ rule, left, right, baseline, height: baseline - roof + 1 });
	}
	if (bands.length < 2 || colors.length < 40 || !widths.length) throw fail();
	const last = bands.at(-1)!;
	const left = median(bands.map((b) => b.left));
	const right = Math.min(w - edge * 0.65, Math.max(...bands.map((b) => b.right)) + w * 0.006);
	const offset = median(bands.map((b) => b.rule - b.baseline));
	const xHeight = clamp(median(bands.map((b) => b.height)), pitch * 0.25, pitch * 0.37);
	const slant = clamp((energy.indexOf(Math.max(...energy)) - 6) / 24, -0.22, 0.83);
	const free: number[] = [];
	for (const rule of rules.filter((v) => v > last.rule + pitch * 0.65)) {
		if (rule + pitch * 0.5 >= h) break;
		const top = Math.floor(rule - pitch * 0.69);
		let marks = 0;
		for (let y = top; y < rule + pitch * 0.34; y++) marks += density[y];
		if (marks > w * pitch * 0.001) break;
		free.push((rule - offset) / scale);
	}
	if (!free.length || right - left < pitch * 3) throw fail();
	colors.sort((a, b) => a[1] - b[1]);
	const cores = colors.slice(0, Math.max(1, Math.floor(colors.length * 0.38)));
	const rgb = [0, 1, 2].map((c) => median(cores.map((v) => v[c])));
	const stroke = clamp(median(widths) * 0.95, 0.076 * xHeight, 0.138 * xHeight);
	const rect = {
		x: 0,
		y: Math.max(0, Math.floor((bands[0].rule - 0.98 * pitch) / scale)),
		width: source.width,
		height: Math.ceil((last.rule - bands[0].rule + 1.39 * pitch) / scale)
	};
	return {
		bands,
		free,
		rgb,
		rect,
		scale,
		left: left / scale,
		right: right / scale,
		slant,
		height: xHeight / scale,
		stroke: stroke / scale,
		variation: measureHandVariation(ink, w, bands, xHeight, stroke),
		pitch: pitch / scale
	};
}

export type Notebook = ReturnType<typeof readNotebook>;
export type Tune = { size: number; weight: number; slant: number; seed: number };
export function supported(text: string) {
	return Array.from(text).every((c) => c === ' ' || !!glyph(c));
}
const length = (s: string) =>
	Array.from(s).reduce((sum, c) => sum + (c === ' ' ? 23 : (glyph(c)?.width ?? 21)), 0);

function random(seed: number) {
	let n = seed | 0;
	return () => {
		n = (Math.imul(n, 1664525) + 1013904223) | 0;
		return (n >>> 0) / 2147483648 - 1;
	};
}

export function writeParagraph(
	source: HTMLCanvasElement,
	book: Notebook,
	lines: string[],
	text: string,
	adjust: Tune,
	signal: AbortSignal,
	blankLines = 1
) {
	// Vision models sometimes group lines into sentences. In that case the
	// total advance is still measurable even without word-to-line alignment.
	const spans = book.bands.map((b) => (b.right - b.left) / book.scale);
	const widths =
		lines.length === spans.length
			? spans.map((span, i) => span / length(lines[i])).filter((v) => Number.isFinite(v) && v > 0)
			: [];
	const advance = length(lines.join(' '));
	const estimate = advance ? spans.reduce((a, b) => a + b, 0) / advance : book.height / 20;
	const horizontal = clamp(median(widths) || estimate, book.height / 25, book.height / 16);
	// The measured height includes both outer edges of the pen stroke.
	const sx = horizontal * adjust.size,
		sy = ((book.height - 0.8 * book.stroke) / 20) * adjust.size;
	const slope = book.slant + adjust.slant;
	const available = book.right - book.left - book.height * 0.55;
	const wraps: string[] = [];
	for (const word of text.split(' ')) {
		if (length(word) * sx > available) return;
		const prev = wraps.at(-1);
		if (prev && length(prev + ' ' + word) * sx <= available) wraps[wraps.length - 1] += ' ' + word;
		else wraps.push(word);
	}
	if (!wraps.length || wraps.length + blankLines > book.free.length) return;
	const baselines = book.free.slice(blankLines);
	if (baselines.slice(1, wraps.length).some((y, i) => y - baselines[i] < book.pitch * 0.8)) return;
	const y0 = Math.max(0, Math.floor(baselines[0] - book.pitch * 0.96));
	const y1 = Math.min(source.height, Math.ceil(baselines[wraps.length - 1] + book.pitch * 0.48));
	const box: Rect = { x: 0, y: y0, width: source.width, height: y1 - y0 };
	const out = document.createElement('canvas');
	out.width = source.width;
	out.height = source.height;
	const ctx = out.getContext('2d', { willReadFrequently: true })!;
	ctx.drawImage(source, 0, 0);
	const mask = document.createElement('canvas');
	const pen = mask.getContext('2d', { willReadFrequently: true })!;
	const rng = random(adjust.seed);
	const texture = random(adjust.seed ^ 0x4ef23bd1);
	try {
		for (const [n, line] of wraps.entries()) {
			signal.throwIfAborted();
			const baseline = baselines[n];
			const origin = Math.floor(baseline - book.pitch);
			const high = Math.ceil(book.pitch * 1.48);
			const factor = Math.max(1, Math.min(3, Math.floor(6500 / source.width)));
			mask.width = source.width * factor;
			mask.height = high * factor;
			pen.scale(factor, factor);
			pen.lineCap = 'round';
			pen.lineJoin = 'round';
			const drift = variationField(rng, source.width, book.height * 5.2);
			const pressureDrift = variationField(rng, source.width, book.height * 2.8);
			const slantDrift = variationField(rng, source.width, book.height * 3.7);
			const fade = variationField(texture, source.width, Math.max(2, book.stroke * 1.8));
			const lineOffset = book.height * 0.037 * rng();
			const start = book.left + rng() * sy * 3.6;
			let x = start;
			let wordRhythm = rng();
			const shapes = Array.from(line, (ch) => {
				if (ch === ' ') {
					wordRhythm = rng();
					return { letter: undefined, width: 23 + rng() * 6, stretch: 1, rhythm: wordRhythm };
				}
				const letter = glyph(ch)!;
				const stretch = 1 + 0.088 * rng() + 0.052 * wordRhythm;
				return { letter, width: letter.width * stretch, stretch, rhythm: wordRhythm };
			});
			const lineWidth = shapes.reduce((sum, shape) => sum + shape.width, 0);
			const kx = Math.min(sx, (book.right - start - 0.55 * book.height) / lineWidth);
			let previous: Point | undefined;
			for (const { letter, width, stretch, rhythm } of shapes) {
				if (!letter) {
					x += kx * width;
					previous = undefined;
					continue;
				}
				const tilt = slope + 0.07 * slantDrift(x) + 0.055 * rng();
				const vy = sy * (1 + book.variation.height * (0.72 * rng() + 0.44 * rhythm));
				const vx = kx * stretch;
				const base =
					baseline -
					origin +
					lineOffset +
					book.height * book.variation.drift * drift(x) +
					sy * (1.3 * rng() + 0.65 * rhythm);
				// Vary the curvature of the ascenders and descenders as well as
				// their size. Leave the exit near the baseline for the ligature.
				const bend = 0.003 * rng();
				const thickness =
					book.stroke *
					adjust.weight *
					(1 + book.variation.pressure * (0.72 * pressureDrift(x) + 0.54 * rng()));
				for (const [p, path] of letter.paths.entries()) {
					let prev = p === 0 && letter.lower ? previous : undefined;
					let pressure = 0.89;
					// A high exit (e.g. after o) joins the next upstroke at
					// its own height, avoiding a diagonal through the letter.
					let begin = 0;
					if (prev && prev[1] < base - sy * 10) {
						while (
							begin < Math.min(15, path.length - 1) &&
							base - vy * path[begin][1] > prev[1] + sy * 2
						)
							begin++;
					}
					for (let j = begin; j < path.length; j++) {
						const [u, v] = path[j];
						const end: Point = [
							x + vx * u + vy * v * (tilt + bend * v) + sy * rng() * 0.23,
							base - v * vy + sy * rng() * 0.23
						];
						if (prev) {
							const [ax, ay] = prev;
							const distance = Math.hypot(end[0] - ax, end[1] - ay);
							const down = (end[1] - ay) / (distance || 1);
							pressure = pressure * 0.63 + (1 + down * 0.15 + rng() * 0.095) * 0.37;
							pen.lineWidth =
								thickness * pressure * (path.length === 2 && distance < sy * 2.5 ? 1.49 : 1);
							pen.beginPath();
							pen.moveTo(ax, ay);
							pen.lineTo(...end);
							pen.stroke();
						}
						prev = end;
					}
					if (p === 0) previous = letter.lower ? prev : undefined;
				}
				x += width * kx;
			}
			if (x > source.width - book.height * 0.5) {
				out.width = out.height = 0;
				return;
			}
			const data = ctx.getImageData(0, origin, source.width, high);
			const a = pen.getImageData(0, 0, mask.width, mask.height).data;
			const pixels = data.data;
			const coverage = new Float32Array(high * source.width);
			for (let j = 0; j < high; j++)
				for (let i = 0; i < source.width; i++) {
					let alpha = 0;
					for (let dy = 0; dy < factor; dy++)
						for (let dx = 0; dx < factor; dx++)
							alpha += a[((j * factor + dy) * mask.width + i * factor + dx) * 4 + 3];
					coverage[j * source.width + i] = alpha / (255 * factor * factor);
				}
			// A little ink spreads at the edges on fibrous paper. Only the
			// stroke mask is softened, never the scan itself.
			const w = source.width;
			for (let idx = w + 1; idx < coverage.length - w - 1; idx++) {
				let opacity =
					0.78 * coverage[idx] +
					0.055 * (coverage[idx - 1] + coverage[idx + 1] + coverage[idx - w] + coverage[idx + w]);
				if (!opacity) continue;
				const p = idx * 4;
				// Keep existing dark ink, including descenders that extend
				// beyond the detected band, untouched.
				if (pixels[p] + 2 * pixels[p + 1] + pixels[p + 2] < 540) {
					out.width = out.height = 0;
					return;
				}
				// Sparse thinning of the ink simulates a dry ballpoint without
				// fully erasing strokes or adding marks around the writing.
				const dry = Math.max(0, fade((idx % w) + Math.floor(idx / w) * 0.34) - 0.72);
				opacity = clamp(opacity * (1.05 + 0.09 * texture() - 0.72 * dry), 0, 1);
				const grain = texture() * 10 + (pixels[p + 1] - 225) * 0.23;
				for (let c = 0; c < 3; c++)
					pixels[p + c] += opacity * (book.rgb[c] + grain - pixels[p + c]);
			}
			ctx.putImageData(data, 0, origin);
		}
		return { canvas: out, box, wraps };
	} catch (error) {
		out.width = out.height = 0;
		throw error;
	} finally {
		mask.width = mask.height = 0;
	}
}
