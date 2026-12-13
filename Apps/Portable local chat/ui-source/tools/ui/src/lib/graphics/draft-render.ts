import type { DocumentDraft, DraftStyle } from './draft-engine';
import { sampleBackground, type Rect } from './precision';
import { fillGrid } from './blank-grid';

const margin = 60;
const gutter = 104;
const ink = '#173449';
const faces = {
	sans: '"Segoe UI", system-ui, sans-serif',
	serif: 'Georgia, serif',
	mono: 'Consolas, monospace'
};
const font = (size: number, weight = 400, family: DraftStyle['family'] = 'sans') =>
	`${weight} ${size}px ${faces[family]}`;

function paperPattern(ctx: CanvasRenderingContext2D, mode: DraftStyle['scan']) {
	const tile = document.createElement('canvas');
	tile.width = tile.height = 96;
	const dots = tile.getContext('2d');
	if (!dots) return;
	dots.fillStyle = mode === 'clean' ? '#2833420b' : '#2833421b';
	for (let i = 0; i < 470; i++) {
		dots.fillRect(Math.floor(Math.random() * 96), Math.floor(Math.random() * 96), 2, 1);
	}
	const { width, height } = ctx.canvas;
	ctx.fillStyle = ctx.createPattern(tile, 'repeat') ?? 'transparent';
	ctx.fillRect(0, 0, width, height);
	if (mode !== 'fold') return;
	const x = width * 0.6;
	const fold = ctx.createLinearGradient(x - 42, 0, x + 42, 0);
	fold.addColorStop(0, '#28334200');
	fold.addColorStop(0.48, '#28334224');
	fold.addColorStop(0.52, '#ffffffcc');
	fold.addColorStop(1, '#ffffff00');
	ctx.fillStyle = fold;
	ctx.fillRect(x - 42, 0, 84, height);
}

function columnWidths(widths: number[], count: number, available: number) {
	const total = widths.reduce((sum, value) => sum + value, 0);
	if (widths.length !== count || !Number.isFinite(total) || widths.some((w) => !(w > 0))) {
		return Array<number>(count).fill(available / count);
	}
	// Reserve a readable minimum and limit the influence of unusually wide columns.
	const weights = widths.map((w) => Math.min(3, (w / total) * count));
	const sum = weights.reduce((a, b) => a + b, 0);
	return weights.map((w) => 128 + ((available - 128 * count) * w) / sum);
}

export type ProofCell = {
	value: string;
	label: string;
	inverse: DOMMatrix;
	x: number;
	y: number;
	width: number;
	height: number;
};

/** Keep the scan outside the edited line and insert space for new rows. */
export async function renderProof(
	file: File, draft: DocumentDraft, style: DraftStyle, it: boolean, signal: AbortSignal,
	attempt = 0, uncertain = new Set<number>()
) {
	const bitmap = await createImageBitmap(file);
	try {
		signal.throwIfAborted();
		const {width, height} = bitmap;
		const scale = width / 960;
		const canvas = document.createElement('canvas');
		const ctx = canvas.getContext('2d');
		if (!ctx) throw new Error('Canvas 2D is unavailable.');
		if (draft.kind === 'table' && draft.grid) {
			canvas.width = width;
			canvas.height = height;
			ctx.drawImage(bitmap, 0, 0);
			const cells = fillGrid(ctx, draft.grid, draft.additions, draft.columns, attempt, uncertain);
			return { canvas, cells };
		}
		const placement = draft.kind === 'table' ? draft.placement : null;
		// A small table on a large scan needs type scaled to its own row pitch.
		const tableScale = placement ? Math.min(scale, placement.height / 80) : scale;
		const rowHeight = placement ? Math.ceil(placement.height) : 0;
		const extra = draft.kind === 'table' ? rowHeight * draft.additions.length : 0;
		const full = height + extra;
		const ratio = Math.min(1, 8192 / full, Math.sqrt(40_000_000 / (width * full)));
		canvas.width = Math.floor(width * ratio);
		canvas.height = Math.floor(full * ratio);
		ctx.scale(canvas.width / width, canvas.height / full);
		ctx.textBaseline = 'middle';
		// Match the surrounding paper and cover the previous text completely.
		const prepareArea = (area: Rect, sample = area) => {
			const [r, g, b, a] = sampleBackground(bitmap, sample);
			ctx.fillStyle = a < 128 ? '#fff' : `rgb(${r}, ${g}, ${b})`;
			ctx.fillRect(area.x, area.y, area.width, area.height);
			ctx.fillStyle = a >= 128 && 0.299 * r + 0.587 * g + 0.114 * b < 128 ? '#fff' : '#222';
		};
		const cells: ProofCell[] = [];
		const printCell = (s: string, size: number, x: number, y: number, w: number, name: string) => {
			const target = uncertain.has(cells.length);
			const variations = ['mono', 'sans', 'serif', style.family] as const;
			const face = target ? variations[(attempt - 1) % 4] : style.family;
			if (target) size *= [1, 1.06, 0.92, 0.86][Math.floor(attempt / 4)];
			ctx.font = font(size, 400, face);
			if (w < 1 || ctx.measureText(s).width > w * 1.75)
				throw new RangeError(it ? 'Testo troppo lungo per questa area.' : 'The text is too long for this area.');
			ctx.fillText(s, x, y, w);
			cells.push({
				value: s, label: name, inverse: ctx.getTransform().inverse(),
				x, y, width: Math.min(w, ctx.measureText(s).width), height: size * 1.22
			});
		};
		if (draft.kind === 'field') {
			ctx.drawImage(bitmap, 0, 0);
			const line = draft.lines.find((l) => l.id === draft.lineId);
			if (!line || width !== draft.width || height !== draft.height) throw new Error('Invalid source size.');
			const {x, y, width: w, height: h} = line.box;
			const pad = Math.min(w * 0.02, h * 0.08);
			prepareArea(line.box);
			printCell(draft.updatedLine, h * 0.69, x + pad, y + h/2, w - 2 * pad,
				it ? 'Riga modificata' : 'Edited line');
		} else {
			if (!placement) throw new Error('No confirmed table position.');
			const { x, y, slope } = placement;
			// Move the lower part intact. The inserted rows follow the header slope.
			const left = y - slope * width / 2;
			const right = y + slope * width / 2;
			ctx.save();
			ctx.beginPath();
			ctx.moveTo(0, 0);
			ctx.lineTo(width, 0);
			ctx.lineTo(width, right);
			ctx.lineTo(0, left);
			ctx.closePath();
			ctx.clip();
			ctx.drawImage(bitmap, 0, 0);
			ctx.restore();
			ctx.save();
			ctx.beginPath();
			ctx.moveTo(0, left + extra);
			ctx.lineTo(width, right + extra);
			ctx.lineTo(width, height + extra);
			ctx.lineTo(0, height + extra);
			ctx.closePath();
			ctx.clip();
			ctx.drawImage(bitmap, 0, extra);
			ctx.restore();
			ctx.transform(1, slope, 0, 1, 0, -slope * width / 2);
			const endX = Math.min(width, Math.max(placement.right, x[x.length - 1] + tableScale * 96));
			// Sample around the insertion point, regardless of how many rows are added.
			prepareArea({ x: 0, y, width, height: extra }, {
				x: x[0], y: y - rowHeight / 4, width: endX - x[0], height: rowHeight / 2
			});
			for (const [i, row] of draft.additions.entries()) {
				const mid = y + (i + 0.5) * rowHeight;
				row.forEach((value, j) => {
					if (!value) return;
					const available = (x[j+1] ?? endX) - x[j] - 8 * tableScale;
					printCell(value, Math.min(26 * tableScale, rowHeight * 0.42), x[j], mid, available,
						(it ? 'Riga ' : 'Row ') + (i + 1) + ' · ' + draft.columns[j]);
				});
			}
		}
		ctx.resetTransform();
		return {canvas, cells};
	} finally {
		bitmap.close();
	}
}

/** Reflow the document from text and approximate OCR positions. */
export function renderDraft(
	draft: DocumentDraft,
	italian: boolean,
	style: DraftStyle | null = null,
	scan = false
): HTMLCanvasElement {
	const tooLarge = new Error(italian
		? 'Il testo supera lo spazio disponibile. Riduci il testo o il numero di righe.'
		: 'The text does not fit on one sheet. Shorten the text or use fewer rows.');
	const invalid = new Error(italian
		? 'La bozza è incompleta. Controlla i dati e riprova.'
		: 'The draft is incomplete. Review the data and try again.');
	const canvas = document.createElement('canvas');
	const ctx = canvas.getContext('2d');
	if (!ctx) throw new Error(italian ? 'Impossibile creare la bozza.' : 'Unable to create the draft.');

	// Measure first. Allocate the full canvas only once the whole sheet fits.
	const width = draft.kind === 'table'
		? Math.max(1800, 2 * margin + gutter + 224 * draft.columns.length)
		: 1800;
	const inner = width - 2 * margin;
	const paint: (() => void)[] = [];
	const rect = (color: string, x: number, y: number, w: number, h: number) => {
		paint.push(() => {
			ctx.fillStyle = color;
			ctx.fillRect(x, y, w, h);
		});
	};
	const text = (lines: string[], x: number, y: number, face: string, color: string, leading: number,
		align: CanvasTextAlign = 'left') => {
		paint.push(() => {
			ctx.font = face;
			ctx.textAlign = align;
			ctx.fillStyle = color;
			lines.forEach((line, i) => ctx.fillText(line, x, y + (i + 0.5) * leading));
		});
	};
	let remaining = 150_000;
	const wrap = (value: string, available: number, style: string) => {
		remaining -= value.length;
		if (remaining < 0) throw tooLarge;
		ctx.font = style;
		const lines: string[] = [];
		const fits = (s: string) => ctx.measureText(s).width <= available;
		for (const paragraph of value.split(/\r\n?|\n/)) {
			let line = '';
			for (const word of paragraph.trim().split(/\s+/)) {
				const joined = line ? line + ' ' + word : word;
				if (fits(joined)) {
					line = joined;
					continue;
				}
				if (line) lines.push(line);
				line = '';
				// Long identifiers can exceed an entire column without any spaces.
				for (const char of word) {
					if (!fits(line + char)) {
						if (!line) throw tooLarge;
						lines.push(line);
						line = '';
					}
					line += char;
				}
			}
			lines.push(line);
			if (lines.length > 400) throw tooLarge;
		}
		return lines;
	};

	let bottom = margin;

	if (draft.kind === 'field') {
		if (!(draft.width > 0 && draft.height > 0) ||
			draft.lines.filter((line) => line.id === draft.lineId).length !== 1) throw invalid;
		if (draft.lines.length > 1500) throw tooLarge;
		const scale = inner / draft.width;
		const start = bottom;
		const sheetHeight = Math.min(7000, draft.height * scale);
		bottom += sheetHeight;
		const placed: { x: number; right: number; bottom: number }[] = [];
		const ordered = [...draft.lines].sort((a, b) => a.box.y - b.box.y || a.box.x - b.box.x);
		for (const { id, box, text: original } of ordered) {
			const value = id === draft.lineId ? draft.updatedLine : original;
			if (![box.x, box.y, box.width, box.height].every(Number.isFinite)) throw invalid;
			const size = Math.max(19, Math.min(36, Math.round(box.height * scale)));
			const face = font(size, 400, style?.family);
			const leading = Math.ceil(size * 1.35);
			const x = margin + Math.min(inner - 200, Math.max(0, box.x * scale));
			const available = width - margin - x;
			const parts = wrap(value, available - 24, face);
			const w = 24 + Math.max(...parts.map((line) => ctx.measureText(line).width));
			const h = parts.length * leading + 10;
			let y = start + Math.max(0, box.y / draft.height) * sheetHeight;
			// Keep independent columns side by side. Push overlapping text down as needed.
			for (const prior of placed) {
				if (prior.x < x + w && x < prior.right) y = Math.max(y, prior.bottom + 3);
			}
			if (y + h > 8192) throw tooLarge;
			placed.push({ x, right: x + w, bottom: y + h });
			bottom = Math.max(bottom, y + h);
			text(parts, x + 12, y + 5, face, ink, leading);
		}
	} else {
		const { columns, rows, additions, insertAt } = draft;
		if (columns.length > 10 || rows.length > 30 || additions.length > 8) throw tooLarge;
		if (!columns.length || !Number.isInteger(insertAt) || insertAt < 0 || insertAt > rows.length) throw invalid;
		const widths = columnWidths(style?.widths ?? [], columns.length, inner - gutter);
		const grid = style?.grid ?? 'full';
		const data = [columns, ...rows.slice(0, insertAt), ...additions, ...rows.slice(insertAt)];
		for (const [i, row] of data.entries()) {
			if (row.length !== columns.length) throw invalid;
			const face = font(22, i === 0 ? 650 : 400, style?.family);
			const cells = row.map((cell, j) => wrap(cell, widths[j] - 32, face));
			const h = 28 + 30 * Math.max(...cells.map((cell) => cell.length));
			if (bottom + h > 8192) throw tooLarge;
			const fg = i === 0 ? '#ffffff' : ink;
			if (i === 0) rect(ink, margin, bottom, inner, h);
			else if ((!style || grid === 'striped') && i % 2) rect('#417aa111', margin, bottom, inner, h);
			text([i ? String(i) : '#'], margin + 22, bottom, font(21, 700), fg, h);
			let x = margin + gutter;
			for (const [j, cell] of cells.entries()) {
				const align = style?.align[j] ?? 'left';
				const offset = align === 'right' ? widths[j] - 16 : align === 'center' ? widths[j] / 2 : 16;
				if (grid === 'full') rect('#b2c8cf', x, bottom, 1, h);
				text(cell, x + offset, bottom + 14, face, fg, 30, align);
				x += widths[j];
			}
			bottom += h;
			if (grid !== 'striped') rect('#b2c8cf', margin, bottom - 1, inner, 1);
		}
	}

	const height = Math.ceil(bottom + margin);
	if (!Number.isFinite(height) || width > 8192 || height > 8192 || width * height > 40_000_000) throw tooLarge;
	canvas.width = width;
	canvas.height = height;
	ctx.fillStyle = style?.paper === 'warm' ? '#fff9ed' : style?.paper === 'cool' ? '#f0f7fc' : '#ffffff';
	ctx.fillRect(0, 0, width, height);
	if (scan) paperPattern(ctx, style?.scan ?? 'grain');
	ctx.textBaseline = 'middle';
	for (const draw of paint) draw();
	return canvas;
}
