import type { Rect } from './precision';

const clamp = (a: number) => Math.max(0, Math.min(1, a));

// Find a shadow / ridge pair in the unprinted margins on opposite sides.
// Track that same ridge in the scan BEFORE any old ink is inpainted.
// Coordinates are local to the source tile, independent of the replacement.
export function traceFolds(
	paper: ImageData, box: Rect, cracks: Float32Array, base: number
) {
	const { data, width: w, height: h } = paper;
	const wear = new Float32Array(w * h);
	const light = new Float32Array(w * h);
	if (base < 90 || box.height < 12) return { wear, light };
	const lum = (i: number) => (data[i * 4] + data[i * 4 + 1] * 2 + data[i * 4 + 2]) / 4;
	const radius = Math.max(2, Math.min(7, Math.round(box.height * 0.055)));

	function scan(vertical: boolean) {
		const along = vertical ? w : 1, across = vertical ? 1 : w;
		const size = vertical ? box.height : box.width;
		const first = vertical ? box.y : box.x;
		const start = vertical ? box.x : box.y;
		const width = vertical ? box.width : box.height;
		const limit = vertical ? w : h;
		const margin = Math.min(first, (vertical ? h : w) - first - size, Math.round(box.height * 0.21), 24);
		if (margin < 4 || size < 12) return;
		const index = (t: number, n: number) => (first + t) * along + (start + n) * across;
		const span = Math.min(8, Math.max(3, Math.ceil(radius * 1.6)));
		const lo = Math.max(0, span - start);
		const hi = Math.min(width, limit - start - span);
		if (hi <= lo) return;
		function anchor(edge: number, direction: number, sign: number) {
			let best = 0, position = -1;
			for (let n = lo; n < hi; n++) {
				let sum = 0, count = 0;
				for (let j = 0; j < margin; j++) {
					const i = index(edge + j * direction, n);
					let bright = 0, dark = 0;
					for (let k = 1; k <= radius; k++) {
						bright += lum(i + sign * k * across) / radius;
						dark += lum(i - sign * k * across) / radius;
					}
					// Ignore solid rules and neighbouring letters.
					if (bright < base - 21 || dark < base * 0.39) continue;
					if (bright - dark > 18) count++;
					sum += Math.min(95, bright - dark);
				}
				const value = sum / margin;
				if (count >= margin * 0.55 && value > best) {
					best = value;
					position = n;
				}
			}
			return { position, best };
		}
		const pairs = [-1, 1].map(sign => {
			const a = anchor(-1, -1, sign), b = anchor(size, 1, sign);
			return { a, b, sign, strength: Math.min(a.best, b.best) };
		}).filter(p => p.strength >= 23 && Math.abs(p.b.position - p.a.position) < (size + margin) * 0.65);
		if (!pairs.length) return;
		const { a, b, sign, strength } = pairs.sort((p, q) => q.strength - p.strength)[0];
		const slope = (b.position - a.position) / (size + margin);
		const predicted = (t: number) => a.position + (t + margin / 2) * slope;
		// A narrow dynamic-programming search follows actual toner breaks
		// and continues across short gaps. Penalise sudden turns and drift.
		const range = Math.min(10, radius + 3);
		const count = range * 2 + 1;
		const path = new Int8Array(size * count);
		let scores = new Float32Array(count);
		const next = new Float32Array(count);
		for (let t = 0; t < size; t++) {
			const ref = Math.round(predicted(t));
			for (let k = 0; k < count; k++) {
				const n = ref + k - range;
				if (n < lo || n >= hi) { next[k] = -Infinity; continue; }
				const i = index(t, n);
				const v = lum(i), left = lum(i - sign * radius * across), right = lum(i + sign * radius * across);
				const ridge = left > base * 0.4 && right > base * 0.7
					? clamp((v - left - 12) / 65) : 0;
				let best = -Infinity, from = k;
				for (let j = Math.max(0, k - 2); j <= Math.min(count - 1, k + 2); j++) {
					const cost = scores[j] - Math.abs(k - j) * 0.34;
					if (cost > best) { best = cost; from = j; }
				}
				next[k] = best + Math.max(ridge, 1.8 * cracks[i]) - 0.029 * (k - range) ** 2;
				path[t * count + k] = from;
			}
			scores.set(next);
		}
		let k = scores.indexOf(Math.max(...scores));
		const confidence = 0.52 + 0.28 * clamp((strength - 23) / 43);
		const sigma = Math.max(0.68, Math.min(1.5, box.height * 0.012));
		for (let t = size - 1; t >= 0; t--) {
			const center = Math.round(predicted(t)) + k - range;
			k = path[t * count + k];
			const i = index(t, center);
			for (let d = -span; d <= span; d++) {
				const j = i + d * across;
				const core = Math.exp(-0.5 * (d / sigma) ** 2);
				const valley = Math.exp(-0.5 * ((d * sign + radius) / radius) ** 2);
				wear[j] = Math.max(wear[j], core * Math.max(confidence, cracks[i]));
				const change = (core * 24 - valley * 29) * confidence;
				if (Math.abs(change) > Math.abs(light[j])) light[j] = change;
			}
		}
	}
	scan(true);
	scan(false);
	return { wear, light };
}
