import type { Rect } from './precision';
import { report } from './progress';

export type OcrLine = { text: string; confidence: number; box: Rect; id: number };
type WorkerLine = Omit<OcrLine, 'id'>;

const unavailable =
	'Local OCR is unavailable. Open LLM.cmd > Setup > OCR to install the reader, then try again.';

export function clipOcrBox(box: Rect, width: number, height: number, pad = 0): Rect {
	const x = Math.max(0, Math.floor(box.x) - pad);
	const y = Math.max(0, Math.floor(box.y) - pad);
	const right = Math.min(width, Math.ceil(box.x + box.width) + pad);
	const bottom = Math.min(height, Math.ceil(box.y + box.height) + pad);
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

// Boxes are always in page coordinates. A panel can cancel its own scan while
// reporting progress to the parent operation's timeline.
export async function recognizeLines(
	source: HTMLCanvasElement,
	region: Rect | null,
	signal: AbortSignal,
	onprogress?: (value: string) => void,
	main: AbortSignal = signal
): Promise<OcrLine[]> {
	signal.throwIfAborted();
	const { width, height } = source;
	const crop = region ? clipOcrBox(region, width, height) : { x: 0, y: 0, width, height };
	onprogress?.('Preparing the image…');
	report(
		main,
		region ? 'Preparing selection' : 'Preparing page',
		crop.width + ' × ' + crop.height + ' px'
	);
	signal.throwIfAborted();
	const bitmap = await createImageBitmap(source, crop.x, crop.y, crop.width, crop.height);
	let worker: Worker | undefined;
	let cancel: (() => void) | undefined;
	try {
		signal.throwIfAborted();
		worker = new Worker('./ocr-worker.js', { type: 'module' });
		const reader = worker;
		const result = await new Promise<WorkerLine[]>((resolve, reject) => {
			cancel = () => reject(signal.reason);
			signal.addEventListener('abort', cancel, { once: true });
			reader.onerror = (event) => {
				event.preventDefault();
				reject(new Error(unavailable));
			};
			reader.onmessageerror = () => reject(new Error(unavailable));
			reader.onmessage = ({ data }) => {
				if (data?.error) reject(new Error(unavailable));
				else if (Array.isArray(data?.lines)) resolve(data.lines);
				else if (typeof data?.progress === 'string') {
					try {
						onprogress?.(data.progress);
						reportProgress(main, data.progress);
					} catch (error) {
						reject(error);
					}
				} else reject(new Error(unavailable));
			};
			reader.postMessage({ bitmap }, [bitmap]);
		});
		signal.throwIfAborted();
		report(main, 'Mapping text coordinates', result.length + ' blocks');
		return locateLines(result, crop);
	} finally {
		if (cancel) signal.removeEventListener('abort', cancel);
		worker?.terminate();
		bitmap.close();
	}
}
