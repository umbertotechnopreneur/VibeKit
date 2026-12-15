import { AttachmentType } from '$lib/enums';
import type { DatabaseMessageExtraImageFile } from '$lib/types';
import type { ImageGenerationOptions, ImageJobRecord } from '$lib/types/chat';
import { prepareRender } from './engines';
import { exportGraphic, loadGraphic } from './files';
import { submitImage, waitForImage, type RenderedImage } from './image-jobs';
import { withImageRuntime } from '$lib/services/model-runtime';
import { imageResult, readImageAttachment, type ProducedImageReply } from './image-media';
import { composeScene, reviewImage, scenePreview } from './image-quality';
import type { CreativeImagePlan } from './image-request';
import { report } from './progress';

export type ImageTarget = { convId: string; messageId: string; model: string; vision: boolean };

export async function prepareGeneration(
	plan: CreativeImagePlan, target: ImageTarget, attachment: DatabaseMessageExtraImageFile | undefined,
	options: ImageGenerationOptions | undefined, signal: AbortSignal, reusePrompt = false
) {
	const { model, convId, messageId, vision } = target;
	const { italian, instruction } = plan;
	const aspect = options?.aspect && options.aspect !== 'auto' ? options.aspect : plan.aspect ?? 'auto';
	const seed = options?.seed;
	const strength = attachment ? options?.strength : undefined;
	if (seed !== undefined && (!Number.isInteger(seed) || seed < 0 || seed > 2147483647))
		throw new Error('Use a whole-number seed from 0 to 2147483647.');
	if (strength !== undefined && (!Number.isFinite(strength) || strength < 0.15 || strength > 0.85))
		throw new Error('Set creativity between 15% and 85%.');
	let source: HTMLCanvasElement | undefined;
	try {
		if (attachment) {
			report(signal, italian ? 'Leggo la foto' : 'Reading the photo');
			source = (await loadGraphic(await readImageAttachment(attachment, italian, signal))).canvas;
			signal.throwIfAborted();
		}
		const preview = source && vision ? scenePreview(source) : undefined;
		const prompt = reusePrompt ? instruction : await composeScene(instruction, model, italian, signal, preview);
		const { body, detail } = await prepareRender(prompt, source, signal, null,
			{ aspect, strength, seed, maxSide: options?.maxSide }, true);
		signal.throwIfAborted();
		const job: ImageJobRecord = {
			id: crypto.randomUUID().replaceAll('-', ''), createdAt: Date.now(), kind: plan.mode,
			convId, messageId, model, italian, instruction, prompt, aspect, sourceId: attachment?.imageId
		};
		return { job, body, detail, vision, preview };
	} finally {
		if (source) source.width = source.height = 0;
	}
}

export async function startGeneration(
	prepared: Awaited<ReturnType<typeof prepareGeneration>>, signal: AbortSignal, admit: () => Promise<void>
) {
	const { job, body, detail, vision, preview } = prepared;
	const rendered = await withImageRuntime(signal, async () => {
		await admit();
		await submitImage(job.id, body, signal);
		return waitForImage(job.id, signal, detail);
	}, body.maxSide);
	return receiveGeneration(job, signal, vision, detail, undefined, preview, rendered);
}

async function archivedPreview(attachment: DatabaseMessageExtraImageFile, signal: AbortSignal) {
	const { canvas } = await loadGraphic(await readImageAttachment(attachment, false, signal));
	try { return scenePreview(canvas); }
	finally { canvas.width = canvas.height = 0; }
}

export async function receiveGeneration(
	job: ImageJobRecord, signal: AbortSignal, vision: boolean, detail: string,
	previous?: DatabaseMessageExtraImageFile, preview?: string, rendered?: RenderedImage
): Promise<ProducedImageReply> {
	const { url, recipe } = rendered ?? await waitForImage(job.id, signal, detail);
	const { italian, model, kind, instruction } = job;
	if (!recipe || recipe.modelId !== 'sdxl' || !Number.isInteger(recipe.seed) || recipe.seed < 0 ||
		!Number.isInteger(recipe.width) || !Number.isInteger(recipe.height) ||
		!Number.isInteger(recipe.steps) || !Number.isFinite(recipe.cfg) || !recipe.sampler)
		throw new Error('The image worker returned an incomplete SDXL recipe. Restart the kit.');
	report(signal, 'Reading the generated PNG');
	const image: DatabaseMessageExtraImageFile = {
		type: AttachmentType.IMAGE, name: italian ? 'immagine.png' : 'image.png', base64Url: url
	};
	// Check actual decoding before accepting a result. Keep the worker's original bytes.
	const file = await readImageAttachment(image, italian, signal);
	image.size = file.size;
	const { canvas } = await loadGraphic(file);
	let output = canvas;
	let resized: Blob | undefined;
	let issue: string | undefined;
	try {
		if (canvas.width !== (recipe.renderWidth ?? recipe.width) ||
			canvas.height !== (recipe.renderHeight ?? recipe.height))
			throw new Error('The PNG dimensions do not match the render.');
		if (canvas.width !== recipe.width || canvas.height !== recipe.height) {
			report(signal, 'Preparing the requested dimensions');
			output = document.createElement('canvas');
			output.width = recipe.width;
			output.height = recipe.height;
			const context = output.getContext('2d');
			if (!context) throw new Error('Cannot resize the image.');
			context.imageSmoothingQuality = 'high';
			context.drawImage(canvas, 0, 0, output.width, output.height);
			resized = await exportGraphic(output);
		}
		if (vision) {
			if (!preview && previous) preview = await archivedPreview(previous, signal).catch(() => undefined);
			signal.throwIfAborted();
			issue = kind === 'transform_image' && !preview
				? (italian ? 'Foto originale non disponibile per il confronto.' : 'Original unavailable for comparison.')
				: await reviewImage(preview, scenePreview(output), instruction, model, italian, signal);
		} else {
			issue = italian ? 'Verifica visiva non disponibile con questo modello.' : 'Visual review unavailable with this model.';
		}
	} finally {
		if (output !== canvas) output.width = output.height = 0;
		canvas.width = canvas.height = 0;
	}
	signal.throwIfAborted();
	const label = kind === 'transform_image'
		? (italian ? 'Immagine trasformata con SDXL' : 'Image transformed with SDXL')
		: (italian ? 'Immagine generata con SDXL' : 'Image generated with SDXL');
	const content = issue ? label + ' · ' + issue : label;
	const result = resized ? await imageResult(resized, content, italian, signal, !!issue) : {
		content, imageEdit: 'result' as const, imageReview: !!issue, extra: [image]
	};
	return {
		...result,
		imageRecipe: { ...recipe, aspect: job.aspect, sourceId: job.sourceId, prompt: job.prompt, review: issue }
	};
}
