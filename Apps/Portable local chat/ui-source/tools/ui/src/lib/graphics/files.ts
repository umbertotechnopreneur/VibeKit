import { MAX_IMAGE_BYTES } from './image-media';

const MAX_SIDE = 8192;
const MAX_PIXELS = 40_000_000;

export function requireCanvasSize(width: number, height: number) {
	if (width < 1 || height < 1)
		throw new Error('The image has no visible area.');
	if (width > MAX_SIDE || height > MAX_SIDE || width * height > MAX_PIXELS)
		throw new Error('Choose an image up to 40 megapixels and 8192 pixels per side.');
}

export async function loadGraphic(file: File): Promise<{ canvas: HTMLCanvasElement }> {
	if (!file.size || file.size > MAX_IMAGE_BYTES)
		throw new Error('Choose a non-empty image up to 100 MiB.');

	// File-picker MIME types can be inaccurate. Identify the supported formats by signature.
	const header = String.fromCharCode(...new Uint8Array(await file.slice(0, 12).arrayBuffer()));
	if (!header.startsWith('\x89PNG\r\n\x1a\n') &&
		!header.startsWith('\xff\xd8\xff') &&
		!(header.startsWith('RIFF') && header.slice(8, 12) === 'WEBP')) {
		throw new Error('Choose a PNG, JPEG or WebP image.');
	}

	const image = new Image();
	const url = URL.createObjectURL(file);
	try {
		await new Promise<void>((resolve, reject) => {
			image.onload = () => resolve();
			image.onerror = () => reject(new Error('The browser could not read this image.'));
			image.src = url;
		});

		requireCanvasSize(image.naturalWidth, image.naturalHeight);
		const canvas = document.createElement('canvas');
		canvas.width = image.naturalWidth;
		canvas.height = image.naturalHeight;
		const context = canvas.getContext('2d');
		if (!context)
			throw new Error('The browser could not create an editing canvas. Try a smaller image.');
		context.drawImage(image, 0, 0);
		return { canvas };
	} finally {
		URL.revokeObjectURL(url);
	}
}

export async function exportGraphic(canvas: HTMLCanvasElement): Promise<Blob> {
	requireCanvasSize(canvas.width, canvas.height);
	return new Promise((resolve, reject) => {
		canvas.toBlob((blob) => {
			if (blob) resolve(blob);
			else reject(new Error('The browser could not export this PNG. Try a smaller image.'));
		}, 'image/png');
	});
}
