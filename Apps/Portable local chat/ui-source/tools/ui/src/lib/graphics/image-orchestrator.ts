import { AttachmentType, MessageRole } from '$lib/enums';
import type { DatabaseMessage } from '$lib/types';
import { editImage } from './image-edit';
import { ImageJobCleanupError, sdxlSelected } from './engines';
import { runImageGenerationTool } from './image-generation';
import { imageContext, ImageQuestion, planImageRequest } from './image-request';
import { report } from './progress';

type ImageReply = Awaited<ReturnType<typeof editImage>>;

export async function orchestrateImageTurn(
	messages: DatabaseMessage[],
	model: string,
	signal: AbortSignal
): Promise<ImageReply | null> {
	const last = messages.at(-1);
	if (last?.role !== MessageRole.USER || last.isSynthetic) return null;

	const context = imageContext(messages);
	if (!context) return null;

	const options = context.imageGeneration;
	const explicit = options !== undefined;
	const attachments = last.extra ?? [];
	if (explicit && (attachments.length > 1 || attachments.some(file => file.type !== AttachmentType.IMAGE))) {
		return { content: 'Attach one PNG, JPEG or WebP for Image Gen.', imageEdit: 'failed' };
	}

	let italian = true;
	let planning = true;
	try {
		report(signal, 'Analyzing the image request', 'Local chat model');
		const sdxl = await sdxlSelected(signal);
		const planningSignal = AbortSignal.any([signal, AbortSignal.timeout(60000)]);
		const plan = await planImageRequest(context, model, planningSignal, sdxl);
		signal.throwIfAborted();
		if (!plan) return null;
		planning = false;
		italian = plan.italian;

		switch (plan.mode) {
			case 'generate_image':
			case 'transform_image': {
				if (!sdxl) {
					return {
						content: italian
							? 'Seleziona Stable Diffusion XL in Setup → Creative models nel launcher, poi riavvia la chat.'
							: 'Choose Stable Diffusion XL under Setup → Creative models in the launcher, then restart the chat.',
						imageEdit: 'failed'
					};
				}
				if (plan.mode === 'generate_image') {
					return await runImageGenerationTool({ name: plan.mode, prompt: plan.prompt, italian }, signal);
				}
				const source = context.images[plan.source];
				if (!source) throw new ImageQuestion(italian ? 'Quale foto vuoi trasformare?' : 'Which photo would you like to transform?');
				return await runImageGenerationTool({
					name: plan.mode, source, prompt: plan.prompt, strength: options?.strength, italian
				}, signal);
			}
			case 'clarify':
			case 'edit':
			case 'inspect':
				return await editImage(context, plan, model, signal, content => report(signal, content));
		}
	} catch (error) {
		if (error instanceof ImageJobCleanupError)
			return { content: error.message, imageEdit: 'failed' };
		if (signal.aborted) {
			return { content: italian ? 'Operazione interrotta.' : 'Image operation stopped.', imageEdit: 'failed' };
		}
		if (error instanceof ImageQuestion) {
			return { content: error.message, imageEdit: 'clarification', imageSource: error.source };
		}
		if (planning && !explicit && !context.hasNewImage && !context.pending) return null;
		const fallback = italian ? 'Non riesco a elaborare la richiesta per l’immagine.' : 'Could not process the image request.';
		return {
			content: error instanceof Error && !(error instanceof TypeError) ? error.message : fallback,
			imageEdit: 'failed'
		};
	}
}
