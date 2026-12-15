import { withImageRuntime } from '$lib/services/model-runtime';
import type { ImageAspect, ImageGenerationOptions } from '$lib/types/chat';
import { acknowledgeImage, cancelImage, creativeStatus, submitImage, waitForImage } from './image-jobs';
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

export async function creativeAvailable(signal: AbortSignal) {
	try {
		const status = await creativeStatus(signal);
		return status.ready === true || status.busy === true ||
			!!(status.budget?.blockReason && status.chatIdleSeconds);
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
function reference(source: HTMLCanvasElement, box: Rect | null, ideogram: boolean, limit: number,
	aspect: ImageAspect = 'auto', fill = false) {
	const area = box ?? { x: 0, y: 0, width: source.width, height: source.height };
	const pad = Math.max(64, Math.round(Math.max(area.width, area.height) * 0.35));
	let x = Math.max(0, area.x - pad),
		y = Math.max(0, area.y - pad);
	let w = Math.min(source.width, area.x + area.width + pad) - x;
	let h = Math.min(source.height, area.y + area.height + pad) - y;
	// A deliberately selected frame crops the reference centrally. Preserve the
	// whole photo by default and never stretch it to fit a different ratio.
	if (!box && aspect !== 'auto') {
		const [a, b] = aspect.split(':').map(Number);
		const target = a / b;
		if (w > h * target) { x += (w - h * target) / 2; w = h * target; }
		else { y += (h - w / target) / 2; h = w / target; }
	}
	const minSide = ideogram ? 256 : 1;
	const ratio = fill ? limit / Math.max(w, h) : Math.min(Math.max(1, minSide / Math.min(w, h)), limit / Math.max(w, h));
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
	ctx.imageSmoothingQuality = 'high';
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

export async function prepareRender(
	prompt: string, source: HTMLCanvasElement | undefined, signal: AbortSignal,
	box: Rect | null, options: ImageGenerationOptions, requireSdxl: boolean
) {
	if (!prompt.trim() || prompt.length > 2000 || prompt.includes('\0'))
		throw new Error('Use a description of 1 to 2,000 characters.');
	report(signal, 'Connecting to the creative model', 'Loopback');
	const status = await creativeStatus(signal, 10000);
	const sdxl = status.model_id === 'sdxl';
	if (requireSdxl && !sdxl) throw new Error('Select Stable Diffusion XL in the launcher and restart the chat.');
	if (!status.ready && !status.busy && !(status.budget?.blockReason && status.chatIdleSeconds))
		throw new Error(status.reason || 'The image worker is unavailable. Check the local launcher.');
	const ideogram = status.model_id === 'ideogram';
	const backend = status.backend === 'cpu' ? 'CPU' : 'CUDA';
	const limit = (ideogram || sdxl) && backend === 'CPU' ? 512 : 1024;
	const aspect = sdxl && !box ? options.aspect : undefined;
	const maxSide = sdxl && !box ? options.maxSide : undefined;
	const detail = (status.model || 'Creative model') + ' · ' + backend;
	const capacity = [detail];
	const budget = status.budget;
	const gibibytes = (mib: number) => (mib / 1024).toLocaleString(undefined, { maximumFractionDigits: 1 }) + ' GiB';
	if (typeof budget?.freeMiB === 'number' && backend === 'CUDA')
		capacity.push(gibibytes(budget.freeMiB) + ' VRAM free');
	if (typeof budget?.ramFreeMiB === 'number')
		capacity.push(gibibytes(budget.ramFreeMiB) + ' RAM free');
	if (sdxl && maxSide === undefined && typeof budget?.autoMaxSide === 'number')
		capacity.push('Auto up to ' + budget.autoMaxSide + ' px');
	report(signal, source ? 'Preparing reference' : 'Preparing generation', capacity.join(' · '));
	// The server rechecks capacity after upload. Preserve the requested size
	// and source detail through preflight so it can still choose a higher tier.
	const fit = sdxl && !box && (!!maxSide || !!aspect && aspect !== 'auto');
	const ref = source ? reference(source, box, ideogram, Math.min(maxSide ?? limit, limit), aspect, fit) : undefined;
	return {
		body: {
			prompt, reference: ref?.image, model_id: status.model_id, aspect, maxSide,
			seed: sdxl ? options.seed : undefined,
			strength: sdxl && ref ? options.strength : undefined
		},
		detail, ref
	};
}

// Document steps are private intermediates, never recover them as finished
// photographs. The composited document is the only user-visible result.
export async function generate(
	prompt: string, source: HTMLCanvasElement, signal: AbortSignal,
	box: Rect | null = null, options: ImageGenerationOptions = {}, requireSdxl = false
) {
	const { body, detail, ref } = await prepareRender(prompt, source, signal, box, {
		seed: options.seed, strength: options.strength
	}, requireSdxl);
	signal.throwIfAborted();
	const id = crypto.randomUUID().replaceAll('-', '');
	let submitted = false;
	try {
		const { url } = await withImageRuntime(signal, async () => {
			signal.throwIfAborted();
			submitted = true;
			try {
				await submitImage(id, body, signal);
				return await waitForImage(id, signal, detail);
			} finally {
				if (signal.aborted) {
					submitted = false;
					await cancelImage(id);
				}
			}
		}, body.maxSide);
		const png = await (await fetch(url, { signal })).blob();
		const { canvas } = await loadGraphic(new File([png], 'image.png', { type: 'image/png' }));
		try {
			signal.throwIfAborted();
			report(signal, 'Compositing the edited area');
			return ref!.composite(canvas);
		} finally {
			canvas.width = canvas.height = 0;
		}
	} finally {
		if (submitted) {
			if (signal.aborted) await cancelImage(id);
			else void acknowledgeImage(id);
		}
	}
}
