export type Phase = {
	label: string;
	start: number;
	end?: number;
	detail?: string;
	done?: number;
	total?: number;
	status?: 'failed' | 'cancelled';
};
export type Report = (label: string, detail?: string, done?: number, total?: number) => void;

// One timeline per local operation. No file names, prompts or extracted text.
const listeners = new WeakMap<AbortSignal, Report>();
export function track(signal: AbortSignal, report: Report) {
	listeners.set(signal, report);
	return () => listeners.delete(signal);
}
export function report(
	signal: AbortSignal,
	label: string,
	detail?: string,
	done?: number,
	total?: number
) {
	if (!signal.aborted) listeners.get(signal)?.(label, detail, done, total);
}
export function record(
	rows: Phase[],
	label: string,
	detail?: string,
	done?: number,
	total?: number
) {
	const now = performance.now(),
		last = rows[rows.length - 1];
	if (last && last.end === undefined && last.label === label) {
		last.detail = detail;
		last.done = done;
		last.total = total;
		return;
	}
	if (last && last.end === undefined) last.end = now;
	rows.push({ label, detail, done, total, start: now });
}
export function finish(rows: Phase[], status?: Phase['status']) {
	const last = rows[rows.length - 1];
	if (last && last.end === undefined) {
		last.end = performance.now();
		last.status = status;
	}
}
