import type { Rect } from './precision';

export type ScanOptions = {
	rotation: number;
	straighten: number;
	brightness: number;
	contrast: number;
	mode: 'color' | 'gray' | 'mono' | 'paper';
	threshold: number;
	sharpen: boolean;
	crop: boolean;
};

const radians = Math.PI / 180;

function limit(value: number, low: number, high: number) {
	return Math.min(high, Math.max(low, value));
}

function surface(width: number, height: number) {
	if (!(width > 0 && height > 0)) throw new Error('Select a visible area to scan.');
	if (width > 8192 || height > 8192 || width * height > 40_000_000) {
		throw new Error('Crop the page before rotating. The limit is 40 MP and 8192 pixels per side.');
	}
	const canvas = document.createElement('canvas');
	canvas.width = width;
	canvas.height = height;
	const ctx = canvas.getContext('2d', { willReadFrequently: true });
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	return ctx;
}

function luma(p: Uint8ClampedArray, i: number) {
	return (54 * p[i] + 183 * p[i + 1] + 19 * p[i + 2] + 128) >> 8;
}

function thumbnail(source: HTMLCanvasElement) {
	const scale = Math.min(1, 1000 / Math.max(source.width, source.height));
	const width = Math.max(1, Math.round(source.width * scale));
	const height = Math.max(1, Math.round(source.height * scale));
	const ctx = surface(width, height);
	ctx.fillStyle = '#fff';
	ctx.fillRect(0, 0, width, height);
	ctx.imageSmoothingQuality = 'high';
	ctx.drawImage(source, 0, 0, width, height);
	return ctx.getImageData(0, 0, width, height);
}

/** Find the clockwise correction that aligns the most horizontal ink edges. */
export function detectTilt(source: HTMLCanvasElement): number {
	const { data, width, height } = thumbnail(source);
	const points: number[] = [];
	const margin = Math.max(1, Math.round(Math.min(width, height) * 0.025));
	for (let y = margin; y < height - margin; y++) {
		for (let x = margin; x < width - margin; x++) {
			const i = 4 * (y * width + x);
			if (luma(data, i - 4 * width) - luma(data, i) > 36) points.push(x, y);
		}
	}
	if (points.length < 160) return 0;
	const pad = Math.ceil(width * 0.18);
	const rows = new Uint32Array(height + 2 * pad);
	const stride = 2 * Math.ceil(points.length / 60000);
	function score(angle: number) {
		rows.fill(0);
		const slope = Math.tan(angle * radians);
		for (let i = 0; i < points.length; i += stride) {
			rows[pad + points[i + 1] + Math.round(slope * points[i])]++;
		}
		let sum = 0;
		for (const n of rows) sum += n * n;
		return sum;
	}
	let best = 0;
	let angle = 0;
	let sum = 0;
	for (let i = -20; i <= 20; i++) {
		const value = score(i / 2);
		sum += value;
		if (value > best) {
			best = value;
			angle = i / 2;
		}
	}
	if (best < (sum / 41) * 1.08) return 0;
	const center = angle * 10;
	for (let i = Math.max(-100, center - 5); i <= Math.min(100, center + 5); i++) {
		const value = score(i / 10);
		if (value > best) {
			best = value;
			angle = i / 10;
		}
	}
	return angle;
}

// Estimate paper luminance from the bright portion of each tile. Interpolating
// between tile centers avoids visible seams and preserves colored handwriting.
function paperGain(source: HTMLCanvasElement) {
	const { data, width, height } = thumbnail(source);
	const nx = Math.max(1, Math.floor(width / 32));
	const ny = Math.max(1, Math.floor(height / 32));
	const grid = new Float32Array(nx * ny);
	const bins = new Uint32Array(256);
	for (let row = 0; row < ny; row++) {
		for (let col = 0; col < nx; col++) {
			bins.fill(0);
			let count = 0;
			for (
				let y = Math.floor((row * height) / ny);
				y < Math.floor(((row + 1) * height) / ny);
				y++
			) {
				for (
					let x = Math.floor((col * width) / nx);
					x < Math.floor(((col + 1) * width) / nx);
					x++
				) {
					bins[luma(data, 4 * (y * width + x))]++;
					count++;
				}
			}
			let level = 255;
			let bright = bins[level];
			while (level > 85 && bright < count * 0.2) bright += bins[--level];
			grid[row * nx + col] = level;
		}
	}
	const sx = nx / source.width;
	const sy = ny / source.height;
	return (x: number, y: number) => {
		const u = limit((x + 0.5) * sx - 0.5, 0, nx - 1);
		const v = limit((y + 0.5) * sy - 0.5, 0, ny - 1);
		const a = Math.floor(u);
		const b = Math.floor(v);
		const c = Math.min(a + 1, nx - 1);
		const d = Math.min(b + 1, ny - 1);
		const top = grid[b * nx + a] * (1 - (u - a)) + grid[b * nx + c] * (u - a);
		const bottom = grid[d * nx + a] * (1 - (u - a)) + grid[d * nx + c] * (u - a);
		return 257 / (top + (bottom - top) * (v - b));
	};
}

function enhance(ctx: CanvasRenderingContext2D, options: ScanOptions) {
	const { mode, sharpen } = options;
	const { width, height } = ctx.canvas;
	const gain = mode === 'paper' ? paperGain(ctx.canvas) : null;
	const contrast = limit(options.contrast, -100, 100) / 100;
	const slope = contrast < 0 ? 1 + contrast : 1 / (1 - 0.95 * contrast);
	const offset = 128 * (1 - slope) + limit(options.brightness, -100, 100) * 2.55;
	const threshold = limit(options.threshold, 0, 255);
	const above = new Int16Array(width);
	// Retain only the previous luminance row and one extra row below each strip.
	const rows = Math.max(1, Math.floor(524288 / width));
	for (let start = 0; start < height; start += rows) {
		const count = Math.min(rows, height - start);
		const image = ctx.getImageData(0, start, width, Math.min(count + 1, height - start));
		const p = image.data;
		for (let y = 0; y < count; y++) {
			let left = -1;
			for (let x = 0; x < width; x++) {
				const i = (y * width + x) * 4;
				const gray = luma(p, i);
				let edge = 0;
				if (sharpen) {
					const below = i + width * 4;
					if (
						left >= 0 &&
						above[x] >= 0 &&
						x + 1 < width &&
						start + y > 0 &&
						start + y + 1 < height &&
						p[i + 7] &&
						p[below + 3]
					) {
						edge = (4 * gray - left - above[x] - luma(p, i + 4) - luma(p, below)) * 0.18;
					}
					left = above[x] = p[i + 3] ? gray : -1;
				}
				if (mode === 'gray' || mode === 'mono') {
					const v = (gray + edge) * slope + offset;
					p[i] = p[i + 1] = p[i + 2] = mode === 'gray' ? v : v >= threshold ? 255 : 0;
				} else {
					const factor = gain ? gain(x, start + y) * slope : slope;
					for (let c = 0; c < 3; c++) p[i + c] = (p[i + c] + edge) * factor + offset;
				}
			}
		}
		ctx.putImageData(image, 0, start, 0, 0, width, count);
	}
}

export function adjustScan(
	source: HTMLCanvasElement,
	box: Rect | null,
	options: ScanOptions
): HTMLCanvasElement {
	if (options.crop && !box) throw new Error('Select the area to keep before cropping.');
	const crop = options.crop && box;
	const x = crop ? Math.max(0, Math.floor(crop.x)) : 0;
	const y = crop ? Math.max(0, Math.floor(crop.y)) : 0;
	const w = (crop ? Math.min(source.width, Math.ceil(crop.x + crop.width)) : source.width) - x;
	const h = (crop ? Math.min(source.height, Math.ceil(crop.y + crop.height)) : source.height) - y;
	if (w < 1 || h < 1) throw new Error('Select a visible area to scan.');
	const angle =
		(Math.round(options.rotation / 90) * 90 + limit(options.straighten, -10, 10)) * radians;
	const cos = Math.abs(Math.cos(angle));
	const sin = Math.abs(Math.sin(angle));
	const width = Math.ceil(w * cos + h * sin - 1e-7);
	const height = Math.ceil(h * cos + w * sin - 1e-7);
	const ctx = surface(width, height);
	ctx.translate(width / 2, height / 2);
	ctx.rotate(angle);
	ctx.imageSmoothingQuality = 'high';
	ctx.drawImage(source, x, y, w, h, -w / 2, -h / 2, w, h);
	if (options.mode !== 'color' || options.brightness || options.contrast || options.sharpen) {
		enhance(ctx, options);
	}
	if (options.straighten) {
		// Fill only the new corners, keeping transparency inside the original PNG.
		const size = width + height;
		ctx.globalCompositeOperation = 'destination-over';
		ctx.rect(-size, -size, 2 * size, 2 * size);
		ctx.rect(-w / 2, -h / 2, w, h);
		ctx.fillStyle = '#fff';
		ctx.fill('evenodd');
	}
	return ctx.canvas;
}
