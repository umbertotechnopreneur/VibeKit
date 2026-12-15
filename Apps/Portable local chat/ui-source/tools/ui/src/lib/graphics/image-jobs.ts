import type { ImageRecipe } from '$lib/types/chat';
import { report } from './progress';

type WorkerRecipe = Omit<ImageRecipe, 'prompt' | 'aspect' | 'sourceId' | 'review'>;
type WorkerReply = {
	id?: string;
	state?: string;
	stage?: string;
	done?: number;
	total?: number;
	image?: string;
	error?: string;
	recipe?: WorkerRecipe;
};
export type RenderedImage = { url: string; recipe?: WorkerRecipe };
export type CreativeStatus = {
	ready?: boolean;
	busy?: boolean;
	model_id?: string;
	model?: string;
	backend?: string;
	reason?: string;
	chatIdleSeconds?: number;
	budget?: {
		source?: string;
		freeMiB?: number;
		totalMiB?: number;
		ramFreeMiB?: number;
		ramTotalMiB?: number;
		commitFreeMiB?: number;
		maxVramGiB?: number;
		autoMaxSide?: number;
		reserveMiB?: number;
		reason?: string;
		blockReason?: string;
	};
};

export class ImageJobCleanupError extends Error {}
export class ImageCancellationUnconfirmed extends ImageJobCleanupError {}
export class ImageRecoveryPending extends Error {}
class TransportError extends Error {}
class ServiceError extends Error {
	constructor(readonly status: number, message: string) { super(message); }
}

// The model never gets to supply an endpoint, an ID or a filesystem path.
function endpoint() {
	const port = Number(location.port);
	if (location.hostname !== '127.0.0.1' || !port || port > 65534)
		throw new Error('Open the chat from the Portable Local Chat launcher to use the creative model.');
	return 'http://127.0.0.1:' + (port + 1);
}

function jobPath(id: string) {
	if (!/^[a-f0-9]{32}$/.test(id)) throw new Error('Invalid image job ID.');
	return '/images/' + id;
}

async function call<T>(path: string, signal: AbortSignal, timeout: number,
	method: 'GET' | 'POST' | 'DELETE' = 'GET', body?: object): Promise<T> {
	const url = endpoint() + path;
	let response: Response;
	let result: unknown;
	try {
		response = await fetch(url, {
			method, signal: AbortSignal.any([signal, AbortSignal.timeout(timeout)]),
			credentials: 'omit', cache: 'no-store', redirect: 'error',
			...(body ? { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {})
		});
		result = await response.json();
	} catch {
		signal.throwIfAborted();
		throw new TransportError('Cannot reach the image worker. Check the local launcher and the selected creative model.');
	}
	signal.throwIfAborted();
	if (!result || typeof result !== 'object' || Array.isArray(result))
		throw new TransportError('The image worker returned an invalid response.');
	if (!response.ok) {
		const reason = 'error' in result && typeof result.error === 'string' ? result.error : 'Image request failed.';
		throw new ServiceError(response.status, reason);
	}
	return result as T;
}

export function creativeStatus(signal: AbortSignal, timeout = 4000) {
	return call<CreativeStatus>('/status', signal, timeout);
}

export async function imageActivity(signal: AbortSignal): Promise<boolean> {
	const activity = await call<{ running?: boolean }>('/activity', signal, 1800);
	if (typeof activity.running !== 'boolean') throw new TransportError('Invalid activity response from the image worker.');
	return activity.running;
}

export async function submitImage(id: string, body: object, signal: AbortSignal) {
	try {
		const accepted = await call<WorkerReply>(jobPath(id), signal, 30000, 'POST', body);
		if (accepted.id !== id) throw new TransportError('Unknown job response.');
	} catch (error) {
		// A lost HTTP reply does not mean the worker failed to start. Only GET can
		// resolve uncertainty. Never submit a second render during recovery.
		if (!(error instanceof TransportError)) throw error;
		report(signal, 'Checking image submission');
	}
}

async function delay(ms: number, signal: AbortSignal) {
	signal.throwIfAborted();
	await new Promise<void>((resolve, reject) => {
		const cancel = () => { clearTimeout(timer); reject(signal.reason); };
		const timer = setTimeout(() => {
			signal.removeEventListener('abort', cancel);
			resolve();
		}, ms);
		signal.addEventListener('abort', cancel, { once: true });
	});
}

export async function waitForImage(id: string, signal: AbortSignal, detail: string): Promise<RenderedImage> {
	const path = jobPath(id);
	let samplingSteps = 0;
	let failures = 0;
	let renderDetail: string | undefined;
	const started = Date.now();
	while (true) {
		signal.throwIfAborted();
		if (Date.now() - started > 32 * 60_000)
			throw new ImageRecoveryPending('The worker has not confirmed completion. Reload the chat to retrieve the result.');
		let job: WorkerReply;
		try {
			job = await call<WorkerReply>(path, signal, 12000);
			failures = 0;
		} catch (error) {
			const unknown = error instanceof ServiceError && error.status === 404;
			if (!unknown && !(error instanceof TransportError) &&
				!(error instanceof ServiceError && error.status >= 500)) throw error;
			if (++failures > 4) {
				if (unknown) throw new Error('Image request not found or expired. No new image was submitted.');
				throw new ImageRecoveryPending('Connection to the image worker lost. Reload the chat to retrieve the result.');
			}
			report(signal, 'Reconnecting to image worker', renderDetail ?? detail, failures, 4);
			await delay(350 * 2 ** (failures - 1), signal);
			continue;
		}
		const recipe = job.recipe;
		if (!renderDetail && recipe && Number.isInteger(recipe.width) && Number.isInteger(recipe.height)) {
			const selected = [recipe.width + ' × ' + recipe.height + ' px'];
			if (recipe.backend === 'cpu') selected.push('CPU');
			else if (recipe.backend === 'cuda') selected.push('CUDA');
			if (recipe.maxVramGiB && recipe.backend === 'cuda')
				selected.push(recipe.maxVramGiB + ' GiB GPU offload budget');
			renderDetail = selected.join(' · ');
			const assignment = recipe.memoryNote ? renderDetail + ' · ' + recipe.memoryNote : renderDetail;
			report(signal, 'Image resources assigned', assignment);
		}
		if (job.stage === 'Sampling' && job.total && job.total > 0) samplingSteps = job.total;
		if (samplingSteps && (job.state === 'completed' || job.stage === 'Decoding image' || job.stage === 'Saving PNG')) {
			report(signal, 'Sampling', renderDetail ?? detail, samplingSteps, samplingSteps);
			samplingSteps = 0;
		}
		if (job.state === 'completed') {
			if (!job.image?.startsWith('data:image/png;base64,iVBORw0KGgo') || job.image.length > 12 * 1024 * 1024)
				throw new Error('Invalid PNG from the image worker.');
			return { url: job.image, recipe: job.recipe };
		}
		if (job.state === 'cancelled') throw new DOMException('Image request cancelled.', 'AbortError');
		if (job.state !== 'running') throw new Error(job.error || 'The image is unavailable or expired.');
		report(signal, job.stage || 'Running image model', renderDetail ?? detail, job.done, job.total);
		await delay(350, signal);
	}
}

export async function cancelImage(id: string) {
	let reply: WorkerReply;
	try {
		reply = await call<WorkerReply>(jobPath(id), AbortSignal.timeout(16000), 15000, 'DELETE');
	} catch (error) {
		throw new ImageCancellationUnconfirmed('The image worker did not confirm cancellation.', { cause: error });
	}
	if (reply.state === 'failed') throw new ImageJobCleanupError(reply.error || 'The image worker could not stop cleanly.');
	if (reply.state !== 'cancelled') throw new ImageCancellationUnconfirmed('The image worker did not confirm cancellation.');
}

// Failing to release a committed result must never replace it with an error.
// Worker retention is bounded even if the browser closes during this request.
export async function acknowledgeImage(id: string) {
	for (let attempt = 0; attempt < 2; attempt++) {
		try {
			const response = await call<WorkerReply>(jobPath(id) + '/ack', AbortSignal.timeout(5500), 5000, 'POST');
			if (response.state === 'released') return;
		} catch (error) {
			if (error instanceof ServiceError && error.status < 500) return;
		}
	}
}
