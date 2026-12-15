import { LOCAL_DOCUMENT_MAX_BYTES, isLocalScanMimeType } from '$lib/constants/local-attachment-formats';
import { requireCanvasSize } from '$lib/graphics/files';
import { OcrSession } from '$lib/graphics/ocr-lines';
import { loadPdfJs } from '$lib/utils/pdf-processing';
import type { PDFPageProxy } from 'pdfjs-dist';

export const MAX_DOCUMENT_QUERY_LENGTH = 200;

const MAX_PAGES_PER_CALL = 12;
const MAX_OCR_PAGES_PER_CALL = 4;
const MAX_OCR_SIDE = 2400;
const MAX_OCR_PIXELS = 4_000_000;
const MAX_PAGE_EXCERPT = 1200;
const MAX_MATCHES_PER_PAGE = 3;
const MATCH_SURROUNDING_CHARS = 135;

const scanExtension = /\.(?:png|jpe?g|webp|bmp|gif)$/i;

export interface LocalDocumentOptions {
	query?: string;
	startPage?: number;
	endPage?: number;
	forceOcr?: boolean;
	signal?: AbortSignal;
}

interface PageExcerpt {
	page: number;
	source: 'text' | 'ocr';
	excerpts: string[];
	truncated: boolean;
}

interface PageWarning {
	page: number;
	message: string;
}

interface LocalDocumentResult {
	file: string;
	totalPages: number;
	startPage: number;
	endPage: number;
	nextPage?: number;
	pages: PageExcerpt[];
	warnings: PageWarning[];
}

export function isLocalDocument(fileName: string, mimeType = ''): boolean {
	return isPdf(fileName, mimeType) || isLocalScanMimeType(mimeType) || scanExtension.test(fileName);
}

function isPdf(fileName: string, mimeType: string): boolean {
	return mimeType.toLowerCase() === 'application/pdf' || /\.pdf$/i.test(fileName);
}

function normalizeText(text: string): string {
	return text.normalize('NFKC').replace(/\s+/gu, ' ').trim();
}

function formatPage(page: number, source: PageExcerpt['source'], value: string, query: string): PageExcerpt {
	const text = normalizeText(value);
	if (!query) {
		if (text.length <= MAX_PAGE_EXCERPT) {
			return { page, source, excerpts: text ? [text] : [], truncated: false };
		}
		return { page, source, excerpts: [`${text.slice(0, MAX_PAGE_EXCERPT)}…`], truncated: true };
	}

	const literal = query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
	const excerpts: string[] = [];
	let truncated = false;
	let previousEnd = 0;
	for (const match of text.matchAll(new RegExp(literal, 'giu'))) {
		const matchStart = match.index ?? 0;
		const matchEnd = matchStart + match[0].length;
		if (matchEnd <= previousEnd) continue;
		if (excerpts.length === MAX_MATCHES_PER_PAGE) {
			truncated = true;
			break;
		}
		const start = Math.max(previousEnd, matchStart - MATCH_SURROUNDING_CHARS);
		const end = Math.min(text.length, matchEnd + MATCH_SURROUNDING_CHARS);
		excerpts.push(`${start > 0 ? '…' : ''}${text.slice(start, end)}${end < text.length ? '…' : ''}`);
		previousEnd = end;
	}
	return { page, source, excerpts, truncated };
}

function fitScan(width: number, height: number, preferredScale: number) {
	if (!Number.isFinite(width) || !Number.isFinite(height) || width <= 0 || height <= 0) {
		throw new Error('The scan has no visible area.');
	}
	return Math.min(preferredScale, MAX_OCR_SIDE / Math.max(width, height), Math.sqrt(MAX_OCR_PIXELS / width / height));
}

function createScanCanvas(width: number, height: number) {
	const canvas = document.createElement('canvas');
	canvas.width = Math.max(1, Math.floor(width));
	canvas.height = Math.max(1, Math.floor(height));
	const context = canvas.getContext('2d', { alpha: false });
	if (!context) throw new Error('The browser could not create a canvas for OCR.');
	context.fillStyle = '#fff';
	context.fillRect(0, 0, canvas.width, canvas.height);
	return { canvas, context };
}

async function recognize(canvas: HTMLCanvasElement, ocr: OcrSession, signal: AbortSignal) {
	const lines = await ocr.recognize(canvas, null, signal, signal);
	return lines.map(({ text }) => text).join('\n');
}

async function readScan(file: Blob, signal: AbortSignal): Promise<string> {
	const header = String.fromCharCode(...new Uint8Array(await file.slice(0, 12).arrayBuffer()));
	if (!header.startsWith('\x89PNG\r\n\x1a\n') && !header.startsWith('\xff\xd8\xff') &&
		!(header.startsWith('RIFF') && header.slice(8, 12) === 'WEBP') &&
		!header.startsWith('BM') && !header.startsWith('GIF87a') && !header.startsWith('GIF89a')) {
		throw new Error('Choose a PNG, JPEG, WebP, BMP or GIF scan.');
	}
	signal.throwIfAborted();
	const bitmap = await createImageBitmap(file);
	const ocr = new OcrSession();
	try {
		signal.throwIfAborted();
		const { width, height } = bitmap;
		requireCanvasSize(width, height);
		const scale = fitScan(width, height, 1);
		const { canvas, context } = createScanCanvas(width * scale, height * scale);
		try {
			context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
			return await recognize(canvas, ocr, signal);
		} finally {
			canvas.width = canvas.height = 0;
		}
	} finally {
		bitmap.close();
		ocr.dispose();
	}
}

async function readPdfPageWithOcr(page: PDFPageProxy, ocr: OcrSession, signal: AbortSignal) {
	const dimensions = page.getViewport({ scale: 1 });
	const viewport = page.getViewport({ scale: fitScan(dimensions.width, dimensions.height, 3) });
	const { canvas, context } = createScanCanvas(viewport.width, viewport.height);
	try {
		signal.throwIfAborted();
		await page.render({ canvas, canvasContext: context, viewport }).promise;
		return await recognize(canvas, ocr, signal);
	} finally {
		canvas.width = canvas.height = 0;
	}
}

async function readPdf(
	file: Blob,
	fileName: string,
	startPage: number,
	requestedEnd: number | undefined,
	query: string,
	forceOcr: boolean,
	signal: AbortSignal
): Promise<LocalDocumentResult> {
	const [pdfJs, data] = await Promise.all([loadPdfJs(), file.arrayBuffer()]);
	signal.throwIfAborted();
	const task = pdfJs.getDocument({ data, isEvalSupported: false, maxImageSize: 40_000_000 });
	let destruction: Promise<void> | undefined;
	const destroy = () => destruction ??= task.destroy().catch(() => {});
	const abort = () => void destroy();
	signal.addEventListener('abort', abort, { once: true });
	const ocr = new OcrSession();
	try {
		const pdf = await task.promise;
		if (startPage > pdf.numPages) throw new Error(`This PDF has ${pdf.numPages} pages.`);
		const targetEnd = Math.min(requestedEnd ?? (query ? pdf.numPages : startPage), pdf.numPages);
		const limit = Math.min(targetEnd, startPage + MAX_PAGES_PER_CALL - 1);
		const pages: PageExcerpt[] = [];
		const warnings: PageWarning[] = [];
		let pageNumber = startPage;
		let ocrCalls = 0;
		let ocrError: string | undefined;
		for (; pageNumber <= limit; pageNumber++) {
			signal.throwIfAborted();
			const page = await pdf.getPage(pageNumber);
			try {
				const content = await page.getTextContent();
				let value = content.items.map((item) => 'str' in item ? item.str : '').join(' ').trim();
				let source: PageExcerpt['source'] = 'text';
				if (forceOcr || !value) {
					if (ocrCalls >= MAX_OCR_PAGES_PER_CALL) break;
					if (!ocrError) {
						ocrCalls++;
						try {
							const recognized = await readPdfPageWithOcr(page, ocr, signal);
							if (recognized || !value) {
								value = recognized;
								source = 'ocr';
							}
							if (!recognized.trim()) warnings.push({ page: pageNumber, message: 'OCR recognized no text.' });
						} catch (error) {
							signal.throwIfAborted();
							const message = error instanceof Error ? error.message : 'OCR could not read the page.';
							if (message.startsWith('Local OCR is unavailable.')) ocrError = message;
							warnings.push({ page: pageNumber, message });
						}
					} else warnings.push({ page: pageNumber, message: ocrError });
				}
				const result = formatPage(pageNumber, source, value, query);
				if (result.excerpts.length) pages.push(result);
			} finally {
				page.cleanup();
			}
		}
		return {
			file: fileName, totalPages: pdf.numPages, startPage, endPage: pageNumber - 1,
			nextPage: pageNumber <= targetEnd ? pageNumber : undefined, pages, warnings
		};
	} catch (error) {
		signal.throwIfAborted();
		throw error;
	} finally {
		signal.removeEventListener('abort', abort);
		ocr.dispose();
		await destroy();
	}
}

export async function readLocalDocument(
	file: Blob,
	fileName: string,
	options: LocalDocumentOptions = {}
): Promise<LocalDocumentResult> {
	if (!isLocalDocument(fileName, file.type)) throw new Error('Choose a PDF or a supported image scan.');
	if (!file.size || file.size > LOCAL_DOCUMENT_MAX_BYTES) throw new Error('Choose a non-empty document up to 100 MiB.');
	const { startPage = 1, endPage, forceOcr = false } = options;
	const signal = options.signal ?? new AbortController().signal;
	signal.throwIfAborted();
	if (!Number.isSafeInteger(startPage) || startPage < 1 ||
		(endPage !== undefined && (!Number.isSafeInteger(endPage) || endPage < startPage))) {
		throw new Error('Use a valid one-based page range.');
	}
	const query = normalizeText(options.query ?? '');
	if (query.length > MAX_DOCUMENT_QUERY_LENGTH) throw new Error('Use a search phrase up to 200 characters.');
	if (isPdf(fileName, file.type)) return readPdf(file, fileName, startPage, endPage, query, forceOcr, signal);
	if (startPage !== 1) throw new Error('An image scan has one page.');
	const text = await readScan(file, signal);
	const page = formatPage(1, 'ocr', text, query);
	return {
		file: fileName, totalPages: 1, startPage: 1, endPage: 1,
		pages: page.excerpts.length ? [page] : [],
		warnings: text.trim() ? [] : [{ page: 1, message: 'OCR recognized no text.' }]
	};
}
