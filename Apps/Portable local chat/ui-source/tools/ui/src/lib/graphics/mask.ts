import type { Rect } from './precision';

export type MaskTool = 'brush' | 'subtract' | 'smart';
export type MaskPoint = { x: number; y: number };

const tint = '#f23169';

function context(canvas: HTMLCanvasElement) {
	const ctx = canvas.getContext('2d', { willReadFrequently: true });
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	return ctx;
}

/** The working overlay is separate from both the graphic and the last committed mask. */
export function showMask(overlay: HTMLCanvasElement, mask: HTMLCanvasElement | null) {
	const ctx = context(overlay);
	ctx.clearRect(0, 0, overlay.width, overlay.height);
	if (!mask) return;
	ctx.save();
	ctx.drawImage(mask, 0, 0);
	ctx.globalCompositeOperation = 'source-in';
	ctx.fillStyle = tint;
	ctx.fillRect(0, 0, overlay.width, overlay.height);
	ctx.restore();
}

export function brush(
	overlay: HTMLCanvasElement,
	from: MaskPoint,
	to: MaskPoint,
	size: number,
	subtract: boolean
) {
	const ctx = context(overlay);
	ctx.save();
	ctx.globalCompositeOperation = subtract ? 'destination-out' : 'source-over';
	ctx.fillStyle = ctx.strokeStyle = tint;
	ctx.lineWidth = Math.max(1, size);
	ctx.lineCap = 'round';
	ctx.beginPath();
	if (from.x === to.x && from.y === to.y) {
		ctx.arc(to.x + 0.5, to.y + 0.5, ctx.lineWidth / 2, 0, 2 * Math.PI);
		ctx.fill();
	} else {
		ctx.moveTo(from.x + 0.5, from.y + 0.5);
		ctx.lineTo(to.x + 0.5, to.y + 0.5);
		ctx.stroke();
	}
	ctx.restore();
}

/** Add the connected component around the seed. Compare against both the original
 * color and the adjacent pixel so a gradual shade change can stop at a hard edge. */
export function selectContour(
	source: HTMLCanvasElement,
	overlay: HTMLCanvasElement,
	seed: MaskPoint,
	tolerance: number
) {
	const { width, height } = source;
	if (width !== overlay.width || height !== overlay.height) {
		throw new Error('The original and preview must have matching dimensions.');
	}
	const ctx = context(overlay);
	const pixels = context(source).getImageData(0, 0, width, height).data;
	const state = new Uint8Array(width * height); // 0 unseen, 1 queued, 2 filled
	const origin = seed.y * width + seed.x;
	const stack = [origin];
	const edge = Math.max(12, tolerance * (0.5 + tolerance / 510));
	function matches(i: number, adjacent: number) {
		if (state[i] === 2) return false;
		for (let c = 0; c < 4; c++) {
			const value = pixels[4 * i + c];
			if (
				Math.abs(value - pixels[4 * origin + c]) > tolerance ||
				Math.abs(value - pixels[4 * adjacent + c]) > edge
			)
				return false;
		}
		return true;
	}
	// Queue the beginning of each connected run instead of every individual pixel.
	ctx.fillStyle = tint;
	while (stack.length) {
		const i = stack.pop()!;
		if (state[i] === 2) continue;
		const row = Math.floor(i / width);
		let left = i;
		let right = i;
		while (left > row * width && matches(left - 1, left)) left--;
		while (right + 1 < (row + 1) * width && matches(right + 1, right)) right++;
		state.fill(2, left, right + 1);
		ctx.fillRect(left - row * width, row, right - left + 1, 1);
		for (let dy = -1; dy <= 1; dy += 2) {
			if (row + dy < 0 || row + dy >= height) continue;
			let run = false;
			for (let x = left; x <= right; x++) {
				const j = x + dy * width;
				const connected = matches(j, x);
				if (connected && !state[j] && (!run || !matches(j, j - 1))) {
					stack.push(j);
					state[j] = 1;
				}
				run = connected;
			}
		}
	}
}

/** Threshold antialiased brush edges and compute exact bounds in one stripwise pass. */
export function commitMask(overlay: HTMLCanvasElement): {
	mask: HTMLCanvasElement | null;
	box: Rect | null;
} {
	const { width, height } = overlay;
	const input = context(overlay);
	const mask = document.createElement('canvas');
	mask.width = width;
	mask.height = height;
	const output = context(mask);
	let left = width;
	let top = height;
	let right = 0;
	let bottom = 0;
	const rows = Math.max(1, Math.floor(524288 / width));
	for (let y = 0; y < height; y += rows) {
		const image = input.getImageData(0, y, width, Math.min(rows, height - y));
		const rgba = new Uint32Array(image.data.buffer);
		let touched = false;
		for (let i = 0; i < rgba.length; i++) {
			if (image.data[4 * i + 3] < 128) {
				rgba[i] = 0;
				continue;
			}
			rgba[i] = 0xffffffff;
			const x = i % width;
			const row = y + Math.floor(i / width);
			left = Math.min(left, x);
			top = Math.min(top, row);
			right = Math.max(right, x + 1);
			bottom = row + 1;
			touched = true;
		}
		if (touched) output.putImageData(image, 0, y);
	}
	if (!right) return { mask: null, box: null };
	return { mask, box: { x: left, y: top, width: right - left, height: bottom - top } };
}
