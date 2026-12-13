import { createPagePdf } from './pdf-export';

const MAX_FILE_BYTES = 100 * 1024 * 1024;
const MAX_SIDE = 8192;
const MAX_PIXELS = 40_000_000;
const IMAGE_POINTS_PER_PIXEL = 72 / 96;

export type GraphicPage = {
	canvas: HTMLCanvasElement;
	pages: number;
	/** Physical size in PDF points, including page rotation. */
	pageWidth: number;
	pageHeight: number;
};

function requireCanvasSize(width: number, height: number) {
	if (width < 1 || height < 1) {
		throw new Error('The image has no visible area.');
	}

	if (width > MAX_SIDE || height > MAX_SIDE || width * height > MAX_PIXELS) {
		throw new Error('Choose an image up to 40 megapixels and 8192 pixels per side.');
	}
}

function createSurface(width: number, height: number) {
	requireCanvasSize(width, height);

	const canvas = document.createElement('canvas');

	canvas.width = width;
	canvas.height = height;

	const context = canvas.getContext('2d');

	if (!context) {
		throw new Error('The browser could not create an editing canvas. Try a smaller file.');
	}

	return { canvas, context };
}

async function loadImage(file: File): Promise<GraphicPage> {
	const image = new Image();
	const url = URL.createObjectURL(file);

	try {
		await new Promise<void>((resolve, reject) => {
			image.onload = () => resolve();
			image.onerror = () => reject(new Error('The browser could not read this image.'));
			image.src = url;
		});

		const { canvas, context } = createSurface(image.naturalWidth, image.naturalHeight);

		context.drawImage(image, 0, 0);

		return {
			canvas,
			pageHeight: canvas.height * IMAGE_POINTS_PER_PIXEL,
			pages: 1,
			pageWidth: canvas.width * IMAGE_POINTS_PER_PIXEL
		};
	} finally {
		URL.revokeObjectURL(url);
	}
}

function requirePageSize(width: number, height: number) {
	if (![width, height].every((n) => Number.isFinite(n) && n > 0 && n <= 14_400)) {
		throw new Error('Invalid PDF page size. The maximum is 200 inches per side.');
	}
}

async function loadPdfPage(file: File, pageNumber: number): Promise<GraphicPage> {
	// Keep PDF.js and its DOM dependencies out of server-side rendering.
	const { loadPdfJs } = await import('$lib/utils/pdf-processing');
	const [pdfjs, data] = await Promise.all([loadPdfJs(), file.arrayBuffer()]);
	const task = pdfjs.getDocument({
		canvasMaxAreaInBytes: MAX_PIXELS * 4,
		data,
		isEvalSupported: false,
		maxImageSize: 64_000_000,
		stopAtErrors: true,
		useWorkerFetch: false
	});

	try {
		const pdf = await task.promise;

		if (pageNumber > pdf.numPages) {
			throw new RangeError('Choose a page between 1 and ' + pdf.numPages + '.');
		}

		const page = await pdf.getPage(pageNumber);
		const { height, width } = page.getViewport({ scale: 1 });

		requirePageSize(width, height);

		// Aim for a 300 dpi scan. Larger paper still fits the same canvas budget.
		const scale = Math.min(
			300 / 72,
			MAX_SIDE / Math.max(width, height),
			Math.sqrt(MAX_PIXELS / (width * height))
		);
		const viewport = page.getViewport({ scale });
		const { canvas, context } = createSurface(
			Math.floor(viewport.width),
			Math.floor(viewport.height)
		);

		await page.render({
			canvas,
			canvasContext: context,
			transform: [canvas.width / viewport.width, 0, 0, canvas.height / viewport.height, 0, 0],
			viewport
		}).promise;

		return { canvas, pageHeight: height, pages: pdf.numPages, pageWidth: width };
	} catch (error) {
		if (error instanceof Error && error.name === 'PasswordException') {
			throw new Error('Open an unlocked copy of this password-protected PDF.');
		}

		if (error instanceof Error && error.message.includes('Image exceeded maximum allowed size')) {
			throw new Error('An embedded scan exceeds 64 megapixels. Choose a smaller scan.');
		}

		if (error instanceof pdfjs.InvalidPDFException) {
			throw new Error('The PDF is damaged or incomplete. Choose another copy.');
		}

		throw error;
	} finally {
		await task.destroy();
	}
}

/** Open one page locally. Page numbers start at 1. */
export async function loadGraphic(file: File, page = 1): Promise<GraphicPage> {
	if (!file.size || file.size > MAX_FILE_BYTES) {
		throw new Error('Choose a non-empty file up to 100 MiB.');
	}

	if (!Number.isInteger(page) || page < 1) {
		throw new RangeError('Page numbers start at 1.');
	}

	// Clipboard files and local files can have empty or inaccurate MIME types.
	const header = String.fromCharCode(...new Uint8Array(await file.slice(0, 1024).arrayBuffer()));

	if (
		header.startsWith('\x89PNG\r\n\x1a\n') ||
		header.startsWith('\xff\xd8\xff') ||
		(header.startsWith('RIFF') && header.slice(8, 12) === 'WEBP')
	) {
		if (page !== 1) {
			throw new RangeError('Images have only one page.');
		}

		return loadImage(file);
	}

	if (header.includes('%PDF-')) {
		return loadPdfPage(file, page);
	}

	throw new Error('Choose a PNG, JPEG, WebP or PDF file.');
}

/** Export only the edited canvas. No source PDF bytes, hidden text or annotations are retained. */
export async function exportGraphic(
	canvas: HTMLCanvasElement,
	format: 'png' | 'pdf',
	pageWidth = canvas.width * IMAGE_POINTS_PER_PIXEL,
	pageHeight = canvas.height * IMAGE_POINTS_PER_PIXEL
): Promise<Blob> {
	requireCanvasSize(canvas.width, canvas.height);

	if (format === 'pdf') {
		requirePageSize(pageWidth, pageHeight);

		return createPagePdf(canvas, pageWidth, pageHeight);
	}

	return new Promise((resolve, reject) => {
		canvas.toBlob((blob) => {
			if (blob) resolve(blob);
			else reject(new Error('The browser could not export this PNG. Try a smaller image.'));
		}, 'image/png');
	});
}
