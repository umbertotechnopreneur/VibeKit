import type { Rect } from './precision';

export type MarkupKind =
	| 'redact'
	| 'highlight'
	| 'underline'
	| 'box'
	| 'arrow'
	| 'marker'
	| 'note'
	| 'watermark';

export type Markup = {
	kind: MarkupKind;
	color: string;
	opacity: number;
	lineWidth: number;
	direction: number;
	number: number;
	note: string;
	watermark: 'DRAFT' | 'COPY' | 'REVIEW';
};

type Context = CanvasRenderingContext2D;

function arrow(ctx: Context, w: number, h: number, direction: number) {
	const angle = (direction * Math.PI) / 4;
	const dx = Math.cos(angle) * (w - ctx.lineWidth);
	const dy = Math.sin(angle) * (h - ctx.lineWidth);
	const length = Math.hypot(dx, dy);
	const head = Math.min(length / 2, Math.min(w, h), ctx.lineWidth * 4.5);
	ctx.translate(w / 2, h / 2);
	ctx.rotate(Math.atan2(dy, dx));
	ctx.beginPath();
	ctx.moveTo(-length / 2, 0);
	ctx.lineTo(length / 2 - head * 0.7, 0);
	ctx.stroke();
	ctx.beginPath();
	ctx.moveTo(length / 2, 0);
	ctx.lineTo(length / 2 - head, -head / 2);
	ctx.lineTo(length / 2 - head, head / 2);
	ctx.fill();
}

function noteLines(ctx: Context, text: string, width: number) {
	const lines: string[] = [];
	for (const paragraph of text.split(/\r?\n/)) {
		let line = '';
		for (const word of paragraph.trim().split(/\s+/)) {
			const next = line ? line + ' ' + word : word;
			if (line && ctx.measureText(next).width > width) {
				lines.push(line);
				line = word;
			} else line = next;
		}
		lines.push(line);
	}
	return lines;
}

function note(ctx: Context, w: number, h: number, text: string) {
	const pad = Math.max(2, Math.min(w, h) * 0.08);
	const width = w - 2 * pad;
	let size = 0;
	let lines: string[] = [];
	let low = 8;
	let high = Math.floor(h - 2 * pad);
	while (low <= high) {
		const mid = Math.floor((low + high) / 2);
		ctx.font = '500 ' + mid + 'px "Segoe UI", sans-serif';
		const wrapped = noteLines(ctx, text, width);
		if (
			wrapped.length * mid * 1.25 <= h - 2 * pad &&
			wrapped.every((line) => ctx.measureText(line).width <= width)
		) {
			size = mid;
			lines = wrapped;
			low = mid + 1;
		} else high = mid - 1;
	}
	if (!size) throw new Error('Enlarge the selection or shorten the note to keep it readable.');
	ctx.fillStyle = '#fff2b4';
	ctx.fillRect(0, 0, w, h);
	ctx.fillStyle = '#9c6913';
	ctx.fillRect(0, 0, pad * 0.45, h);
	ctx.fillStyle = '#332610';
	ctx.font = '500 ' + size + 'px "Segoe UI", sans-serif';
	ctx.textBaseline = 'middle';
	lines.forEach((line, i) =>
		ctx.fillText(line, pad, h / 2 + (i - (lines.length - 1) / 2) * size * 1.25)
	);
}

function watermark(ctx: Context, w: number, h: number, label: string) {
	const angle = -Math.atan2(h, w) * 0.82;
	const cos = Math.abs(Math.cos(angle));
	const sin = Math.abs(Math.sin(angle));
	ctx.font = '800 100px Arial, sans-serif';
	const width = ctx.measureText(label).width;
	const scale = 0.9 * Math.min(w / (width * cos + 100 * sin), h / (width * sin + 100 * cos));
	if (scale < 0.1) throw new Error('Select a larger area for a readable watermark.');
	ctx.translate(w / 2, h / 2);
	ctx.rotate(angle);
	ctx.scale(scale, scale);
	ctx.textBaseline = 'middle';
	ctx.textAlign = 'center';
	ctx.strokeStyle = '#ffffff';
	ctx.lineWidth = 7;
	ctx.globalAlpha = 0.75;
	ctx.strokeText(label, 0, 0);
	ctx.fillStyle = '#ae153d';
	ctx.fillText(label, 0, 0);
}

/** Flatten one mark into a fresh bitmap. The selection is in original image pixels. */
export function paintMarkup(
	source: HTMLCanvasElement,
	region: Rect,
	mark: Markup
): HTMLCanvasElement {
	const x = Math.max(0, Math.floor(region.x));
	const y = Math.max(0, Math.floor(region.y));
	const w = Math.min(source.width, Math.ceil(region.x + region.width)) - x;
	const h = Math.min(source.height, Math.ceil(region.y + region.height)) - y;
	if (!(w > 0 && h > 0)) throw new Error('Select an area within the image.');
	const canvas = document.createElement('canvas');
	canvas.width = source.width;
	canvas.height = source.height;
	const ctx = canvas.getContext('2d');
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	ctx.drawImage(source, 0, 0);
	if (mark.kind === 'redact') {
		// Whole pixels, no antialiasing, no opacity or user color in the redaction path.
		ctx.fillStyle = '#000000';
		ctx.fillRect(x, y, w, h);
		return canvas;
	}

	ctx.save();
	ctx.translate(x, y);
	ctx.beginPath();
	ctx.rect(0, 0, w, h);
	ctx.clip();
	ctx.strokeStyle = ctx.fillStyle = mark.color;
	ctx.lineWidth = Math.min(mark.lineWidth, Math.max(1, Math.floor(Math.min(w, h) / 3)));
	const line = ctx.lineWidth;
	switch (mark.kind) {
		case 'highlight':
			ctx.globalCompositeOperation = 'multiply';
			ctx.globalAlpha = mark.opacity / 100;
			ctx.fillRect(0, 0, w, h);
			break;
		case 'underline':
			ctx.fillRect(0, h - line, w, line);
			break;
		case 'box':
			ctx.strokeRect(line / 2, line / 2, w - line, h - line);
			break;
		case 'arrow':
			arrow(ctx, w, h, mark.direction);
			break;
		case 'marker': {
			const diameter = Math.min(w, h);
			const text = String(mark.number);
			const size = diameter * (text.length === 3 ? 0.4 : 0.54);
			if (size < 8) throw new Error('Select a larger area for the number.');
			ctx.beginPath();
			ctx.arc(w / 2, h / 2, diameter / 2, 0, Math.PI * 2);
			ctx.fill();
			const rgb = Number.parseInt(mark.color.slice(1), 16);
			const brightness = 299 * (rgb >> 16) + 587 * ((rgb >> 8) & 255) + 114 * (rgb & 255);
			ctx.fillStyle = brightness > 145000 ? '#111111' : '#ffffff';
			ctx.font = '700 ' + size + 'px Arial, sans-serif';
			ctx.textAlign = 'center';
			ctx.textBaseline = 'middle';
			ctx.fillText(text, w / 2, h / 2 + size * 0.04);
			break;
		}
		case 'note':
			note(ctx, w, h, mark.note.trim());
			break;
		case 'watermark':
			watermark(ctx, w, h, mark.watermark);
			break;
	}
	ctx.restore();
	return canvas;
}
