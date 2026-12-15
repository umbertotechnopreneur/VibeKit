import { AttachmentType } from '$lib/enums';
import type { DatabaseMessage, DatabaseMessageExtraImageFile } from '$lib/types';

export const MAX_IMAGE_BYTES = 100 * 1024 * 1024;
const maxImageDataUrlLength = 32 + 4 * Math.ceil(MAX_IMAGE_BYTES / 3);
const inlineImage = /^data:image\/(?:png|jpeg|webp);base64,/i;

export type ProducedImageReply = Pick<DatabaseMessage, 'content' | 'extra' | 'imageEdit' | 'imageReview' | 'imageRecipe'>;

export async function readImageAttachment(
	attachment: DatabaseMessageExtraImageFile | undefined, italian: boolean, signal: AbortSignal
): Promise<File> {
	const url = attachment?.type === AttachmentType.IMAGE ? attachment.base64Url : undefined;
	const invalid = () => new Error(italian
		? 'Allega un PNG, JPEG o WebP fino a 100 MiB.'
		: 'Attach a PNG, JPEG or WebP up to 100 MiB.');
	// Saved or imported messages may contain arbitrary URLs. Read only inline image data.
	if (typeof url !== 'string' || url.length > maxImageDataUrlLength || !inlineImage.test(url))
		throw invalid();
	signal.throwIfAborted();
	const response = await fetch(url, { signal });
	const blob = await response.blob();
	if (!response.ok || !blob.size || blob.size > MAX_IMAGE_BYTES) throw invalid();
	return new File([blob], attachment!.name, { type: blob.type });
}

export async function imageResult(
	png: Blob, content: string, italian: boolean, signal: AbortSignal, imageReview = false
): Promise<ProducedImageReply> {
	signal.throwIfAborted();
	if (png.size > MAX_IMAGE_BYTES) {
		throw new Error(italian
			? 'Il PNG supera 100 MiB. Usa un’immagine più piccola.'
			: 'The PNG exceeds 100 MiB. Try a smaller image.');
	}
	const base64Url = await new Promise<string>((resolve, reject) => {
		const reader = new FileReader();
		const cancel = () => reader.abort();
		reader.onload = () => {
			if (typeof reader.result === 'string' && reader.result.startsWith('data:image/png;base64,'))
				resolve(reader.result);
			else reject(new Error(italian ? 'Non riesco a preparare il PNG.' : 'Could not prepare the PNG.'));
		};
		reader.onerror = () => reject(reader.error);
		reader.onabort = () => reject(signal.reason);
		reader.onloadend = () => signal.removeEventListener('abort', cancel);
		signal.addEventListener('abort', cancel, { once: true });
		try {
			reader.readAsDataURL(png);
		} catch (error) {
			signal.removeEventListener('abort', cancel);
			reject(error);
		}
	});
	signal.throwIfAborted();
	return {
		content, imageEdit: 'result', imageReview,
		extra: [{ type: AttachmentType.IMAGE, base64Url, size: png.size, name: italian ? 'immagine.png' : 'image.png' }]
	};
}
