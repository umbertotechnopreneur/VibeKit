export type SampleBand = { left: number; right: number; baseline: number; height: number };

const clamp = (value: number, min: number, max: number) => Math.max(min, Math.min(max, value));

function spread(values: number[]) {
	if (values.length < 5) return 0;
	values.sort((a, b) => a - b);
	return (values[Math.floor(values.length * 0.85)] - values[Math.floor(values.length * 0.15)]) / 2;
}

// Sample the central body of the writing in short windows. Robust percentiles
// limit the influence of descenders, dots, punctuation and damaged paper.
export function measureHandVariation(
	ink: Uint8Array,
	width: number,
	bands: SampleBand[],
	xHeight: number,
	stroke: number
) {
	const baselines: number[] = [];
	const heights: number[] = [];
	const strokeWidths: number[] = [];
	const window = Math.max(8, Math.round(xHeight * 1.9));
	for (const band of bands) {
		for (let left = band.left; left + window <= band.right; left += window) {
			const top = Math.max(0, Math.round(band.baseline - xHeight * 1.45));
			const bottom = Math.min(ink.length / width - 1, Math.round(band.baseline + xHeight * 0.28));
			const rows = [];
			let runTotal = 0;
			let runs = 0;
			for (let y = top; y <= bottom; y++) {
				let count = 0;
				let run = 0;
				for (let x = left; x <= left + window; x++) {
					if (x < left + window && ink[y * width + x]) {
						count++;
						run++;
					} else if (run) {
						if (run < 2.4 * stroke) {
							runTotal += run;
							runs++;
						}
						run = 0;
					}
				}
				rows.push(count);
			}
			const strength = Math.max(...rows);
			if (strength < window * 0.12 || runs < 9) continue;
			const minInk = Math.max(2, strength * 0.32);
			const low = rows.findLastIndex((count) => count >= minInk);
			const high = rows.findIndex((count) => count >= minInk);
			if (low - high < xHeight * 0.5) continue;
			baselines.push((top + low - band.baseline) / xHeight);
			heights.push((low - high + 1) / xHeight);
			strokeWidths.push(runTotal / runs / stroke);
		}
	}
	return {
		drift: clamp(spread(baselines) * 1.45, 0.07, 0.19),
		height: clamp(spread(heights) * 0.8, 0.07, 0.16),
		pressure: clamp(spread(strokeWidths) * 2.2, 0.09, 0.24)
	};
}

// Interpolate bounded, independent changes along a line. Adjacent letters
// inherit the same motion, while successive words and lines vary.
export function variationField(rng: () => number, length: number, interval: number) {
	const knots = Array.from({ length: Math.ceil(length / interval) + 2 }, rng);
	return (position: number) => {
		const u = clamp(position / interval, 0, knots.length - 2);
		const index = Math.floor(u);
		const fraction = u - index;
		const blend = fraction ** 2 * (3 - 2 * fraction);
		return knots[index] + (knots[index + 1] - knots[index]) * blend;
	};
}
