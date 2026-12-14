import type { Rect } from './precision';
import { report } from './progress';

export type OcrLine = { text: string; confidence: number; box: Rect; id: number };
type WorkerLine = Omit<OcrLine, 'id'>;

const unavailable =
	'Local OCR is unavailable. Install PP-OCRv5 Latin under Setup → OCR and background repair.';

function clipOcrBox(box: Rect, width: number, height: number): Rect {
	const x = Math.max(0, Math.floor(box.x));
	const y = Math.max(0, Math.floor(box.y));
	const right = Math.min(width, Math.ceil(box.x + box.width));
	const bottom = Math.min(height, Math.ceil(box.y + box.height));
	if (!(right > x && bottom > y)) throw new Error('The OCR area is outside the page.');
	return { x, y, width: right - x, height: bottom - y };
}

function locateLines(result: WorkerLine[], crop: Rect): OcrLine[] {
	return result.map((line, id) => {
		const b = line?.box;
		if (
			!b ||
			typeof line.text !== 'string' ||
			!Number.isFinite(line.confidence) ||
			![b.x, b.y, b.width, b.height].every(Number.isFinite)
		) {
			throw new Error('OCR returned an unreadable line. Select a smaller area and retry.');
		}
		const local = clipOcrBox(b, crop.width, crop.height);
		return {
			id,
			text: line.text,
			confidence: Math.max(0, Math.min(1, line.confidence)),
			box: { ...local, x: crop.x + local.x, y: crop.y + local.y }
		};
	});
}

function reportProgress(main: AbortSignal, value: string) {
	const counters = value.match(/(\d+)\s*\/\s*(\d+)/);
	if (counters) {
		report(
			main,
			'Recognizing text',
			'Latin · CPU · regions',
			Number(counters[1]),
			Number(counters[2])
		);
	} else report(main, value, 'PP-OCRv5 · CPU');
}

// A document operation owns one worker. Its detector and recognizer stay
// resident between sequential reads and are released when the operation ends.
export class OcrSession {
	private worker?: Worker;
	private scanning = false;

	dispose() {
		this.worker?.terminate();
		this.worker = undefined;
	}

	async recognize(
		source: HTMLCanvasElement, region: Rect | null, signal: AbortSignal, progress: AbortSignal
	): Promise<OcrLine[]> {
		signal.throwIfAborted();
		if (this.scanning) throw new Error('OCR is already reading this document.');
		const { width, height } = source;
		const crop = region ? clipOcrBox(region, width, height) : { x: 0, y: 0, width, height };
		report(progress, region ? 'Preparing selection' : 'Preparing page', crop.width + ' × ' + crop.height + ' px');
		this.scanning = true;
		let bitmap: ImageBitmap | undefined;
		let cancel: (() => void) | undefined;
		try {
			const input = await createImageBitmap(source, crop.x, crop.y, crop.width, crop.height);
			bitmap = input;
			signal.throwIfAborted();
			const worker = this.worker ??= new Worker('./ocr-worker.js', { type: 'module' });
			const result = await new Promise<WorkerLine[]>((resolve, reject) => {
				cancel = () => reject(signal.reason);
				signal.addEventListener('abort', cancel, { once: true });
				worker.onerror = (event) => {
					event.preventDefault();
					reject(new Error(unavailable));
				};
				worker.onmessageerror = () => reject(new Error(unavailable));
				worker.onmessage = ({ data }) => {
					if (Array.isArray(data?.lines)) resolve(data.lines);
					else if (typeof data?.progress === 'string') {
						try { reportProgress(progress, data.progress); }
						catch (error) { reject(error); }
					} else reject(new Error(unavailable));
				};
				worker.postMessage({ bitmap: input }, [input]);
			});
			signal.throwIfAborted();
			report(progress, 'Mapping text coordinates', result.length + ' blocks');
			return locateLines(result, crop);
		} catch (error) {
			this.dispose();
			throw error;
		} finally {
			if (cancel) signal.removeEventListener('abort', cancel);
			if (this.worker) this.worker.onmessage = this.worker.onerror = this.worker.onmessageerror = null;
			bitmap?.close();
			this.scanning = false;
		}
	}
}

export async function recognizeLines(
	source: HTMLCanvasElement,
	region: Rect | null,
	signal: AbortSignal,
	options?: { progress?: AbortSignal; session?: OcrSession }
): Promise<OcrLine[]> {
	const reader = options?.session ?? new OcrSession();
	try {
		return await reader.recognize(source, region, signal, options?.progress ?? signal);
	} finally {
		if (!options?.session) reader.dispose();
	}
}
