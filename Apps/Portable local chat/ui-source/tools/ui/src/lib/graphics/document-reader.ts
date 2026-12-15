import type { Rect } from './precision';

// Send only the requested pixels. Cap the visual token budget for a local 4K context.
export function documentPreview(source: HTMLCanvasElement, box: Rect | null, detailed = false, maxSide = detailed ? 2048 : 1536) {
	const x = box ? Math.max(0, Math.floor(box.x)) : 0;
	const y = box ? Math.max(0, Math.floor(box.y)) : 0;
	const width = box ? Math.min(source.width, Math.ceil(box.x + box.width)) - x : source.width;
	const height = box ? Math.min(source.height, Math.ceil(box.y + box.height)) - y : source.height;
	if (!(width > 0 && height > 0)) throw new Error('Select an area inside the image.');
	const scale = Math.min(
		1,
		maxSide / Math.max(width, height),
		Math.sqrt((detailed ? 2_400_000 : 1_200_000) / (width * height))
	);
	const canvas = document.createElement('canvas');
	canvas.width = Math.max(1, Math.round(width * scale));
	canvas.height = Math.max(1, Math.round(height * scale));
	const ctx = canvas.getContext('2d');
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	ctx.fillStyle = '#ffffff';
	ctx.fillRect(0, 0, canvas.width, canvas.height);
	ctx.imageSmoothingQuality = 'high';
	ctx.drawImage(source, x, y, width, height, 0, 0, canvas.width, canvas.height);
	try {
		return canvas.toDataURL('image/png');
	} finally {
		canvas.width = canvas.height = 0;
	}
}
