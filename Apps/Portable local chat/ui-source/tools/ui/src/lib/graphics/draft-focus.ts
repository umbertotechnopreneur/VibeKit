import type { Point, DraftRequest } from './draft-engine';
import type { OcrLine } from './ocr-lines';
import type { Rect } from './precision';

type Page = { width: number; height: number };

function around(boxes: Rect[], page: Page, point: Point | null, pad: number): Rect | null {
	if (!boxes.length) return null;
	const {width, height} = page;
	const left = Math.min(...boxes.map(b => b.x), point ? point.x * width : width);
	const top = Math.min(...boxes.map(b => b.y), point ? point.y * height : height);
	const right = Math.max(...boxes.map(b => b.x + b.width), point ? point.x * width : 0);
	const bottom = Math.max(...boxes.map(b => b.y + b.height), point ? point.y * height : 0);
	const x = Math.max(0, Math.floor(left - pad));
	const y = Math.max(0, Math.floor(top - pad));
	const w = Math.min(width, Math.ceil(right + pad)) - x;
	const h = Math.min(height, Math.ceil(bottom + pad)) - y;
	return w * h < width * height * 0.94 ? {x, y, width: w, height: h} : null;
}

// Even a dense receipt may be only a few pixels wide after the first resize.
// Find dark print on light paper independently of OCR, using a small thumbnail.
export function printBounds(canvas: HTMLCanvasElement, point: Point | null): Rect | null {
	const scale = Math.min(1, 1024 / Math.max(canvas.width, canvas.height));
	const thumb = document.createElement('canvas');
	thumb.width = Math.max(1, Math.round(canvas.width * scale));
	thumb.height = Math.max(1, Math.round(canvas.height * scale));
	const ctx = thumb.getContext('2d');
	if (!ctx) return null;
	try {
		const {width, height} = thumb;
		ctx.fillStyle = '#fff';
		ctx.fillRect(0, 0, width, height);
		ctx.drawImage(canvas, 0, 0, width, height);
		const data = ctx.getImageData(0, 0, width, height).data;
		let x0 = width, y0 = height, x1 = 0, y1 = 0, count = 0;
		for (let y = 0; y < height; y++) {
			for (let x = 0; x < width; x++) {
				const i = 4 * (y * width + x);
				if (data[i] + data[i + 1] * 2 + data[i + 2] > 4 * 152) continue;
				x0 = Math.min(x0, x);
				x1 = Math.max(x1, x);
				y0 = Math.min(y0, y);
				y1 = Math.max(y1, y);
				count++;
			}
		}
		if (count < 40 || x1 - x0 < 16 || y1 - y0 < 8) return null;
		return around([{x: x0 / scale, y: y0 / scale, width: (x1 - x0 + 1) / scale,
			height: (y1 - y0 + 1) / scale}], canvas, point, 18 / scale);
	} finally {
		thumb.width = thumb.height = 0;
	}
}

export function focusFromLines(page: Page, lines: OcrLine[], request: DraftRequest, point: Point | null) {
	const boxes = lines.map(l => l.box);
	if (!boxes.length) return null;
	const mid = (b: Rect) => b.y + b.height / 2;
	const heights = boxes.map(b => b.height).sort((a, b) => a - b);
	const h = heights[Math.floor(boxes.length / 2)];
	const normalize = (v: string) => v.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '');
	const words = new Set(normalize(request.instruction).split(/[^\p{L}\p{N}]+/u));
	const matches = lines.filter(l => l.confidence >= 0.5 &&
		normalize(l.text).split(/[^\p{L}\p{N}]+/u).some(w => w.length > 2 && words.has(w)));
	if (request.kind === 'field') {
		const pos = point ? point.y * page.height : matches.length === 1 ? mid(matches[0].box) : null;
		if (pos !== null) {
			const close = boxes.filter(b => Math.abs(mid(b) - pos) <= h * 4);
			if (close.length) return around(close, page, point, h * 3);
		}
	} else {
		// Look for the requested headings on one line. Keep all following data
		// bands until a large gap, including short or only partly readable rows.
		const headings = matches.filter(a => matches.some(b =>
			a !== b && Math.abs(mid(a.box) - mid(b.box)) < h * 1.6));
		if (headings.length) {
			const start = Math.min(...headings.map(l => mid(l.box)));
			const last = Math.max(...headings.map(l => mid(l.box)));
			if (last - start < 2 * h) {
				const region: Rect[] = [];
				let end = last;
				for (const box of [...boxes].sort((a, b) => mid(a) - mid(b))) {
					if (mid(box) < start - h * 1.6) continue;
					if (mid(box) > end + 5 * h) break;
					end = Math.max(end, mid(box));
					region.push(box);
				}
				if (end > last + h) return around(region, page, point, 3 * h);
			}
		}
	}
	return around(boxes, page, point, 3 * h);
}

// Replace only detections in the zoomed area. Field uniqueness and the
// available space for an insert must still be evaluated across the whole page.
export function mergeLines(base: OcrLine[], refined: OcrLine[]): OcrLine[] {
	const retained = base.filter(({box: a}) => !refined.some(({box: b}) => {
		const dx = Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x);
		const dy = Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y);
		return dx > 0 && dy > 0 && dx * dy > 0.5 * Math.min(a.width * a.height, b.width * b.height);
	}));
	return [...retained, ...refined].sort((a, b) => a.box.y - b.box.y || a.box.x - b.box.x)
		.map((l, id) => ({ ...l, id }));
}
