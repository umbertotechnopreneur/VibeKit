import { AttachmentType, MessageRole } from '$lib/enums';
import { DatabaseService } from '$lib/services/database.service';
import type { DatabaseMessage } from '$lib/types';
import type { ImageJobRecord } from '$lib/types/chat';
import { convertToGrayscale, requestsOnlyGrayscale } from './image-adjustment';
import { editImage } from './image-edit';
import { sdxlSelected } from './engines';
import { acknowledgeImage, cancelImage, ImageCancellationUnconfirmed, ImageJobCleanupError, ImageRecoveryPending } from './image-jobs';
import { prepareGeneration, receiveGeneration, startGeneration, type ImageTarget } from './image-generation';
import { imageContext, ImageQuestion, planImageRequest } from './image-request';
import { report } from './progress';

type ImageReply = Pick<DatabaseMessage, 'content' | 'extra' | 'imageEdit' | 'imageSource' | 'imageReview' | 'imageRecipe'>;
// null is reserved for ordinary chat. A missing reply means the original message
// was deleted or another tab has already committed it.
type Handled = { reply?: ImageReply };

function failure(error: unknown, italian: boolean, signal: AbortSignal): ImageReply {
	if (error instanceof ImageJobCleanupError)
		return { content: error.message, imageEdit: 'failed' };
	if (signal.aborted || error instanceof DOMException && error.name === 'AbortError')
		return { content: italian ? 'Operazione interrotta.' : 'Image operation stopped.', imageEdit: 'cancelled' };
	if (error instanceof ImageQuestion)
		return { content: error.message, imageEdit: 'clarification', imageSource: error.source };
	const fallback = italian ? 'Non riesco a elaborare la richiesta per l’immagine.' : 'Could not process the image request.';
	return {
		content: error instanceof Error && !(error instanceof TypeError) ? error.message : fallback,
		imageEdit: 'failed'
	};
}

const pendingStops = new Map<string, Promise<Handled>>();

function stopSubmittedImage(job: ImageJobRecord): Promise<Handled> {
	const pending = pendingStops.get(job.id);
	if (pending) return pending;
	const stop = (async () => {
		let reply: ImageReply = {
			content: job.italian ? 'Operazione interrotta.' : 'Image operation stopped.',
			imageEdit: 'cancelled'
		};
		try {
			await cancelImage(job.id);
		} catch (error) {
			if (error instanceof ImageCancellationUnconfirmed && Date.now() - job.createdAt < 46 * 60_000) {
				const content = job.italian
					? 'Annullamento non confermato. Riapri la chat per riprovare.'
					: 'Cancellation unconfirmed. Reopen the chat to retry.';
				return { reply: { content, imageEdit: 'failed' } };
			}
			reply = { content: error instanceof Error ? error.message : 'Image cancellation failed.',
				imageEdit: 'failed' };
		}
		const saved = await DatabaseService.commitImageJob(job.id, reply, true);
		if (saved && reply.imageEdit === 'failed') void acknowledgeImage(job.id);
		return saved ? { reply } : {};
	})().finally(() => pendingStops.delete(job.id));
	pendingStops.set(job.id, stop);
	return stop;
}

export async function stopImageTurn(convId: string, messageId: string): Promise<Handled | undefined> {
	const job = await DatabaseService.requestImageCancellation(convId, messageId);
	return job ? stopSubmittedImage(job) : undefined;
}

async function deliver(
	job: ImageJobRecord, signal: AbortSignal, render: () => Promise<ImageReply>, hasReceipt = () => true
): Promise<Handled> {
	let reply: ImageReply;
	try {
		reply = await render();
		signal.throwIfAborted();
	} catch (error) {
		if (!hasReceipt()) {
			const reply = failure(error, job.italian, signal);
			await DatabaseService.updateMessage(job.messageId, reply);
			return { reply };
		}
		if (signal.aborted) return await stopImageTurn(job.convId, job.messageId) ?? {};
		if (error instanceof ImageRecoveryPending && Date.now() - job.createdAt < 46 * 60_000) {
			// Leave both the placeholder and receipt intact for the next connection.
			return { reply: failure(error, job.italian, signal) };
		}
		reply = failure(error, job.italian, signal);
	}
	report(signal, 'Saving the image reply');
	// A rejected write leaves the PNG available at the worker. A Stop from a
	// different tab can claim the receipt while this tab decodes or reviews it.
	const saved = await DatabaseService.commitImageJob(job.id, reply);
	if (saved && reply.imageEdit !== 'cancelled') void acknowledgeImage(job.id);
	if (saved) return { reply };
	const receipt = (await DatabaseService.getImageJobs()).find(current => current.id === job.id);
	return receipt?.cancelRequested ? stopSubmittedImage(receipt) : {};
}

function withImageLock<T>(messageId: string, task: () => Promise<T>): Promise<T> {
	return navigator.locks ? navigator.locks.request('image:' + messageId, task) : task();
}

export function recoverImageTurn(job: ImageJobRecord, vision: boolean, signal: AbortSignal): Promise<Handled> {
	report(signal, 'Recovering image', 'SDXL');
	if (job.cancelRequested) return stopSubmittedImage(job);
	return withImageLock(job.messageId, async () => {
		const receipt = (await DatabaseService.getImageJobs()).find(current => current.id === job.id);
		if (!receipt) return {};
		if (receipt.cancelRequested) return stopSubmittedImage(receipt);
		return deliver(receipt, signal, async () => {
			// The source is optional for the visual comparison. Its absence must not
			// cause a pending render to be acknowledged without retrieving the PNG.
			const messages = job.sourceId
				? await DatabaseService.getMessagePath(job.convId, job.messageId).catch(() => [])
				: [];
			const source = messages.flatMap(message => message.extra ?? [])
				.find(file => file.type === AttachmentType.IMAGE && file.imageId === job.sourceId);
			return receiveGeneration(job, signal, vision, 'SDXL', source?.type === AttachmentType.IMAGE ? source : undefined);
		});
	});
}

export async function orchestrateImageTurn(
	messages: DatabaseMessage[], target: ImageTarget, signal: AbortSignal
): Promise<Handled | null> {
	const last = messages.at(-1);
	if (last?.role !== MessageRole.USER || last.isSynthetic) return null;
	const context = imageContext(messages);
	if (!context) return null;
	const { model, messageId } = target;
	const attachments = last.extra ?? [];
	let italian = true;
	let reply: ImageReply;
	try {
		if (context.imageGeneration && (attachments.length > 1 || attachments.some(file => file.type !== AttachmentType.IMAGE)))
			throw new Error('Attach one PNG, JPEG or WebP for Image Gen.');
		report(signal, 'Analyzing the image request', 'Local chat model');
		const sdxl = await sdxlSelected(signal);
		const plan = await planImageRequest(context, model, signal, sdxl);
		signal.throwIfAborted();
		if (!plan) return null;
		italian = plan.italian;
		if (plan.mode === 'generate_image' || plan.mode === 'transform_image') {
			let source = plan.mode === 'transform_image' ? context.images[plan.source] : undefined;
			const options = context.imageGeneration;
			if (source && requestsOnlyGrayscale(plan.instruction) && !options?.maxSide &&
				(!options?.aspect || options.aspect === 'auto')) {
				reply = await convertToGrayscale(source, italian, signal);
				await DatabaseService.updateMessage(messageId, reply);
				return { reply };
			}
			if (!sdxl) throw new Error(italian
				? 'Seleziona Stable Diffusion XL in Setup → Creative models nel launcher, poi riavvia la chat.'
				: 'Choose Stable Diffusion XL under Setup → Creative models in the launcher, then restart the chat.');
			if (plan.mode === 'transform_image' && !source)
				throw new ImageQuestion(italian ? 'Quale foto vuoi trasformare?' : 'Which photo would you like to transform?');
			if (source && !source.imageId) {
				const owner = messages.find(message => message.extra?.includes(source!));
				if (owner) {
					const imageId = await DatabaseService.archiveImageReference(
						target.convId, owner.id, owner.extra!.indexOf(source), source
					);
					if (!imageId) throw new Error(italian
						? 'La foto di riferimento è cambiata. Selezionala di nuovo.'
						: 'The reference photo changed. Select it again.');
					source = { ...source, imageId };
				}
			}
			const reuse = context.imageGeneration?.seed !== undefined && messages.some(message => {
				const previous = message.imageRecipe;
				return message.imageEdit === 'result' && previous?.modelId === 'sdxl' &&
					previous.seed === context.imageGeneration?.seed && previous.sourceId === source?.imageId &&
					previous.prompt === plan.instruction;
			});
			const prepared = await prepareGeneration(plan, target, source, context.imageGeneration, signal, reuse);
			// Return the promise without catching persistence errors as planning failures.
			// The store must keep the original placeholder untouched for recovery.
			return withImageLock(messageId, async () => {
				const { job } = prepared;
				let saved = false;
				return deliver(job, signal, () => startGeneration(prepared, signal, async () => {
					job.createdAt = Date.now();
					await DatabaseService.saveImageJob(job);
					saved = true;
				}), () => saved);
			});
		}
		reply = await editImage(context, plan, model, signal, content => report(signal, content));
	} catch (error) {
		reply = failure(error, italian, signal);
	}
	await DatabaseService.updateMessage(messageId, reply);
	return { reply };
}
