import { exportGraphic } from './files';
import { writePickList, type PickList } from './pick-list';
import { checkPrint, type Readback } from './draft-check';
import { renderProof, type ProofCell } from './draft-render';
import type { Quality } from './draft-quality';
import type { DocumentDraft, DraftStyle } from './draft-engine';
import { printPickList, printVariant } from './print-pick-list';
import { report } from './progress';
import type { OcrSession } from './ocr-lines';

export type Trial = {
	loop: number;
	check: Readback;
	score: number;
	size: string;
};

export function readbackScore(check: Readback) {
	// Each reader gets one vote per printed field. An unavailable reader
	// contributes no votes. Also penalize any extra/missing rows.
	const votes = (errors: string[] | null) => errors ? Math.max(0, check.total - errors.length) : 0;
	return votes(check.ocr) + votes(check.vision);
}

interface PrintJob {
	sheet: PickList | null;
	file: File;
	plan: {draft: DocumentDraft; style: DraftStyle};
	model: string;
	it: boolean;
	signal: AbortSignal;
	quality: Quality;
	limit: number;
	timeout: AbortSignal;
	ocr?: OcrSession;
	enabled: () => boolean;
	onStart: (loop: number) => void;
	onResult: (trial: Trial, best?: Blob) => void;
}

export async function refineDraft(job: PrintJob) {
	const {sheet, file, plan, model, it, signal, quality, enabled, onStart, onResult} = job;
	const {limit, timeout} = job;
	let uncertain = new Set<number>();
	let bestScore = -1;
	for (let attempt = 0; attempt < limit; attempt++) {
		if (attempt && (!enabled() || timeout.aborted)) break;
		signal.throwIfAborted();
		const loop = attempt + 1;
		onStart(loop);
		const step = attempt ? uncertain.size + (it ? ' campi da rileggere' : ' fields to recheck')
			: it ? 'Prima stampa' : 'First print';
		const variant = printVariant(attempt);
		const target = attempt && sheet
			? ' · ' + variant.family + ' · ' + (it ? 'spaziatura ' : 'spacing ') + variant.spacing + ' px'
			: '';
		report(signal, (it ? 'Stampa ' : 'Print ') + loop + '/' + limit, quality.name + ' · ' + step + target);
		let png: Blob;
		let size: string;
		let cells: ProofCell[] = [];
		try {
			let canvas: HTMLCanvasElement;
			if (sheet) canvas = await printPickList(sheet, signal, attempt, uncertain);
			else {
				const proof = await renderProof(file, plan.draft, plan.style, it, signal, attempt, uncertain);
				canvas = proof.canvas;
				cells = proof.cells;
			}
			try {
				size = canvas.width + ' × ' + canvas.height;
				report(signal, 'Encoding PNG', size + ' px');
				png = await exportGraphic(canvas);
			} finally {
				canvas.width = canvas.height = 0;
			}
		} catch (err) {
			if (!(err instanceof RangeError)) throw err;
			if (bestScore >= 0) continue;
			if (!sheet) throw err;
			throw new Error(it ? 'Testo troppo lungo per la distinta.' : 'Text too long for the pick list.');
		}
		signal.throwIfAborted();
		const check = await checkPrint(png, sheet, cells, model, it, signal, timeout, job.ocr);
		signal.throwIfAborted();
		const score = readbackScore(check);
		// Prefer the least altered print on ties. Never replace the user's fields.
		const improved = score > bestScore;
		const total = check.total * 2;
		report(signal, (it ? 'Stampa ' : 'Print ') + loop + ' · ' + (it ? 'Riscontri' : 'Matches'),
			score + '/' + total + (improved ? ' ★' : ''), score, total);
		if (improved) uncertain = check.uncertain;
		onResult({ loop, size, check, score }, improved ? (sheet ? writePickList(png, sheet) : png) : undefined);
		bestScore = Math.max(score, bestScore);
		if (score === total || timeout.aborted || !enabled()) break;
		if (!check.ocr && !check.vision) break;
		if (!uncertain.size && attempt > 0) break;
		await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
	}
	return timeout.aborted;
}
