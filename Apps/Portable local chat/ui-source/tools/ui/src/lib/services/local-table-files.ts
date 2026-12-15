import { Unzip, UnzipInflate, unzipSync, type UnzipFileInfo } from 'fflate';
import { LOCAL_TABLE_MAX_BYTES } from '$lib/constants/local-attachment-formats';
const MAX_XML_BYTES = 16 * 1024 * 1024;
const MAX_ZIP_ENTRIES = 2_000;
const MAX_COLUMNS = 128;
const MAX_ROWS = 50_000;
const MAX_CELLS = 250_000;
const MAX_CELL_LENGTH = 32_767;

type Cell = string | null;
type TableRow = { row: number; values: Cell[] };

export interface LocalTableData {
	format: 'csv' | 'xlsx';
	sheets: string[];
	sheet: string | null;
	columns: string[];
	rows: TableRow[];
	decimalComma: boolean;
}

export async function readLocalTable(
	file: Blob,
	fileName: string,
	selectedSheet: string | undefined,
	signal?: AbortSignal
): Promise<LocalTableData> {
	if (!file.size || file.size > LOCAL_TABLE_MAX_BYTES) {
		throw new Error('Use a non-empty CSV or XLSX attachment up to 16 MiB.');
	}
	const extension = fileName.split('.').pop()?.toLowerCase();
	if (extension !== 'csv' && extension !== 'xlsx') {
		throw new Error('This tool reads CSV and XLSX attachments.');
	}
	signal?.throwIfAborted();
	const bytes = new Uint8Array(await file.arrayBuffer());
	signal?.throwIfAborted();
	if (extension === 'xlsx') return readXlsx(bytes, selectedSheet, signal);
	if (selectedSheet !== undefined) throw new Error('A CSV file has no worksheet name.');
	return readCsv(bytes, signal);
}

function tableColumns(header: Cell[], width: number) {
	const used = new Set<string>();
	return Array.from({ length: width }, (_, index) => {
		const heading = header[index]?.trim().slice(0, 96) || `Column ${index + 1}`;
		let name = heading;
		for (let suffix = 2; used.has(name.toLowerCase()); suffix++) name = `${heading} (${suffix})`;
		used.add(name.toLowerCase());
		return name;
	});
}

function decode(bytes: Uint8Array, legacyCsv = false) {
	const encoding = bytes[0] === 0xff && bytes[1] === 0xfe ? 'utf-16le' :
		bytes[0] === 0xfe && bytes[1] === 0xff ? 'utf-16be' : 'utf-8';
	try {
		return new TextDecoder(encoding, { fatal: true }).decode(bytes);
	} catch {
		if (legacyCsv && encoding === 'utf-8') return new TextDecoder('windows-1252').decode(bytes);
		throw new Error('The attachment uses an invalid text encoding.');
	}
}

function csvDelimiter(text: string) {
	const counts = new Map([[',', 0], [';', 0], ['\t', 0]]);
	let quoted = false;
	for (const char of text.replace(/^(?:[ \t]*(?:\r\n|\r|\n))+/, '')) {
		if (char === '"') quoted = !quoted;
		if (quoted) continue;
		if (char === '\n' || char === '\r') break;
		const count = counts.get(char);
		if (count !== undefined) counts.set(char, count + 1);
	}
	return [...counts].sort(([, left], [, right]) => right - left)[0][0];
}

function readCsv(bytes: Uint8Array, signal?: AbortSignal): LocalTableData {
	let text = decode(bytes, true);
	if (/[\u0000-\u0008\u000b\u000c\u000e-\u001f]/.test(text)) {
		throw new Error('The CSV contains invalid text characters.');
	}
	const separator = /^sep=([,;\t])(?:\r\n|\r|\n)/i.exec(text);
	const delimiter = separator?.[1] ?? csvDelimiter(text);
	if (separator) text = text.slice(separator[0].length);

	const rows: TableRow[] = [];
	let header: Cell[] = [];
	let values: Cell[] = [];
	let field = '';
	let state: 'plain' | 'quoted' | 'closed' = 'plain';
	let row = separator ? 2 : 1;
	let width = 0;
	let cells = 0;

	function finishField() {
		if (values.length >= MAX_COLUMNS || ++cells > MAX_CELLS) {
			throw new Error('The CSV exceeds the supported column or cell count.');
		}
		values.push(field || null);
		field = '';
		state = 'plain';
	}

	function finishRow() {
		finishField();
		if (values.some((value) => value?.trim())) {
			width = Math.max(width, values.length);
			if (!header.length) header = values;
			else if (rows.length < MAX_ROWS) rows.push({ row, values });
			else throw new Error('The CSV exceeds 50,000 data rows.');
		}
		values = [];
		row++;
	}

	for (let index = 0; index < text.length; index++) {
		if (index % 4096 === 0) signal?.throwIfAborted();
		const char = text[index];
		if (state === 'quoted') {
			if (char !== '"') field += char;
			else if (text[index + 1] === '"') {
				field += '"';
				index++;
			} else state = 'closed';
		} else if (char === delimiter) finishField();
		else if (char === '\r' || char === '\n') {
			finishRow();
			if (char === '\r' && text[index + 1] === '\n') index++;
		} else if (char === '"' && !field && state === 'plain') state = 'quoted';
		else if (char === '"' || state === 'closed') throw new Error(`The CSV has invalid quoting in row ${row}.`);
		else field += char;
		if (field.length > MAX_CELL_LENGTH) throw new Error(`A CSV field in row ${row} is too long.`);
	}
	if (state === 'quoted') throw new Error(`The CSV has an unfinished quoted field in row ${row}.`);
	if (field || values.length) finishRow();
	return {
		format: 'csv', sheets: [], sheet: null, rows,
		columns: tableColumns(header, width), decimalComma: delimiter === ';'
	};
}

function readZipParts(bytes: Uint8Array, names: string[], signal?: AbortSignal) {
	const wanted = new Set(names);
	const entries = new Map<string, UnzipFileInfo>();
	let entryCount = 0;
	let expandedBytes = 0;
	unzipSync(bytes, { filter(entry) {
		if (++entryCount > MAX_ZIP_ENTRIES) throw new Error('The XLSX has too many ZIP entries.');
		if (!wanted.has(entry.name)) return false;
		if (entries.has(entry.name) || ![0, 8].includes(entry.compression) ||
			!Number.isSafeInteger(entry.size) || !Number.isSafeInteger(entry.originalSize) ||
			entry.size < 1 || entry.size > bytes.length || entry.originalSize < 1 ||
			entry.originalSize > MAX_XML_BYTES || (entry.compression === 0 && entry.size !== entry.originalSize)) {
			throw new Error('The XLSX contains an invalid, duplicate or oversized XML part.');
		}
		expandedBytes += entry.originalSize;
		if (expandedBytes > 2 * MAX_XML_BYTES) throw new Error('The XLSX data expands beyond 32 MiB.');
		entries.set(entry.name, entry);
		return false;
	} });

	const parts = new Map<string, Uint8Array>();
	const started = new Set<string>();
	const archive = new Unzip((file) => {
		const entry = entries.get(file.name);
		if (!entry) return;
		if (started.has(file.name) || entry.compression !== file.compression ||
			(file.size !== undefined && entry.size !== file.size) ||
			(file.originalSize !== undefined && entry.originalSize !== file.originalSize)) {
			throw new Error('The XLSX part does not match the ZIP directory.');
		}
		started.add(file.name);
		const buffer = new Uint8Array(entry.originalSize);
		let offset = 0;
		file.ondata = (error, chunk, final) => {
			if (error) throw error;
			if (offset + chunk.length > buffer.length) throw new Error('The XLSX part is larger than declared.');
			buffer.set(chunk, offset);
			offset += chunk.length;
			if (!final) return;
			if (offset !== buffer.length) throw new Error('The XLSX part is incomplete.');
			parts.set(file.name, buffer);
		};
		file.start();
	});
	archive.register(UnzipInflate);
	for (let start = 0; start < bytes.length; start += 4096) {
		signal?.throwIfAborted();
		const end = Math.min(start + 4096, bytes.length);
		archive.push(bytes.subarray(start, end), end === bytes.length);
	}
	if (parts.size !== entries.size) throw new Error('The XLSX ZIP is incomplete.');
	return parts;
}

function xmlPart(parts: Map<string, Uint8Array>, name: string, expectedRoot: string) {
	const data = parts.get(name);
	if (!data) throw new Error('A required XLSX XML part is missing.');
	const text = decode(data);
	if (/<!\s*(DOCTYPE|ENTITY)/i.test(text)) throw new Error('XLSX document types and entities are unsupported.');
	const document = new DOMParser().parseFromString(text, 'application/xml');
	if (document.documentElement.localName !== expectedRoot || document.getElementsByTagName('parsererror').length) {
		throw new Error('The XLSX contains invalid XML.');
	}
	return document.documentElement;
}

function children(element: Element, tag: string) {
	return Array.from(element.children).filter((child) => child.localName === tag);
}

function workbookRelations(root: Element) {
	const relations = new Map<string, { type: string; part: string }>();
	for (const relation of children(root, 'Relationship')) {
		if (relation.getAttribute('TargetMode')?.toLowerCase() === 'external') continue;
		const type = relation.getAttribute('Type')?.split('/').pop();
		const target = relation.getAttribute('Target');
		const id = relation.getAttribute('Id');
		if (!type || !target || !id || !['worksheet', 'sharedStrings', 'styles'].includes(type)) continue;
		const url = new URL(target, 'https://xlsx.invalid/xl/workbook.xml');
		if (url.origin !== 'https://xlsx.invalid' || url.search || url.hash) continue;
		const part = decodeURIComponent(url.pathname).slice(1);
		if (!/^xl\/(?:[^/]+\/)*[^/]+\.xml$/i.test(part) || part.split('/').includes('..')) continue;
		if (relations.has(id)) throw new Error('The XLSX workbook contains duplicate relationships.');
		relations.set(id, { type, part });
	}
	return relations;
}

function richText(element: Element) {
	return Array.from(element.children).flatMap((child) => {
		if (child.localName === 't') return [child.textContent ?? ''];
		if (child.localName === 'r') return children(child, 't').map((node) => node.textContent ?? '');
		return [];
	}).join('');
}

function dateStyles(styles: Element) {
	const knownDateFormats = new Set([14, 15, 16, 17, 22]);
	for (const formats of children(styles, 'numFmts')) {
		for (const format of children(formats, 'numFmt')) {
			const id = Number(format.getAttribute('numFmtId'));
			const pattern = format.getAttribute('formatCode')?.replace(/"[^"]*"|\\.|\[[^\]]*\]/g, '') ?? '';
			if (/[yd]|m{3,}/i.test(pattern)) knownDateFormats.add(id);
		}
	}
	const cellFormats = children(styles, 'cellXfs')[0];
	return cellFormats ? children(cellFormats, 'xf').map((cell) => knownDateFormats.has(Number(cell.getAttribute('numFmtId')))) : [];
}

function excelDate(serialText: string, uses1904Dates: boolean) {
	const serial = Number(serialText);
	if (!Number.isFinite(serial) || serial < 0 || serial > 2_958_465) return serialText;
	const days = Math.floor(serial);
	if (!uses1904Dates && days === 60) return serialText; // Excel represents an invalid leap day here.
	const start = uses1904Dates ? Date.UTC(1904, 0, 1) : Date.UTC(1899, 11, days < 60 ? 31 : 30);
	const iso = new Date(start + Math.round(serial * 86_400_000)).toISOString();
	return serial === days ? iso.split('T')[0] : iso;
}

function readXlsx(bytes: Uint8Array, sheetName: string | undefined, signal?: AbortSignal): LocalTableData {
	const workbook = 'xl/workbook.xml';
	const rels = 'xl/_rels/workbook.xml.rels';
	const metadata = readZipParts(bytes, [workbook, rels], signal);
	const book = xmlPart(metadata, workbook, 'workbook');
	const relations = workbookRelations(xmlPart(metadata, rels, 'Relationships'));
	const sheetElements = children(book, 'sheets')[0];
	const sheets = new Map<string, string>();
	for (const sheet of sheetElements ? children(sheetElements, 'sheet') : []) {
		const name = sheet.getAttribute('name');
		const id = Array.from(sheet.attributes).find((attribute) => attribute.localName === 'id')?.value;
		const relation = id && relations.get(id);
		if (name && relation && relation.type === 'worksheet') sheets.set(name, relation.part);
	}
	if (!sheets.size) throw new Error('The workbook contains no worksheets.');
	if (sheets.size > 100) throw new Error('The workbook exceeds 100 worksheets.');
	const names = [...sheets.keys()];
	const sheet = sheetName ?? names[0];
	const sheetPart = sheets.get(sheet);
	if (!sheetPart) throw new Error(`Worksheet not found: ${sheet}. Inspect the workbook for its sheet names.`);
	const stylePart = [...relations.values()].find((relation) => relation.type === 'styles')?.part;
	const stringsPart = [...relations.values()].find((relation) => relation.type === 'sharedStrings')?.part;
	const parts = readZipParts(bytes, [sheetPart, ...(stylePart ? [stylePart] : []), ...(stringsPart ? [stringsPart] : [])], signal);
	const sharedStrings = stringsPart ? children(xmlPart(parts, stringsPart, 'sst'), 'si').map(richText) : [];
	const dates = stylePart ? dateStyles(xmlPart(parts, stylePart, 'styleSheet')) : [];
	const date1904 = children(book, 'workbookPr')[0]?.getAttribute('date1904');
	const uses1904Dates = date1904 === '1' || date1904 === 'true';
	const data = children(xmlPart(parts, sheetPart, 'worksheet'), 'sheetData')[0];
	const rows: TableRow[] = [];
	let header: Cell[] = [];
	let width = 0;
	let cellCount = 0;
	let textUnits = 0;
	let index = 0;
	let previousRow = 0;
	for (const rowElement of data ? children(data, 'row') : []) {
		if (index++ % 256 === 0) signal?.throwIfAborted();
		const sourceRow = Number(rowElement.getAttribute('r') ?? previousRow + 1);
		if (!Number.isInteger(sourceRow) || sourceRow <= previousRow || sourceRow > 1_048_576) {
			throw new Error('The worksheet contains an invalid row number.');
		}
		previousRow = sourceRow;
		const cells: Cell[] = [];
		let position = 0;
		for (const cell of children(rowElement, 'c')) {
			if (++cellCount > MAX_CELLS) throw new Error('The worksheet exceeds 250,000 cells.');
			const reference = cell.getAttribute('r');
			const column = /^([A-Z]{1,3})[1-9]\d*$/.exec(reference ?? '')?.[1];
			if (reference && !column) throw new Error('The worksheet contains an invalid cell reference.');
			if (column) position = [...column].reduce((value, char) => value * 26 + char.charCodeAt(0) - 64, 0) - 1;
			const value = children(cell, 'v')[0]?.textContent;
			const type = cell.getAttribute('t');
			const inline = children(cell, 'is')[0];
			let text = value ?? '';
			if (type === 's' && value !== null && value !== undefined) {
				const id = Number(value);
				if (!/^\d+$/.test(value) || sharedStrings[id] === undefined) throw new Error('The worksheet references an invalid shared string.');
				text = sharedStrings[id];
			} else if (type === 'inlineStr' && inline) text = richText(inline);
			else if (type === 'b') text = value === '1' ? 'true' : value === '0' ? 'false' : '';
			else if ((!type || type === 'n') && text && dates[Number(cell.getAttribute('s'))]) {
				text = excelDate(text, uses1904Dates);
			}
			if (text.length > MAX_CELL_LENGTH) throw new Error(`A cell in worksheet row ${sourceRow} is too long.`);
			textUnits += text.length;
			if (textUnits > MAX_XML_BYTES) throw new Error('The worksheet exceeds the supported amount of cell text.');
			if (text) {
				if (position >= MAX_COLUMNS) throw new Error('The worksheet exceeds 128 columns.');
				cells[position] = text;
			}
			position++;
		}
		if (cells.length) {
			width = Math.max(width, cells.length);
			if (!header.length) header = cells;
			else if (rows.length < MAX_ROWS) rows.push({ row: sourceRow, values: cells });
			else throw new Error('The worksheet exceeds 50,000 data rows.');
		}
	}
	return {
		format: 'xlsx', sheets: names, sheet, rows,
		columns: tableColumns(header, width), decimalComma: false
	};
}
