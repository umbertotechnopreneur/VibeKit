import type { Layer } from './layers';
import { fontFamilies, type Rect, type TextStyle } from './precision';

/**
 * Private working file: contains original pixels, hidden layers, obscured content and
 * editable text. A project is never a redacted copy. Use flattened output for sharing.
 *
 * Version 1 stores a fixed signature, a UTF-8 JSON manifest and lossless PNGs in order:
 * base, then each layer's optional bitmap and mask. Every part after the signature is
 * prefixed with its byte count as a little-endian uint32. No URLs or executable content.
 */
const signature = new TextEncoder().encode('PNGSTUDIO1\n');
const maxFile = 512 * 1024 * 1024;
const maxHeader = 1024 * 1024;
const maxLayers = 40;
const maxLayerPixels = 96_000_000;
const maxSide = 8192;
const invalid = 'Invalid or incomplete .pngstudio project.';

type StoredLayer = Omit<Layer, 'bitmap' | 'mask'> & { bitmap: boolean; mask: boolean };
type Manifest = { width: number; height: number; layers: StoredLayer[] };

function requireValid(condition: unknown, message = invalid): asserts condition {
	if (!condition) throw new Error(message);
}

function object(value: unknown): Record<string, unknown> {
	requireValid(value !== null && typeof value === 'object' && !Array.isArray(value));
	return value as Record<string, unknown>;
}

function numberIn(value: unknown, min: number, max: number): number {
	requireValid(typeof value === 'number' && Number.isFinite(value) && value >= min && value <= max);
	return value;
}

function coordinate(value: unknown, min = 0) {
	const n = numberIn(value, min, maxSide);
	requireValid(Number.isInteger(n));
	return n;
}

function size(raw: Record<string, unknown>) {
	const width = coordinate(raw.width, 1);
	const height = coordinate(raw.height, 1);
	requireValid(width * height <= 40_000_000, 'Each project image must be at most 40 megapixels.');
	return { width, height };
}

function color(value: unknown) {
	requireValid(typeof value === 'string' && /^#[\da-f]{6}$/i.test(value));
	return value;
}

function style(value: unknown): TextStyle {
	const raw = object(value);
	const { family, align, bold, italic } = raw;
	requireValid(
		typeof family === 'string' && fontFamilies.includes(family),
		'The project uses a font that is unavailable on this PC.'
	);
	requireValid(align === 'left' || align === 'center' || align === 'right');
	requireValid(typeof bold === 'boolean' && typeof italic === 'boolean');
	return {
		family,
		align,
		bold,
		italic,
		color: color(raw.color),
		size: numberIn(raw.size, 1, maxSide),
		...(raw.weight !== undefined && { weight: numberIn(raw.weight, 1, 1000) }),
		...(raw.letterSpacing !== undefined && {
			letterSpacing: numberIn(raw.letterSpacing, -maxSide, maxSide)
		})
	};
}

function layer(value: unknown): StoredLayer {
	const raw = object(value);
	const { name, visible, bitmap, mask, full, erase, text, background } = raw;
	requireValid(
		typeof name === 'string' && name.trim() && name.length <= 80,
		'Use a layer name of 1 to 80 characters.'
	);
	requireValid(
		typeof visible === 'boolean' && typeof bitmap === 'boolean' && typeof mask === 'boolean'
	);
	requireValid(full === undefined || typeof full === 'boolean');
	requireValid(erase === undefined || typeof erase === 'boolean');
	const bounds = object(raw.box);
	const box: Rect = { x: coordinate(bounds.x), y: coordinate(bounds.y), ...size(bounds) };
	requireValid(box.x + box.width <= maxSide && box.y + box.height <= maxSide);
	const saved: StoredLayer = {
		name,
		visible,
		bitmap,
		mask,
		box,
		opacity: numberIn(raw.opacity, 0, 100)
	};
	if (full) {
		requireValid(bitmap && !mask && !erase && !box.x && !box.y);
		saved.full = true;
	}
	if (erase) {
		saved.erase = true;
	} else if (text !== undefined || raw.style !== undefined) {
		requireValid(!full && typeof text === 'string' && text.length <= 500);
		saved.text = text;
		saved.style = style(raw.style);
	} else {
		requireValid(bitmap);
	}
	if (background !== undefined) {
		saved.background =
			background === 'transparent' || background === 'original' ? background : color(background);
	}
	return saved;
}

// Check all dimensions and layer bounds before allocating any decoded image.
function manifest(value: unknown): Manifest {
	const raw = object(value);
	const base = size(raw);
	requireValid(
		Array.isArray(raw.layers) && raw.layers.length <= maxLayers,
		'Projects support up to 40 layers.'
	);
	const layers = raw.layers.map(layer);
	let frame = base;
	let pixels = 0;
	for (const entry of layers) {
		const { x, y, width, height } = entry.box;
		pixels += width * height * (Number(entry.bitmap) + Number(entry.mask));
		requireValid(
			pixels <= maxLayerPixels,
			'The layer stack exceeds 96 megapixels. Remove unused bitmaps or masks.'
		);
		if (!entry.visible || !entry.opacity) continue;
		if (entry.full) frame = entry.box;
		else {
			requireValid(
				x + width <= frame.width && y + height <= frame.height,
				'A visible layer extends beyond the current canvas. Move or hide it before saving.'
			);
		}
	}
	return { ...base, layers };
}

function prefix(length: number) {
	const data = new Uint8Array(4);
	new DataView(data.buffer).setUint32(0, length, true);
	return data;
}

type Size = { width: number; height: number };

export async function encodeProject(base: HTMLCanvasElement, layers: Layer[]): Promise<Blob> {
	const info = manifest({
		width: base.width,
		height: base.height,
		layers: layers.map((entry) => ({
			...entry,
			bitmap: entry.bitmap !== undefined,
			mask: entry.mask !== undefined
		}))
	});
	const header = new TextEncoder().encode(JSON.stringify(info));
	requireValid(header.length <= maxHeader);
	const parts: BlobPart[] = [signature, prefix(header.length), header];
	let bytes = signature.length + 4 + header.length;

	async function append(canvas: HTMLCanvasElement, expected: Size) {
		requireValid(
			canvas.width === expected.width && canvas.height === expected.height,
			'A layer bitmap or mask has the wrong size.'
		);
		const png = await new Promise<Blob>((resolve, reject) => {
			canvas.toBlob((blob) => {
				if (blob) resolve(blob);
				else reject(new Error('Unable to encode a project image.'));
			}, 'image/png');
		});
		bytes += 4 + png.size;
		requireValid(bytes <= maxFile, 'The project exceeds 512 MiB. Remove unused layers.');
		parts.push(prefix(png.size), png);
	}

	await append(base, info);
	for (const [i, entry] of info.layers.entries()) {
		if (entry.bitmap) await append(layers[i].bitmap!, entry.box);
		if (entry.mask) await append(layers[i].mask!, entry.box);
	}
	return new Blob(parts, { type: 'application/octet-stream' });
}

async function decodeImage(part: Blob, expected: Size): Promise<HTMLCanvasElement> {
	// PNG dimensions are available before invoking the browser decoder. A project
	// cannot bypass the pixel budget by declaring a small image in its manifest.
	requireValid(part.size >= 33);
	const png = new DataView(await part.slice(0, 24).arrayBuffer());
	requireValid(png.getUint32(0) === 0x89504e47 && png.getUint32(4) === 0x0d0a1a0a);
	requireValid(png.getUint32(8) === 13 && png.getUint32(12) === 0x49484452);
	requireValid(png.getUint32(16) === expected.width && png.getUint32(20) === expected.height);
	const bitmap = await createImageBitmap(part).catch(() => {
		throw new Error('A PNG in this project could not be decoded.');
	});
	try {
		requireValid(bitmap.width === expected.width && bitmap.height === expected.height);
		const canvas = document.createElement('canvas');
		canvas.width = expected.width;
		canvas.height = expected.height;
		const ctx = canvas.getContext('2d');
		requireValid(ctx, 'The browser could not allocate a canvas for this project.');
		ctx.drawImage(bitmap, 0, 0);
		return canvas;
	} finally {
		bitmap.close();
	}
}

export async function decodeProject(
	file: File
): Promise<{ base: HTMLCanvasElement; layers: Layer[] }> {
	requireValid(file.size <= maxFile, 'Choose a project up to 512 MiB.');
	const start = new Uint8Array(await file.slice(0, signature.length).arrayBuffer());
	requireValid(
		signature.every((byte, i) => byte === start[i]),
		'Unknown .pngstudio file or version.'
	);
	let offset = signature.length;
	async function part(limit: number, type: string) {
		requireValid(offset + 4 <= file.size);
		const length = new DataView(await file.slice(offset, offset + 4).arrayBuffer()).getUint32(
			0,
			true
		);
		offset += 4;
		requireValid(length > 0 && length <= limit && offset + length <= file.size);
		const blob = file.slice(offset, offset + length, type);
		offset += length;
		return blob;
	}

	let raw: unknown;
	try {
		const header = await part(maxHeader, 'application/json');
		raw = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(await header.arrayBuffer()));
	} catch {
		throw new Error(invalid);
	}
	const info = manifest(raw);
	const base = await decodeImage(await part(maxFile, 'image/png'), info);
	const layers: Layer[] = [];
	for (const { bitmap, mask, ...entry } of info.layers) {
		const item: Layer = entry;
		if (bitmap) item.bitmap = await decodeImage(await part(maxFile, 'image/png'), entry.box);
		if (mask) item.mask = await decodeImage(await part(maxFile, 'image/png'), entry.box);
		layers.push(item);
	}
	requireValid(offset === file.size);
	return { base, layers };
}
