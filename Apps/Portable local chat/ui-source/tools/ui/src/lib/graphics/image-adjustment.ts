import type { DatabaseMessageExtraImageFile } from '$lib/types';
import { exportGraphic, loadGraphic } from './files';
import { imageResult, readImageAttachment } from './image-media';
import { report } from './progress';

export function requestsOnlyGrayscale(text: string): boolean {
	const request = text.trim().replace(/[.!?]+$/, '').trim();
	return /^(?:(?:ora|adesso)\s+)?(?:mettil[ao]|rendil[ao]|converti(?:l[ao])?|trasforma(?:l[ao])?|passa(?:l[ao])?)(?:\s+(?:(?:questa|la)\s+)?(?:foto|immagine))?\s+in\s+(?:bianco e nero|scala di grigi)$/i.test(request) ||
		/^(?:make|turn|convert)\s+(?:it|this|the\s+(?:photo|image))\s+(?:to\s+|into\s+)?(?:black and white|grayscale|greyscale)$/i.test(request);
}

export async function convertToGrayscale(image: DatabaseMessageExtraImageFile, italian: boolean, signal: AbortSignal) {
	report(signal, italian ? 'Converto in scala di grigi' : 'Converting to grayscale', 'Canvas');
	const file = await readImageAttachment(image, italian, signal);
	const { canvas } = await loadGraphic(file);
	try {
		const ctx = canvas.getContext('2d');
		if (!ctx) throw new Error('Canvas 2D is unavailable.');
		for (let top = 0; top < canvas.height; top += 128) {
			signal.throwIfAborted();
			const strip = ctx.getImageData(0, top, canvas.width, Math.min(128, canvas.height - top));
			const pixels = strip.data;
			for (let offset = 0; offset < pixels.length; offset += 4) {
				const gray = (54 * pixels[offset] + 183 * pixels[offset + 1] + 19 * pixels[offset + 2] + 128) >> 8;
				pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = gray;
			}
			ctx.putImageData(strip, 0, top);
			if (top + 128 < canvas.height) await new Promise<void>(resolve => setTimeout(resolve, 0));
		}
		return await imageResult(await exportGraphic(canvas),
			italian ? 'Immagine convertita in bianco e nero.' : 'Image converted to black and white.', italian, signal);
	} finally {
		canvas.width = canvas.height = 0;
	}
}
