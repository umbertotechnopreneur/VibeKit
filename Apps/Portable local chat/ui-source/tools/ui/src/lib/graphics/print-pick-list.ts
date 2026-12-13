import type { PickList } from './pick-list';
import { report } from './progress';

export function pickListLayout(sheet: PickList) {
	return {
		x: [148, 609, 916, 1184, 1402],
		pitch: Math.min(141, 465 / sheet.rows.length),
		angle: sheet.flat ? 0 : (sheet.worn ? -1.7 : -0.6) * Math.PI / 180
	};
}

// This is a printer for the warehouse template. It has no image input.
// Typeset all fields together so scanner effects cross ink and paper alike.
function surface(width: number, height: number) {
	const canvas = document.createElement('canvas');
	canvas.width = width;
	canvas.height = height;
	const ctx = canvas.getContext('2d');
	if (!ctx) throw new Error('Canvas 2D is unavailable.');
	return ctx;
}

export function printVariant(attempt: number) {
	const family = ['Consolas', 'Courier New', 'Arial', 'Verdana'][(attempt - 1) % 4] ?? 'Arial';
	const spacing = [0, 1, 2.5, 3.5][Math.floor(attempt / 4)] ?? 0;
	return { family, spacing };
}

function plate(sheet: PickList, attempt: number, uncertain: Set<number>) {
	const page = surface(1510, 2010);
	const fill = page.createLinearGradient(0, 0, 1510, 210);
	fill.addColorStop(0, '#f7f7f5');
	fill.addColorStop(1, '#fff');
	page.fillStyle = fill;
	page.fillRect(0, 0, 1510, 2010);
	page.textBaseline = 'alphabetic';
	function text(value: string, x: number, y: number, size: number, max: number,
		bold = false, gray = 36, family = 'Arial') {
		page.fillStyle = 'rgb(' + [gray, gray, gray].join(',') + ')';
		page.font = (bold ? '700 ' : '400 ') + size + 'px ' + family;
		if (page.measureText(value).width > max * 1.4) throw new RangeError('Cell too wide');
		page.fillText(value, x, y + size * 0.93, max);
	}
	function rule(y: number, h: number, alpha: number) {
		page.fillStyle = 'rgba(0,0,0,' + alpha / 255 + ')';
		page.fillRect(108, y, 1294, h);
	}
	text('CAMPIONE SINTETICO', 108, 98, 31, 920, true, 72);
	text('MAGAZZINO 04', 1160, 98, 31, 248, true, 72);
	text('Distinta di prelievo', 104, 169, 96, 1294, true, 36, 'Georgia');
	rule(313, 5, 205);
	text('Numero lista', 108, 365, 33, 450, false, 75);
	text('Data', 605, 365, 33, 410, false, 75);
	text('Zona', 1060, 365, 33, 340, false, 75);
	text('DP-0472', 108, 425, 43, 450, true);
	text('12/03/2026', 605, 425, 43, 410, true);
	text('Settore B', 1060, 425, 43, 340, true);
	rule(526, 2, 85);
	text('Operatore', 108, 579, 36, 700, false, 70);
	const change = Math.min(attempt, 3);
	const {family: alternate, spacing} = printVariant(attempt);
	const adjust = (field: number) => attempt > 0 && uncertain.has(field);
	if (adjust(0)) page.letterSpacing = spacing + 'px';
	text(sheet.operator, 108, 650, 64 + (adjust(0) ? 2 * change : 0), 1294, true, 36,
		adjust(0) ? alternate : 'Arial');
	page.letterSpacing = '0px';
	rule(813, 104, 30);
	rule(813, 3, 160);
	const { x, pitch } = pickListLayout(sheet);
	['Articolo', 'Codice', 'Quantita', 'Scaffale'].forEach((s, i) =>
		text(s, x[i], 843, 37, x[i + 1] - x[i] - 18, true));
	sheet.rows.forEach((row, index) => {
		const top = 917 + pitch * index;
		rule(top, 2, 105);
		row.forEach((cell, i) => {
			const target = adjust(1 + 4 * index + i);
			const grow = target ? change : 0;
			const size = Math.min(43 + 2 * grow, Math.round(pitch * (0.51 + 0.02 * grow)));
			page.letterSpacing = (target ? spacing : 0) + 'px';
			text(cell, x[i], top + pitch / 2 - size * 0.59, size, x[i + 1] - x[i] - 18,
				target && attempt % 2 === 0, target ? 24 : 36, target ? alternate : 'Arial');
		});
	});
	page.letterSpacing = '0px';
	rule(917 + pitch * sheet.rows.length, 3, 160);
	text('Note di prelievo', 108, 1456, 40, 1200, true);
	text('Riunire i materiali in un solo collo.', 108, 1540, 38, 1280);
	rule(1610, 2, 56);
	rule(1710, 2, 56);
	rule(1836, 3, 120);
	text('Uso dimostrativo', 108, 1876, 31, 700, false, 75);
	text('Pagina 1 di 1', 1212, 1876, 31, 214, false, 75);
	return page;
}

// A fixed seed keeps lighting and dust stable between consecutive revisions.
function expose(page: CanvasRenderingContext2D, worn: boolean, strength: number) {
	let seed = 472;
	function random() {
		seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
		return seed / 4294967296;
	}
	const {width, height} = page.canvas;
	const line = (x: number, top: number, w: number, h: number, a: number) => {
		page.fillStyle = 'rgba(29,25,22,' + a + ')';
		page.fillRect(x, top, w, h);
	};
	function gradient(x: number, y: number, dx: number, dy: number, from: string, to: string) {
		const g = page.createLinearGradient(x, y, x + dx, y + dy);
		g.addColorStop(0, from);
		g.addColorStop(1, to);
		page.fillStyle = g;
		page.fillRect(x, y, dx || width, dy || height);
	}
	gradient(0, 0, 64, 0, '#22222217', '#22222200');
	gradient(0, 1930, 0, 80, '#00000000', '#0000000d');
	if (worn) {
		gradient(0, 0, width, height, '#49413548', '#49413500');
		gradient(0, 0, 130, 0, '#31261869', '#31261800');
		gradient(1220, 0, 290, 0, '#372a1e00', '#372a1e2f');
		gradient(0, 1160, width, 160, '#f0ede650', '#f0ede600');
		for (const x of [250,422,663,940,1220]) line(x, 52, 1.8, 1910, 0.14);
	}
	line(417, 126, 2, 1615, 0.06);
	line(1148, 340, 1, 1522, 0.08);
	for (let i = 0; i < (worn ? 1700 : 125); i++)
		line(random() * width, random() * height, 1 + random() * (worn ? 5 : 2),
			1 + random() * 3, 0.04 + random() * 0.27);

	// Paper grain, lamp variation and a crease with a soft shadow on one side
	// and reflected light on the other. The highlight crosses the printed text.
	const pixels = page.getImageData(0, 0, width, height);
	const data = pixels.data;
	const grain = (worn ? 11 : 5) * strength;
	const waves = Float32Array.from({length: width}, (_, x) =>
		1.5 * Math.sin(x / 127) + 0.65 * Math.sin(x / 39) + 0.18 * Math.sin(x / 4));
	for (let y = 0; y < height; y++) {
		const band = (random() - 0.5) * (worn ? 2.1 : 0.9);
		const upper = worn && y < 900;
		const distance = y - (upper ? 690 : 1120);
		for (let x = 0, i = 4 * y * width; x < width; x++, i += 4) {
			let light = band + (random() - 0.54) * grain;
			let contrast = 1;
			if (Math.abs(distance) < 68) {
				const d = distance - waves[x];
				const factor = (upper ? 1 : 0.47) * strength;
				if (d < 0) {
					const amount = Math.max(0, 1 + d / 52);
					contrast -= factor * (0.21 * amount * amount + (d > -1.5 ? 0.1 : 0));
				} else {
					const amount = Math.max(0, 1 - d / 36);
					const glare = factor * 0.49 * amount * amount;
					contrast -= glare;
					light += glare * 255;
				}
			}
			data[i] = data[i] * contrast + light;
			data[i+1] = data[i+1] * contrast + light;
			data[i+2] = data[i+2] * contrast + light;
		}
	}
	page.putImageData(pixels, 0, 0);
}

export async function printPickList(sheet: PickList, signal: AbortSignal, attempt: number, uncertain: Set<number>) {
	report(signal, 'Typesetting warehouse sheet', sheet.rows.length + ' rows');
	const page = plate(sheet, attempt, uncertain);
	const bed = surface(1600, 2100);
	try {
		const worn = sheet.worn && !sheet.flat;
		if (!sheet.flat) {
			report(signal, 'Simulating scan', worn ? 'Two folds · dust · uneven light' : 'Light grain · fold');
			await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
			signal.throwIfAborted();
			expose(page, worn, [1, 1, 0.8, 0.6][Math.min(3, attempt)]);
		}
		bed.fillStyle = sheet.flat ? '#fff' : '#d9dad9';
		bed.fillRect(0, 0, 1600, 2100);
		bed.translate(800, 1050);
		if (!sheet.flat) {
			bed.rotate(pickListLayout(sheet).angle);
			bed.shadowColor = '#16182257';
			bed.shadowBlur = 14;
			bed.shadowOffsetX = 5;
			bed.shadowOffsetY = 8;
		}
		bed.drawImage(page.canvas, -755, -1005);
		if (!sheet.worn || attempt > 0) return bed.canvas;
		const scan = surface(960, 1260);
		scan.imageSmoothingQuality = 'high';
		scan.drawImage(bed.canvas, 0, 0, 960, 1260);
		bed.canvas.width = 0;
		return scan.canvas;
	} finally {
		page.canvas.width = 0;
	}
}
