import { AsyncZlib } from 'fflate';

function compressPixels(canvas: HTMLCanvasElement): Promise<Blob> {
	const context = canvas.getContext('2d');

	if (!context) {
		throw new Error('The browser could not read the edited image.');
	}

	// A full 40 MP scan would need an extra 160 MB just to read its pixels. Transfer
	// one strip at a time and wait for the local compressor before reading the next.
	const { width, height } = canvas;
	const rows = Math.max(1, Math.floor(524288 / width));
	return new Promise((resolve, reject) => {
		const chunks: Blob[] = [];
		const stream = new AsyncZlib({ level: 4 }, (error, compressed, final) => {
			if (error) {
				reject(new Error('Unable to compress the image for PDF export.'));
				return;
			}
			chunks.push(new Blob([compressed]));
			if (final) resolve(new Blob(chunks));
		});
		let y = 0;
		const next = () => {
			if (y >= height) return;
			try {
				const count = Math.min(rows, height - y);
				const { data } = context.getImageData(0, y, width, count);
				// Compact the copy to RGB over white. PNG exports retain transparency.
				const rgb = new Uint8Array(data.buffer, data.byteOffset, width * count * 3);
				for (let dst = 0, src = 0; src < data.length; src += 4) {
					const alpha = data[src + 3];
					for (let channel = 0; channel < 3; channel++) {
						const value = data[src + channel];
						rgb[dst++] = alpha === 255 ? value : 255 - Math.round(((255 - value) * alpha) / 255);
					}
				}
				y += count;
				stream.push(rgb, y === height);
			} catch (error) {
				stream.terminate();
				reject(error);
			}
		};
		stream.ondrain = next;
		next();
	});
}

/** A single raster page with a physical size independent of the image resolution. */
export async function createPagePdf(
	canvas: HTMLCanvasElement,
	pageWidth: number,
	pageHeight: number
): Promise<Blob> {
	const { height, width } = canvas;
	const w = pageWidth.toFixed(4);
	const h = pageHeight.toFixed(4);
	const image = await compressPixels(canvas);
	const draw = `q\n${w} 0 0 ${h} 0 0 cm\n/Im0 Do\nQ\n`;
	const objects = [
		new Blob(['1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n']),
		new Blob(['2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n']),
		new Blob([
			`3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${w} ${h}] `,
			'/Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n'
		]),
		new Blob([
			`4 0 obj\n<< /Type /XObject /Subtype /Image /Width ${width} /Height ${height} `,
			'/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode ',
			`/Length ${image.size} >>\nstream\n`,
			image,
			'\nendstream\nendobj\n'
		]),
		new Blob([`5 0 obj\n<< /Length ${draw.length} >>\nstream\n${draw}\nendstream\nendobj\n`])
	];
	const header = new Blob(['%PDF-1.4\n%âãÏÓ\n']);
	const count = objects.length + 1;

	// PDF cross-reference offsets count bytes, including the binary marker and image stream.
	let offset = header.size;
	let xref = `xref\n0 ${count}\n0000000000 65535 f \n`;

	for (const object of objects) {
		xref += `${String(offset).padStart(10, '0')} 00000 n \n`;
		offset += object.size;
	}

	const trailer = `trailer\n<< /Size ${count} /Root 1 0 R >>\nstartxref\n${offset}\n%%EOF\n`;

	return new Blob([header, ...objects, xref, trailer], { type: 'application/pdf' });
}
