import type { DatabaseMessageExtraImageFile } from '$lib/types';
import { generatePng } from './engines';
import { loadGraphic } from './files';
import { imageResult, readImageAttachment, type ProducedImageReply } from './image-media';
import { report } from './progress';

export type ImageGenerationCall =
	| { name: 'generate_image'; prompt: string; italian: boolean }
	| {
			name: 'transform_image';
			prompt: string;
			source: DatabaseMessageExtraImageFile;
			strength?: number;
			italian: boolean;
	  };

export async function runImageGenerationTool(
	call: ImageGenerationCall,
	signal: AbortSignal
): Promise<ProducedImageReply> {
	const italian = call.italian;
	const prompt = typeof call.prompt === 'string' ? call.prompt.trim() : '';
	if (!prompt || prompt.includes('\0')) throw new Error(italian
		? 'Descrivi l’immagine da creare o come vuoi modificarla.'
		: 'Describe the image you want to create or how you want to change it.');
	if (prompt.length > 2000) throw new Error(italian
		? 'Accorcia la descrizione a 2.000 caratteri.'
		: 'Shorten the description to 2,000 characters.');

	const strength = call.name === 'transform_image' ? call.strength : undefined;
	if (strength !== undefined && (!Number.isFinite(strength) || strength < 0.15 || strength > 0.85))
		throw new Error(italian
			? 'Imposta la creatività tra il 15% e l’85%.'
			: 'Set creativity between 15% and 85%.');

	let source: HTMLCanvasElement | undefined;
	try {
		if (call.name === 'transform_image') {
			report(signal, italian ? 'Leggo l’immagine allegata' : 'Reading the attached image');
			source = (await loadGraphic(await readImageAttachment(call.source, italian, signal))).canvas;
			signal.throwIfAborted();
		} else if (call.name !== 'generate_image') {
			throw new Error(italian ? 'Tool immagini sconosciuto.' : 'Unknown image tool.');
		}

		const png = await generatePng(prompt, source, signal, { strength });
		const content = call.name === 'transform_image'
			? (italian ? 'Immagine trasformata con SDXL' : 'Image transformed with SDXL')
			: (italian ? 'Immagine generata con SDXL' : 'Image generated with SDXL');
		return await imageResult(png, content, italian, signal);
	} finally {
		if (source) source.width = source.height = 0;
	}
}
