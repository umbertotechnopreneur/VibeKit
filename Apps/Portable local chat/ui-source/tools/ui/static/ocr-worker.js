// Local PP-OCRv5 detection and Latin recognition. Terminating this worker cancels
// a running scan without transferring the full-resolution page a second time.
const asset = (name) => new URL('./ocr/' + name, self.location.href).href;
const progress = (message) => self.postMessage({ progress: message });

function surface(width, height) {
	const canvas = new OffscreenCanvas(width, height);
	const ctx = canvas.getContext('2d', { alpha: false, willReadFrequently: true });
	if (!ctx) throw new Error('The browser cannot prepare images for OCR.');
	ctx.imageSmoothingQuality = 'high';
	ctx.fillStyle = '#fff';
	return ctx;
}

async function run(ort, session, values, shape) {
	const input = new ort.Tensor('float32', values, shape);
	const name = session.outputNames[0];
	try {
		const output = await session.run({ [session.inputNames[0]]: input }, [name]);
		return output[name];
	} finally {
		input.dispose();
	}
}

// A connected DB text kernel is smaller than its text. Estimate the baseline from
// its moments, then expand the oriented rectangle by the model's unclip ratio.
function textRegion(indices, count, width, sx, sy, bitmap) {
	let x = 0, y = 0, xx = 0, xy = 0, yy = 0;
	for (let i = 0; i < count; i++) {
		const px = indices[i] % width;
		const py = Math.floor(indices[i] / width);
		x += px;
		y += py;
		xx += px * px;
		xy += px * py;
		yy += py * py;
	}
	xx -= x * x / count;
	xy -= x * y / count;
	yy -= y * y / count;
	let angle = xx > 2 * yy ? Math.atan2(2 * xy, xx - yy) / 2 : 0;
	if (Math.abs(angle) > 0.45 || Math.abs(angle) < 0.005) angle = 0;
	const cos = Math.cos(angle);
	const sin = Math.sin(angle);
	let left = Infinity, right = -Infinity, top = Infinity, bottom = -Infinity;
	for (let i = 0; i < count; i++) {
		const px = indices[i] % width + 0.5;
		const py = Math.floor(indices[i] / width) + 0.5;
		const u = px * cos + py * sin;
		const v = py * cos - px * sin;
		left = Math.min(left, u);
		top = Math.min(top, v);
		right = Math.max(right, u);
		bottom = Math.max(bottom, v);
	}
	const w = right - left + 1;
	const h = bottom - top + 1;
	if (w < 2 || h < 3 || h > 6 * w || count < w * h * 0.18) return null;
	const pad = 0.5 + (1.5 * w * h) / (2 * (w + h));
	left -= pad;
	top -= pad;
	right += pad;
	bottom += pad;
	// Convert all four corners back to source pixels. Keep the rotation for the
	// recognizer and return a clipped axis-aligned selection to the editor.
	const x0 = Math.max(0, Math.floor((left * cos - Math.max(top * sin, bottom * sin)) * sx));
	const y0 = Math.max(0, Math.floor((top * cos + Math.min(left * sin, right * sin)) * sy));
	const x1 = Math.min(bitmap.width, Math.ceil((right * cos - Math.min(top * sin, bottom * sin)) * sx));
	const y1 = Math.min(bitmap.height, Math.ceil((bottom * cos + Math.max(left * sin, right * sin)) * sy));
	if (x1 <= x0 || y1 <= y0) return null;
	const box = { x: x0, y: y0, width: x1 - x0, height: y1 - y0 };
	const pixelWidth = (right - left) * Math.hypot(cos * sx, sin * sy);
	const pixelHeight = (bottom - top) * Math.hypot(sin * sx, cos * sy);
	const size = Math.max(1, Math.min(3200, Math.ceil(48 * pixelWidth / pixelHeight)));
	const u = size / (right - left);
	const v = 48 / (bottom - top);
	const transform = [u * cos / sx, -v * sin / sx, u * sin / sy, v * cos / sy, -u * left, -v * top];
	return { box, size, transform };
}

function components(probabilities, width, height, bitmap) {
	const sx = bitmap.width / width;
	const sy = bitmap.height / height;
	const queue = new Uint32Array(width * height);
	const regions = [];
	// Consume the output map in place. A queued pixel cannot enter a second
	// component, and an iterative eight-neighbor traversal avoids deep recursion.
	for (let i = 0; i < probabilities.length; i++) {
		if (!(probabilities[i] > 0.3)) continue;
		let score = probabilities[i];
		let count = 1;
		queue[0] = i;
		probabilities[i] = 0;
		for (let head = 0; head < count; head++) {
			const p = queue[head];
			const x = p % width;
			const y = Math.floor(p / width);
			const x0 = Math.max(0, x - 1);
			const x1 = Math.min(width - 1, x + 1);
			for (let row = Math.max(0, y - 1); row <= Math.min(height - 1, y + 1); row++) {
				for (let q = row * width + x0; q <= row * width + x1; q++) {
					if (!(probabilities[q] > 0.3)) continue;
					score += probabilities[q];
					queue[count++] = q;
					probabilities[q] = 0;
				}
			}
		}
		if (count < 8 || score / count < 0.6) continue;
		const region = textRegion(queue, count, width, sx, sy, bitmap);
		if (region) regions.push(region);
		if (regions.length >= 1000) break;
	}
	return regions;
}

async function detect(ort, session, bitmap) {
	const scale = Math.min(1, 1536 / Math.max(bitmap.width, bitmap.height));
	const width = 32 * Math.max(1, Math.round(bitmap.width * scale / 32));
	const height = 32 * Math.max(1, Math.round(bitmap.height * scale / 32));
	const ctx = surface(width, height);
	ctx.fillRect(0, 0, width, height);
	ctx.drawImage(bitmap, 0, 0, width, height);
	const p = ctx.getImageData(0, 0, width, height).data;
	const n = width * height;
	const values = new Float32Array(3 * n);
	// Both official exports use planar BGR, while Canvas 2D provides RGBA.
	for (let i = 0; i < n; i++) {
		values[i] = (p[4 * i + 2] / 255 - 0.485) / 0.229;
		values[i + n] = (p[4 * i + 1] / 255 - 0.456) / 0.224;
		values[i + 2 * n] = (p[4 * i] / 255 - 0.406) / 0.225;
	}
	const result = await run(ort, session, values, [1, 3, height, width]);
	try {
		const dims = result.dims;
		const w = dims.at(-1);
		const h = dims.at(-2);
		if (!w || !h || w * h !== result.data.length || w * h > n) {
			throw new Error('Unexpected OCR detection output.');
		}
		return components(result.data, w, h, bitmap);
	} finally {
		result.dispose();
	}
}

function decode(values, start, steps, classes, dictionary) {
	let text = '';
	let total = 0;
	let count = 0;
	let previous = 0;
	for (let t = 0; t < steps; t++) {
		const i = start + t * classes;
		let best = 0;
		for (let c = 1; c < classes; c++) {
			if (values[i + c] > values[i + best]) best = c;
		}
		// Collapse adjacent repetitions, retaining duplicates separated by blank.
		if (best !== 0 && best !== previous) {
			text += dictionary[best - 1];
			total += values[i + best];
			count++;
		}
		previous = best;
	}
	return { text: text.trim(), confidence: count ? total / count : 0 };
}

function readingOrder(lines) {
	const middle = ({ box }) => box.y + box.height / 2;
	lines.sort((a, b) => middle(a) - middle(b));
	const rows = [];
	let row;
	for (const line of lines) {
		if (!row || middle(line) - row.y > 0.48 * Math.min(row.height, line.box.height)) {
			row = { y: middle(line), height: line.box.height, items: [] };
			rows.push(row);
		}
		row.items.push(line);
	}
	return rows.flatMap(({ items }) => items.sort((a, b) => a.box.x - b.box.x));
}

async function recognize(ort, session, bitmap, regions, dictionary) {
	const ctx = surface(3200, 48);
	const shape = session.inputMetadata?.[0]?.shape;
	const batchSize = typeof shape?.[0] === 'string' ? 4 : 1;
	const fixed = typeof shape?.[3] === 'number' && shape[3] > 0 ? shape[3] : 0;
	const lines = [];
	// Group similar aspect ratios. The recognizer expects right padding with
	// normalized zeros and supports wider inputs for long lines of small print.
	regions.sort((a, b) => a.size - b.size);
	for (let i = 0; i < regions.length; i += batchSize) {
		const batch = regions.slice(i, i + batchSize);
		const width = fixed || Math.max(320, 32 * Math.ceil(batch.at(-1).size / 32));
		const n = width * 48;
		const values = new Float32Array(3 * n * batch.length);
		for (let b = 0; b < batch.length; b++) {
			const { box, size, transform } = batch[b];
			const w = Math.min(size, width);
			ctx.fillRect(0, 0, w, 48);
			ctx.save();
			ctx.scale(w / size, 1);
			ctx.transform(...transform);
			ctx.drawImage(bitmap, box.x, box.y, box.width, box.height, box.x, box.y, box.width, box.height);
			ctx.restore();
			const p = ctx.getImageData(0, 0, w, 48).data;
			for (let y = 0; y < 48; y++) {
				for (let x = 0; x < w; x++) {
					const k = 4 * (y * w + x);
					const j = b * 3 * n + y * width + x;
					values[j] = p[k + 2] / 127.5 - 1;
					values[j + n] = p[k + 1] / 127.5 - 1;
					values[j + 2 * n] = p[k] / 127.5 - 1;
				}
			}
		}
		const result = await run(ort, session, values, [batch.length, 3, 48, width]);
		try {
			const [samples, steps, classes] = result.dims;
			if (samples !== batch.length || !steps || classes !== dictionary.length + 1) {
				throw new Error('The OCR recognition model and character dictionary do not match.');
			}
			for (let b = 0; b < batch.length; b++) {
				const line = decode(result.data, b * steps * classes, steps, classes, dictionary);
				if (line.text && line.confidence >= 0.5) lines.push({ ...line, box: batch[b].box });
			}
		} finally {
			result.dispose();
		}
		const done = i + batch.length;
		if (done % 4 === 0 || done === regions.length) progress(`Reading text · ${done} / ${regions.length}`);
	}
	return readingOrder(lines);
}

let ort;
let detector;
let recognizer;
let dictionary;
let reading = false;
const sessionOptions = { executionProviders: ['wasm'], logSeverityLevel: 4 };

self.onmessage = async ({ data: { bitmap } }) => {
	if (reading) {
		bitmap?.close();
		self.postMessage({ error: 'OCR is already reading this document.' });
		return;
	}
	reading = true;
	try {
		if (!bitmap?.width || !bitmap.height) throw new Error('The OCR page is empty.');
		progress('Locating text on the page');
		if (!ort) {
			progress('Starting ONNX runtime');
			ort = await import('./ocr/ort.js');
			ort.env.logLevel = 'fatal';
			ort.env.wasm.numThreads = 1;
			ort.env.wasm.wasmPaths = { wasm: asset('ort-wasm-simd-threaded.wasm') };
		}
		if (!detector) {
			progress('Loading text detector');
			detector = await ort.InferenceSession.create(asset('det.onnx'), sessionOptions);
		}
		progress('Detecting text regions');
		const regions = await detect(ort, detector, bitmap);
		if (!regions.length) {
			self.postMessage({ lines: [] });
			return;
		}
		if (!dictionary) {
			progress('Reading alphabet');
			const response = await fetch(asset('dict.json'), { mode: 'same-origin' });
			if (!response.ok) throw new Error('OCR character dictionary unavailable.');
			const characters = await response.json();
			if (!Array.isArray(characters) || !characters.every((char) => typeof char === 'string')) {
				throw new Error('Invalid OCR character dictionary.');
			}
			dictionary = characters;
		}
		if (!recognizer) {
			progress('Loading recognition model');
			recognizer = await ort.InferenceSession.create(asset('rec.onnx'), sessionOptions);
		}
		progress(`Reading text · 0 / ${regions.length}`);
		const lines = await recognize(ort, recognizer, bitmap, regions, dictionary);
		progress('Sorting reading order');
		self.postMessage({ lines });
	} catch (error) {
		self.postMessage({ error: String(error).slice(0, 300) });
	} finally {
		bitmap?.close();
		reading = false;
	}
};
