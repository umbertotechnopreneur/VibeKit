import type { DocumentDraft } from './draft-engine';

// Source format shared with scripts/New-ScanSample.ps1. Only current field
// values are carried forward, never original pixels, prompts or edit history.
export type PickList = {
	version: 1;
	worn: boolean;
	operator: string;
	rows: string[][];
	flat?: boolean;
};

const keyword = 'tEXtPortablePickList\0';
const start = 33; // PNG signature and IHDR
const limit = 12_288;
const utf8 = new TextEncoder();

function crc32(bytes: Uint8Array) {
	let crc = -1;
	for (const byte of bytes) {
		crc ^= byte;
		for (let i = 0; i < 8; i++) crc = (crc >>> 1) ^ ((crc & 1) ? 0xedb88320 : 0);
	}
	return (crc ^ -1) >>> 0;
}

function printable(s: unknown): s is string {
	return typeof s === 'string' && s.length <= 80 && !/[\p{Cc}\p{Cf}\u2028\u2029]/u.test(s);
}

function validRows(rows: unknown): rows is string[][] {
	return Array.isArray(rows) && rows.length > 0 && rows.length <= 7 &&
		rows.every((row) => Array.isArray(row) && row.length === 4 && row.every(printable));
}

export async function readPickList(file: File): Promise<PickList | null> {
	if (file.type !== 'image/png' || file.size < start + 12 + keyword.length) return null;
	const bytes = new Uint8Array(await file.slice(0, start + limit + 12).arrayBuffer());
	const view = new DataView(bytes.buffer);
	if (view.getUint32(0) !== 0x89504e47 || view.getUint32(12) !== 0x49484452) return null;
	const length = view.getUint32(start);
	const end = start + 8 + length;
	if (length > limit || end + 4 > bytes.length) return null;
	const chunk = bytes.subarray(start + 4, end);
	if (!utf8.encode(keyword).every((byte, i) => byte === chunk[i]) ||
		crc32(chunk) !== view.getUint32(end)) return null;
	try {
		const data = atob(new TextDecoder().decode(chunk.subarray(keyword.length)));
		const raw = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(
			Uint8Array.from(data, c => c.charCodeAt(0))
		));
		if (raw?.version !== 1 || typeof raw.worn !== 'boolean' ||
			!printable(raw.operator) || !raw.operator.trim() || !validRows(raw.rows)) return null;
		return {version: 1, worn: raw.worn, operator: raw.operator, rows: raw.rows, flat: raw.flat === true};
	} catch {
		return null;
	}
}

export function writePickList(png: Blob, sheet: PickList): Blob {
	const base64 = btoa(String.fromCharCode(...utf8.encode(JSON.stringify(sheet))));
	const data = utf8.encode(keyword + base64);
	if (data.length - 4 > limit) throw new Error('Pick list exceeds the project size limit.');
	const block = new Uint8Array(data.length + 8);
	const view = new DataView(block.buffer);
	view.setUint32(0, data.length - 4);
	block.set(data, 4);
	view.setUint32(4 + data.length, crc32(data));
	return new Blob([png.slice(0, start), block, png.slice(start)], {type: 'image/png'});
}

// Keep OCR and vision in charge of identifying the requested edit. The
// template supplies the unedited strings so an OCR typo cannot change them.
export function updatePickList(sheet: PickList, draft: DocumentDraft): PickList | null {
	const norm = (s: string) => s.normalize('NFC').trim().toLowerCase();
	if (draft.kind === 'field') {
		const line = draft.lines.find((l) => l.id === draft.lineId);
		if (!line || norm(line.text) !== norm(sheet.operator)) return null;
		const at = norm(sheet.operator).indexOf(norm(draft.before));
		if (at < 0) return null;
		const operator = sheet.operator.slice(0, at) + draft.after +
			sheet.operator.slice(at + draft.before.length);
		if (!printable(operator) || !operator.trim()) return null;
		return { ...sheet, operator };
	}
	if (!draft.placement || draft.rows.length !== sheet.rows.length ||
		draft.columns.length !== 4 || !draft.rows.every((row, index) => {
			const known = sheet.rows[index];
			return row.filter((s, i) => s && norm(s) === norm(known[i])).length >= 2;
		})) return null;
	const rows = sheet.rows.slice();
	rows.splice(draft.insertAt, 0, ...draft.additions);
	return validRows(rows) ? { ...sheet, rows } : null;
}
