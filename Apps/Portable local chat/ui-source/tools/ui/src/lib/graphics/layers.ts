import { paintEdit, type Rect, type TextStyle } from './precision';

export type Layer = {
	name: string;
	visible: boolean;
	opacity: number;
	box: Rect;
	bitmap?: HTMLCanvasElement;
	mask?: HTMLCanvasElement;
	text?: string;
	style?: TextStyle;
	background?: string;
	erase?: boolean;
	full?: boolean;
};

export function dimensions(source: HTMLCanvasElement): Rect {
	return { x: 0, y: 0, width: source.width, height: source.height };
}

function context(width: number, height: number) {
	const canvas = document.createElement('canvas');
	canvas.width = width;
	canvas.height = height;
	const ctx = canvas.getContext('2d');
	if (!ctx) throw new Error('No drawing surface available.');
	return ctx;
}

export function crop(source: HTMLCanvasElement, box: Rect) {
	const ctx = context(box.width, box.height);
	ctx.drawImage(source, -box.x, -box.y);
	return ctx.canvas;
}

export function bitmapLayer(
	source: HTMLCanvasElement,
	name: string,
	box?: Rect,
	mask?: HTMLCanvasElement | null
): Layer {
	return {
		name,
		visible: true,
		opacity: 100,
		box: box ?? dimensions(source),
		bitmap: box ? crop(source, box) : source,
		full: !box,
		mask: box && mask ? crop(mask, box) : undefined
	};
}

// A mask selects replacement pixels, including pixels whose new alpha is zero.
// Ordinary source-over drawing would fail to erase transparent cutouts.
function composite(ctx: CanvasRenderingContext2D, patch: HTMLCanvasElement, layer: Layer) {
	const { x, y, width, height } = layer.box;
	const opacity = layer.opacity / 100;
	if (!layer.mask && opacity === 1) {
		ctx.clearRect(x, y, width, height);
		ctx.drawImage(patch, x, y);
		return;
	}
	const target = ctx.getImageData(x, y, width, height);
	const pixels = target.data;
	const incoming = patch.getContext('2d')!.getImageData(0, 0, width, height).data;
	const mask = layer.mask?.getContext('2d')!.getImageData(0, 0, width, height).data;
	for (let i = 0; i < pixels.length; i += 4) {
		const ratio = opacity * (mask ? mask[i + 3] / 255 : 1);
		if (!ratio) continue;
		const a = pixels[i + 3] * (1 - ratio),
			b = incoming[i + 3] * ratio;
		for (let j = 0; j < 3; j++)
			pixels[i + j] = a + b ? (pixels[i + j] * a + incoming[i + j] * b) / (a + b) : 0;
		pixels[i + 3] = a + b;
	}
	ctx.putImageData(target, x, y);
}

function textPatch(source: HTMLCanvasElement, layer: Layer) {
	const { x, y, width, height } = layer.box;
	// Include adjacent pixels for background estimation. Large pages do not
	// need a second full-size canvas for every line of live text.
	const margin = 2;
	const area = { x: Math.max(x - margin, 0), y: Math.max(y - margin, 0), width: 0, height: 0 };
	area.width = Math.min(source.width, x + width + margin) - area.x;
	area.height = Math.min(source.height, y + height + margin) - area.y;
	const local = crop(source, area);
	const box = { x: x - area.x, y: y - area.y, width, height };
	const bg = layer.bitmap ? context(area.width, area.height) : undefined;
	bg?.drawImage(layer.bitmap!, box.x, box.y);
	const rendered = paintEdit(local, box, {
		kind: layer.erase ? 'erase' : 'text',
		style: layer.style ?? {
			family: 'Arial',
			size: 20,
			bold: false,
			italic: false,
			color: '#000000',
			align: 'center'
		},
		text: layer.text ?? '',
		background: layer.background,
		cleaned: bg?.canvas
	});
	return crop(rendered, box);
}

export function compose(base: HTMLCanvasElement, layers: Layer[]) {
	if (!layers.length) return base;
	let ctx = context(base.width, base.height);
	ctx.drawImage(base, 0, 0);
	for (const layer of layers) {
		if (!layer.visible || !layer.opacity) continue;
		const { x, y, width, height } = layer.box;
		if (layer.full && layer.bitmap) {
			ctx = context(width, height);
			ctx.drawImage(layer.bitmap, 0, 0);
			continue;
		}
		if (x < 0 || y < 0 || x + width > ctx.canvas.width || y + height > ctx.canvas.height) continue;
		const patch = layer.erase || layer.style ? textPatch(ctx.canvas, layer) : layer.bitmap;
		if (patch) composite(ctx, patch, layer);
	}
	return ctx.canvas;
}

export function layerFits(layers: Layer[], base: HTMLCanvasElement) {
	let w = base.width,
		h = base.height;
	for (const l of layers) {
		if (!l.visible) continue;
		const b = l.box;
		if (l.full) {
			w = b.width;
			h = b.height;
		} else if (b.x < 0 || b.y < 0 || b.x + b.width > w || b.y + b.height > h) return false;
	}
	return true;
}
