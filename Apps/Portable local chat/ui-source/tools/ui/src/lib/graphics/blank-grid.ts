import type { OcrLine } from './ocr-lines';
import type { ProofCell } from './draft-render';
import { inferStyle, type TextStyle } from './precision';

type Placement = { x: number[]; y: number; slope: number; height: number; right: number };
type Rule = { offset: number; slope: number };
type Column = { face: TextStyle; inset: number; align: number; height: number; stretch: number };
export type BlankGrid = { rows: Rule[]; borders: Rule[]; columns: Column[] };
const at = (rule: Rule, t: number) => rule.offset + rule.slope * t;
const median = (a: number[]) => a.sort((a, b) => a - b)[Math.floor(a.length / 2)];
const clamp = (v: number) => Math.max(0, Math.min(1, v));
// Saturation falls where stamp ink mixes with a dark fold. Blue pigment
// still reverses the red/blue balance of warm paper and neutral toner.
const coloured = (r: number, g: number, b: number) =>
	(b > r + 8 && b > g + 5) || (r > g + 32 && r > b + 32 && g < 150) || (g > r + 16 && g > b + 8);

// Vote for long, uninterrupted printed rules near the OCR table. Each rule
// has its own slope, allowing for a skewed scanner and unequal row heights.
export function locateBlankGrid(
	source: HTMLCanvasElement, p: Placement, count: number, lines: OcrLine[]
): BlankGrid | undefined {
	const { width, height } = source;
	const pitch = p.height;
	if (pitch < 15 || p.x.length < 2 || p.y + count * pitch * 0.5 >= height) return;
	const scale = Math.min(1, 1500 / width, 2400 / height);
	const canvas = document.createElement('canvas');
	const w = canvas.width = Math.round(width * scale);
	const h = canvas.height = Math.round(height * scale);
	const ctx = canvas.getContext('2d', { willReadFrequently: true })!;
	ctx.drawImage(source, 0, 0, w, h);
	const data = ctx.getImageData(0, 0, w, h).data;
	canvas.width = canvas.height = 0;
	const dark = new Uint8Array(w * h);
	for (let i = 0; i < dark.length; i++) {
		const r = data[i * 4], g = data[i * 4 + 1], b = data[i * 4 + 2];
		// Exclude coloured stamps and pale shadows.
		if (Math.max(r, g, b) < 123 && !coloured(r, g, b)) dark[i] = 1;
	}

	function rules(vertical: boolean, start: number, end: number, low: number, high: number, tilt: number) {
		const lo = Math.max(0, Math.floor(low * scale));
		const hi = Math.min(vertical ? w : h, Math.ceil(high * scale));
		const a = Math.max(0, Math.round(start * scale));
		const b = Math.min(vertical ? h : w, Math.round(end * scale));
		if (b - a < 20 || hi <= lo) return [];
		const mid = (a + b) / 2;
		const step = Math.max(1, Math.floor((b - a) / 320));
		const coords: number[] = [];
		const margin = Math.ceil((b - a) * 0.1);
		for (let t = a; t < b; t += step) {
			for (let n = Math.max(0, lo - margin); n < Math.min(vertical ? w : h, hi + margin); n++) {
				if (dark[vertical ? t * w + n : n * w + t]) coords.push(t - mid, n);
			}
		}
		const candidates: (Rule & { score: number; center: number })[] = [];
		const votes = new Uint16Array(hi - lo + 2);
		const span = Math.ceil(0.063 * (b - a));
		for (let k = -span; k <= span; k++) {
			const slope = tilt + k / (b - a);
			votes.fill(0);
			for (let j = 0; j < coords.length; j += 2) {
				const index = Math.round(coords[j + 1] - slope * coords[j]) - lo + 1;
				if (index >= 0 && index < votes.length) votes[index]++;
			}
			for (let j = 1; j < votes.length - 1; j++) {
				const score = (votes[j] + 0.4 * (votes[j - 1] + votes[j + 1])) * step / (b - a);
				if (score < 0.57) continue;
				const center = (lo + j - 1) / scale;
				candidates.push({ center, slope, offset: center - slope * mid / scale, score });
			}
		}
		const picked: typeof candidates = [];
		for (const line of candidates.sort((a, b) => b.score - a.score)) {
			if (!picked.some(other => Math.abs(other.center - line.center) < pitch * 0.32)) picked.push(line);
		}
		return picked.sort((a, b) => a.center - b.center);
	}

	const horizontal = rules(false, p.x[0], p.x.at(-1)! + pitch * 0.7, p.y - 1.6 * pitch,
		p.y + (count + 1.2) * pitch, p.slope);
	const first = horizontal.findIndex(row => Math.abs(at(row, width / 2) - p.y) < pitch * 0.42);
	if (first < 1 || first + count >= horizontal.length) return;
	const rows = horizontal.slice(first, first + count + 1);
	for (let i = 1; i <= count; i++) {
		const gap = rows[i].center - rows[i - 1].center;
		if (gap < pitch * 0.54 || gap > pitch * 1.82) return;
	}
	const vertical = rules(true, p.y - pitch * 1.5, rows[count].center - pitch * 0.38,
		p.x[0] - pitch * 2.4, p.right + pitch, -p.slope);
	const columns: Column[] = [];
	const borders: Rule[] = [];
	for (const [j, header] of p.x.entries()) {
		const next = vertical.findIndex(line => at(line, p.y) > header);
		if (next < 1 || (j && borders[j] !== vertical[next - 1])) return;
		if (!j) borders.push(vertical[next - 1]);
		borders.push(vertical[next]);

		const sample = lines.filter(({ box: b }) => {
			const x = b.x + b.width / 2, y = b.y + b.height / 2;
			return x > at(borders[j], y) && x < at(borders[j + 1], y) &&
				y > at(horizontal[first - 1], x) && y < at(rows[0], x);
		});
		if (sample.length !== 1) return;
		const { box: b, text } = sample[0];
		const mid = b.y + b.height / 2;
		const left = at(borders[j], mid), right = at(borders[j + 1], mid);
		const l = Math.max(0, Math.floor(b.x * scale)), r = Math.min(w, Math.ceil((b.x + b.width) * scale));
		const top = Math.max(0, Math.floor(b.y * scale)), bottom = Math.min(h, Math.ceil((b.y + b.height) * scale));
		let x0 = r, x1 = l, y0 = bottom, y1 = top;
		for (let y = top; y < bottom; y++) for (let x = l; x < r; x++) {
			if (!dark[y * w + x]) continue;
			x0 = Math.min(x0, x); x1 = Math.max(x1, x + 1);
			y0 = Math.min(y0, y); y1 = Math.max(y1, y + 1);
		}
		if (x1 <= x0 || y1 <= y0) return;
		const leading = x0 / scale - left, trailing = right - x1 / scale;
		const align = Math.abs(leading - trailing) < (right - left) * 0.16 ? 0.5 : leading < trailing ? 0 : 1;
		const face = inferStyle(source, b, text, true);
		const pen = source.getContext('2d')!;
		pen.save();
		pen.font = faceFont(face);
		const m = pen.measureText(text);
		pen.restore();
		const stretch = (x1 - x0) / scale / Math.max(1, m.actualBoundingBoxLeft + m.actualBoundingBoxRight);
		columns.push({ face, align, inset: Math.max(2, Math.min(leading, trailing)),
			height: (y1 - y0) / scale, stretch: Math.min(1.3, Math.max(0.7, stretch)) });
	}

	// A blank cell may contain a seal or a paper fold. Reject printed text
	// and any geometry which would put the new ink outside the original page.
	for (let i = 0; i < count; i++) for (let j = 0; j < columns.length; j++) {
		const cy = (rows[i].center + rows[i+1].center) / 2;
		const left = at(borders[j], cy), right = at(borders[j+1], cy);
		if (left < 0 || right > width || right - left < 12) return;
		let ink = 0, total = 0;
		for (let x = Math.ceil((left + 0.12 * pitch) * scale); x < (right - 0.12 * pitch) * scale; x++) {
			const top = at(rows[i], x / scale), bottom = at(rows[i+1], x / scale);
			if (top < 0 || bottom > height || bottom - top < pitch * 0.45) return;
			for (let y = Math.ceil((top + pitch * 0.12) * scale); y < (bottom - pitch * 0.12) * scale; y++) {
				ink += dark[y * w + x];
				total++;
			}
		}
		if (!total || ink > total * 0.013) return;
	}
	return { rows, borders, columns };
}

function faceFont(face: TextStyle) {
	return (face.italic ? 'italic ' : '') + (face.weight ?? (face.bold ? 700 : 400)) + ' ' +
		face.size + 'px "' + face.family + '", sans-serif';
}

// Move the whole baseline together if a seal overlaps a proposed value.
// Search only inside the actual row and prefer its centre when possible.
function baselineShift(ctx: CanvasRenderingContext2D, grid: BlankGrid, row: number,
	values: string[], height: number, pen: CanvasRenderingContext2D) {
	const { rows, borders, columns } = grid;
	const obstacles: number[] = [];
	let room = Infinity;
	for (const [j, value] of values.entries()) {
		if (!value) continue;
		const col = columns[j];
		const mid = (rows[row].offset + rows[row+1].offset) / 2;
		const left = at(borders[j], mid), right = at(borders[j+1], mid);
		const cx = (left + right) / 2;
		const h = at(rows[row+1],cx) - at(rows[row],cx);
		room = Math.min(room, Math.floor((h - height * 1.4) / 2));
		pen.font = faceFont(col.face);
		const inset = Math.min(col.inset, (right-left) * 0.1);
		const w = Math.min(right-left-2*inset, pen.measureText(value).width * col.stretch);
		const x = Math.round(left + inset + (right-left-2*inset-w) * col.align);
		const y = Math.floor(at(rows[row],cx));
		const patch = ctx.getImageData(x, y, Math.ceil(w), Math.ceil(h));
		for (let k = 0; k < patch.width * patch.height; k++) {
			const p = k * 4;
			const r = patch.data[p], g = patch.data[p+1], b = patch.data[p+2];
			if (Math.min(r,g,b) > 165 || !coloured(r,g,b)) continue;
			const u = x + k % patch.width;
			obstacles.push(y + Math.floor(k / patch.width) - (at(rows[row],u) + at(rows[row+1],u))/2);
		}
	}
	if (obstacles.length < 6 || room < 1) return 0;
	const half = height * 0.62;
	const delta = new Int32Array(2 * room + 2);
	for (const v of obstacles) {
		const lo = Math.max(0, Math.ceil(room + v - half));
		const hi = Math.min(2 * room, Math.floor(room + v + half));
		if (lo > hi) continue;
		delta[lo]++;
		delta[hi+1]--;
	}
	let shift = 0, best = Infinity, covered = 0;
	for (let d = -room; d <= room; d++) {
		covered += delta[d + room];
		const cost = covered + Math.abs(d) * 0.6;
		if (cost < best) { best = cost; shift = d; }
	}
	return shift;
}

// Print through an alpha mask. The scan, rules, seals and signatures are
// never shifted or painted over with a solid rectangle.
export function fillGrid(ctx: CanvasRenderingContext2D, grid: BlankGrid, additions: string[][],
	headers: string[], retry: number, uncertain: Set<number>) {
	const { rows, borders, columns } = grid;
	const cells: ProofCell[] = [];
	const mask = document.createElement('canvas');
	const pen = mask.getContext('2d', { willReadFrequently: true })!;
	const height = median(columns.map(col => col.height)) * 0.93;
	const shifts = additions.map((values, i) => baselineShift(ctx, grid, i, values, height, pen));
	const color = columns.map(col => [1,3,5].map(k => parseInt(col.face.color.slice(k, k + 2), 16)));
	for (const [i, values] of additions.entries()) for (const [j, value] of values.entries()) {
		if (!value) continue;
		const col = columns[j];
		const face = uncertain.has(cells.length) ? col.face.alternatives?.[retry-1] ?? col.face : col.face;
		const slope = (rows[i].slope + rows[i+1].slope) / 2;
		const cx = (at(borders[j], rows[i].offset) + at(borders[j+1], rows[i].offset)) / 2;
		const cy = (at(rows[i], cx) + at(rows[i+1], cx)) / 2 + shifts[i];
		const left = at(borders[j], cy), right = at(borders[j+1], cy);
		const inset = Math.min(col.inset, (right - left) * 0.1);
		pen.font = faceFont(face);
		const m = pen.measureText(value);
		const cap = pen.measureText('H').actualBoundingBoxAscent;
		const h = m.actualBoundingBoxAscent + m.actualBoundingBoxDescent;
		const w = m.actualBoundingBoxLeft + m.actualBoundingBoxRight;
		const sy = Math.min(height / Math.max(1, cap), (at(rows[i+1],cx) - at(rows[i],cx)) * 0.67 / h);
		const sx = Math.min(col.stretch, (right - left - 2 * inset) / w);
		if (sx < sy * 0.56 || !Number.isFinite(sy) || w <= 0) throw new RangeError('Text too long for the existing cell.');
		const x = left + inset + (right - left - 2 * inset - w * sx) * col.align;
		const y = cy + slope * (x - cx);
		const pad = 4;
		const ox = Math.floor(x) - pad, oy = Math.floor(Math.min(y, y+slope*w*sx) - h*sy/2) - pad;
		mask.width = Math.ceil(w*sx) + 2 * pad + 2;
		mask.height = Math.ceil(h*sy + Math.abs(slope*w*sx)) + 2 * pad + 2;
		pen.font = faceFont(face);
		pen.setTransform(sx, sx*slope, -sy*slope, sy, x-ox, y-oy);
		pen.fillText(value, m.actualBoundingBoxLeft, m.actualBoundingBoxAscent - h/2);
		pen.lineWidth = face.size * 0.017;
		pen.lineJoin = 'round';
		pen.strokeText(value, m.actualBoundingBoxLeft, m.actualBoundingBoxAscent - h/2);
		const alpha = pen.getImageData(0, 0, mask.width, mask.height).data;
		const patch = ctx.getImageData(ox, oy, mask.width, mask.height);
		const pixels = patch.data;
		const lum = new Float32Array(mask.width * mask.height);
		for (let k = 0; k < lum.length; k++) lum[k] = pixels[k*4+1];
		for (let k = 0; k < lum.length; k++) {
			const p = k * 4;
			if (!alpha[p+3]) continue;
			// Keep existing coloured ink visible across new letters.
			if (coloured(pixels[p], pixels[p+1], pixels[p+2])) continue;
			const d = mask.width * 3;
			const shadow = Math.min(lum[k-3] ?? lum[k], lum[k+3] ?? lum[k], lum[k-d] ?? lum[k], lum[k+d] ?? lum[k]);
			const ridge = clamp((lum[k] - shadow - 19) / 65) * clamp((lum[k] - 178) / 46);
			const opacity = alpha[p+3] / 255 * (0.97 - ridge * 0.75);
			const grain = (lum[k] - ((lum[k-1] ?? lum[k]) + (lum[k+1] ?? lum[k])) / 2) * 0.54;
			for (let c = 0; c < 3; c++) {
				const ink = color[j][c] * lum[k] / 203 + grain;
				pixels[p+c] = pixels[p+c] * (1-opacity) + ink * opacity;
			}
		}
		ctx.putImageData(patch, ox, oy);
		cells.push({value, label: (i + 1) + ' · ' + headers[j], inverse: new DOMMatrix([1, slope, 0, 1, x, y]).inverse(),
			x: 0, y: 0, width: w*sx, height: h*sy*1.28});
	}
	mask.width = mask.height = 0;
	return cells;
}
