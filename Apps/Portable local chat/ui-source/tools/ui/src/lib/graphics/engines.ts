import { report } from './progress';
import type { Rect } from './precision';
import { loadGraphic } from './files';

const repairSize = 512;
const pixelCount = repairSize * repairSize;

function surface(width: number, height: number) {
	const c = document.createElement('canvas');
	c.width = width;
	c.height = height;
	const ctx = c.getContext('2d');
	if (!ctx) throw new Error('No drawing surface available.');
	return ctx;
}

// A single turn processes tiles sequentially. Release the model before the
// vision review rather than keeping it resident between messages.
export class RepairSession {
	private worker?: Worker;

	acquire() {
		return this.worker ??= new Worker('./repair-worker.js', { type: 'module' });
	}

	dispose() {
		this.worker?.terminate();
		this.worker = undefined;
	}
}

export async function repair(
	source: HTMLCanvasElement,
	box: Rect,
	signal: AbortSignal,
	shape: HTMLCanvasElement | null = null,
	session?: RepairSession
) {
	// Use a local crop with context instead of shrinking the whole print document.
	report(signal, 'Preparing mask', 'Local tile · 512 × 512');
	const side = Math.max(128, Math.max(box.width, box.height) * 1.8);
	const w = Math.min(source.width, Math.round(side));
	const h = Math.min(source.height, Math.round(side));
	const x = Math.max(0, Math.min(source.width - w, Math.round(box.x + (box.width - w) / 2)));
	const y = Math.max(0, Math.min(source.height - h, Math.round(box.y + (box.height - h) / 2)));
	const ctx = surface(repairSize, repairSize);
	ctx.drawImage(source, x, y, w, h, 0, 0, repairSize, repairSize);
	const data = ctx.getImageData(0, 0, repairSize, repairSize);
	const image = new Float32Array(3 * pixelCount);
	const mask = new Float32Array(pixelCount);
	let stencil: Uint8ClampedArray | undefined;
	if (shape) {
		const sample = surface(repairSize, repairSize);
		sample.drawImage(shape, x, y, w, h, 0, 0, repairSize, repairSize);
		stencil = sample.getImageData(0, 0, repairSize, repairSize).data;
	}
	const sx = w / repairSize,
		sy = h / repairSize;
	for (let i = 0; i < pixelCount; i++) {
		const u = x + (i % repairSize) * sx;
		const v = y + Math.floor(i / repairSize) * sy;
		mask[i] = stencil
			? +(stencil[i * 4 + 3] > 0)
			: +(u + sx > box.x && v + sy > box.y && u < box.x + box.width && v < box.y + box.height);
		for (let j = 0; j < 3; j++) image[j * pixelCount + i] = data.data[i * 4 + j] / 255;
	}
	signal.throwIfAborted();
	const owner = session ?? new RepairSession();
	const worker = owner.acquire();
	let cancel: (() => void) | undefined;
	const fail =
		'Background repair is unavailable. Install LaMa under Setup → OCR and background repair.';
	try {
		const pixels = await new Promise<Uint8ClampedArray>((resolve, reject) => {
			cancel = () => reject(signal.reason);
			signal.addEventListener('abort', cancel, { once: true });
			worker.onmessage = ({ data }) => {
				if (data.stage) {
					report(signal, data.stage, 'LaMa · CPU');
					return;
				}
				if (data.error) {
					reject(new Error(fail));
				} else resolve(data.pixels);
			};
			worker.onerror = () => reject(new Error(fail));
			worker.onmessageerror = () => reject(new Error(fail));
			worker.postMessage({ image, mask }, [image.buffer, mask.buffer]);
		});
		for (let i = 0; i < pixelCount; i++) {
			for (let j = 0; j < 3; j++) data.data[i * 4 + j] = pixels[j * pixelCount + i];
			data.data[i * 4 + 3] = 255;
		}
		report(signal, 'Blending repaired area', box.width + ' × ' + box.height + ' px');
		ctx.putImageData(data, 0, 0);
		const result = surface(source.width, source.height);
		result.drawImage(source, 0, 0);
		// The surrounding pixels only provide context to the repair model.
		result.save();
		result.beginPath();
		result.rect(box.x, box.y, box.width, box.height);
		result.clip();
		result.drawImage(ctx.canvas, x, y, w, h);
		result.restore();
		return result.canvas;
	} catch (error) {
		owner.dispose();
		throw error;
	} finally {
		if (cancel) signal.removeEventListener('abort', cancel);
		worker.onmessage = worker.onerror = worker.onmessageerror = null;
		if (!session) owner.dispose();
		ctx.canvas.width = ctx.canvas.height = 0;
	}
}

// The optional companion only accepts our local chat origin, never a URL from a prompt.
function endpoint() {
	const port = Number(location.port);
	if (location.hostname !== '127.0.0.1' || !port || port > 65534)
		throw new Error('Open the chat from the Portable Local Chat launcher to use the creative model.');
	return 'http://127.0.0.1:' + (port + 1);
}

type CreativeStatus = {
	ready?: boolean;
	busy?: boolean;
	model_id?: string;
	model?: string;
	backend?: string;
};
type CreativeJob = {
	id?: string;
	state?: string;
	stage?: string;
	done?: number;
	total?: number;
	image?: string;
};
type SdxlOptions = { strength?: number };

export class ImageJobCleanupError extends Error {}

async function call<T>(
	path: string, signal: AbortSignal, method: 'GET' | 'POST' | 'DELETE' = 'GET', body?: object
): Promise<T> {
	let response: Response;
	try {
		response = await fetch(endpoint() + path, {
			signal,
			method,
			credentials: 'omit',
			cache: 'no-store',
			redirect: 'error',
			...(body
				? {
						headers: { 'Content-Type': 'application/json' },
						body: JSON.stringify(body)
					}
				: {})
		});
	} catch {
		signal.throwIfAborted();
		throw new Error('The creative model is offline. Choose a model under Setup → Creative models in the launcher, then restart the chat server.');
	}
	const result: unknown = await response.json().catch(() => null);
	signal.throwIfAborted();
	const error = result && typeof result === 'object' && 'error' in result ? result.error : undefined;
	if (!response.ok || typeof error === 'string')
		throw new Error(typeof error === 'string' ? error : 'The image engine did not complete the request.');
	if (!result || typeof result !== 'object' || Array.isArray(result))
		throw new Error('The image engine returned an invalid response.');
	return result as T;
}

function creativeStatus(signal: AbortSignal, deadline = 2000) {
	return call<CreativeStatus>('/status', AbortSignal.any([signal, AbortSignal.timeout(deadline)]));
}

export async function creativeAvailable(signal: AbortSignal) {
	try {
		const status = await creativeStatus(signal);
		return status.ready === true && !status.busy;
	} catch {
		signal.throwIfAborted();
		return false;
	}
}

export async function sdxlSelected(signal: AbortSignal): Promise<boolean> {
	try {
		const status = await creativeStatus(signal);
		return status.model_id === 'sdxl';
	} catch {
		signal.throwIfAborted();
		return false;
	}
}

// A padded crop gives the model context. Only pixels inside the chosen rectangle
// are composited back, at the source resolution and with the original alpha.
function reference(source: HTMLCanvasElement, box: Rect | null, ideogram: boolean, limit: number) {
	const area = box ?? { x: 0, y: 0, width: source.width, height: source.height };
	const pad = Math.max(64, Math.round(Math.max(area.width, area.height) * 0.35));
	const x = Math.max(0, area.x - pad),
		y = Math.max(0, area.y - pad);
	const w = Math.min(source.width, area.x + area.width + pad) - x;
	const h = Math.min(source.height, area.y + area.height + pad) - y;
	const minSide = ideogram ? 256 : 1;
	const ratio = Math.min(Math.max(1, minSide / Math.min(w, h)), limit / Math.max(w, h));
	const width = Math.max(1, Math.round(w * ratio));
	const height = Math.max(1, Math.round(h * ratio));
	const alignment = ideogram ? 32 : 1;
	const ctx = surface(
		Math.max(minSide, Math.ceil(width / alignment) * alignment),
		Math.max(minSide, Math.ceil(height / alignment) * alignment)
	);
	const offsetX = Math.floor((ctx.canvas.width - width) / 2);
	const offsetY = Math.floor((ctx.canvas.height - height) / 2);
	ctx.fillStyle = '#fff';
	ctx.fillRect(0, 0, ctx.canvas.width, ctx.canvas.height);
	ctx.drawImage(source, x, y, w, h, offsetX, offsetY, width, height);
	const frame = { width: ctx.canvas.width, height: ctx.canvas.height };
	const image = ctx.canvas.toDataURL('image/png');
	ctx.canvas.width = ctx.canvas.height = 0;
	return {
		image,
		composite(generated: HTMLCanvasElement) {
			const result = surface(source.width, source.height);
			result.drawImage(source, 0, 0);
			result.beginPath();
			result.rect(area.x, area.y, area.width, area.height);
			result.clip();
			result.globalCompositeOperation = 'source-atop';
			result.imageSmoothingQuality = 'high';
			const scaleX = generated.width / frame.width;
			const scaleY = generated.height / frame.height;
			result.drawImage(
				generated,
				offsetX * scaleX,
				offsetY * scaleY,
				width * scaleX,
				height * scaleY,
				x,
				y,
				w,
				h
			);
			return result.canvas;
		}
	};
}

async function requestImage(
	prompt: string,
	source: HTMLCanvasElement | undefined,
	signal: AbortSignal,
	box: Rect | null,
	sdxl?: SdxlOptions
) {
	if (prompt.length > 2000) throw new Error('Shorten the description to 2,000 characters.');
	report(signal, 'Connecting to the creative model', 'Loopback');
	const status = await creativeStatus(signal, 10000);
	const usingSdxl = status.model_id === 'sdxl';
	if (sdxl && !usingSdxl)
		throw new Error('Select Stable Diffusion XL under Setup → Creative models in the launcher, then restart the chat server.');
	if (!status.ready || status.busy) throw new Error('The image engine is busy or still loading.');
	const ideogram = status.model_id === 'ideogram';
	const backend = status.backend === 'cpu' ? 'CPU' : 'CUDA';
	const model = typeof status.model === 'string' ? status.model : 'Creative model';
	const detail = model + ' · ' + backend;
	report(
		signal,
		source ? 'Preparing reference' : 'Preparing generation',
		detail
	);
	const limit = (ideogram || usingSdxl) && backend === 'CPU' ? 512 : 1024;
	const ref = source ? reference(source, box, ideogram, limit) : undefined;
	const body = {
		prompt,
		reference: ref?.image,
		model_id: sdxl ? 'sdxl' : undefined,
		strength: ref ? sdxl?.strength : undefined
	};
	signal.throwIfAborted();
	const id = crypto.randomUUID().replaceAll('-', '');
	const path = '/images/' + id;
	let samplingSteps = 0;
	let completed = false;
	let failure: unknown;
	try {
		const accepted = await call<CreativeJob>(
			path, AbortSignal.any([signal, AbortSignal.timeout(30000)]), 'POST', body
		);
		if (accepted.id !== id) throw new Error('The image engine returned a different job ID.');
		while (true) {
			signal.throwIfAborted();
			const job = await call<CreativeJob>(path, signal);
			// The worker may finish its last iteration between two HTTP polls.
			// Only a completed result or a confirmed decoding stage proves it finished.
			if (job.stage === 'Sampling' && typeof job.total === 'number' && job.total > 0)
				samplingSteps = job.total;
			if (
				samplingSteps &&
				(job.state === 'completed' || job.stage === 'Decoding image' || job.stage === 'Saving PNG')
			) {
				report(
					signal,
					'Sampling',
					detail,
					samplingSteps,
					samplingSteps
				);
				samplingSteps = 0;
			}
			if (job.state === 'completed') {
				if (typeof job.image !== 'string' || !job.image.startsWith('data:image/png;base64,'))
					throw new Error('No image returned.');
				report(signal, 'Preparing the generated PNG');
				const bytes = Uint8Array.from(atob(job.image.slice(22)), (c) => c.charCodeAt(0));
				signal.throwIfAborted();
				completed = true;
				return { png: new Blob([bytes], { type: 'image/png' }), ref };
			}
			if (job.state !== 'running') throw new Error('Image generation stopped.');
			report(
				signal,
				job.stage || 'Running image model',
				detail,
				job.done,
				job.total
			);
			await new Promise((resolve) => setTimeout(resolve, 300));
		}
	} catch (error) {
		failure = error;
		throw error;
	} finally {
		// The ID is known before submission, so even an interrupted POST can be canceled.
		try {
			const released = await call<CreativeJob>(path, AbortSignal.timeout(10000), 'DELETE');
			if (released.state !== 'cancelled') throw new Error('The image engine did not acknowledge cancellation.');
		} catch (error) {
			const detail = 'The image engine did not confirm that the job was released.';
			if (completed) report(signal, detail);
			else {
				const original = !signal.aborted && failure instanceof Error ? failure.message + ' ' : '';
				throw new ImageJobCleanupError(original + detail, { cause: failure ?? error });
			}
		}
	}
}

export async function generatePng(
	prompt: string, source: HTMLCanvasElement | undefined, signal: AbortSignal, sdxl: SdxlOptions
): Promise<Blob> {
	return (await requestImage(prompt, source, signal, null, sdxl)).png;
}

export async function generate(
	prompt: string, source: HTMLCanvasElement | undefined, signal: AbortSignal,
	box: Rect | null = null, sdxl?: SdxlOptions
) {
	const { png, ref } = await requestImage(prompt, source, signal, box, sdxl);
	const { canvas } = await loadGraphic(new File([png], 'image.png', { type: 'image/png' }));
	let keepCanvas = false;
	try {
		signal.throwIfAborted();
		report(signal, 'Preparing preview', canvas.width + ' × ' + canvas.height + ' px');
		if (ref && !sdxl) return ref.composite(canvas);
		keepCanvas = true;
		return canvas;
	} finally {
		if (!keepCanvas) canvas.width = canvas.height = 0;
	}
}
