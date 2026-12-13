<script lang="ts">
	import { report } from './progress';
	import type { Rect } from './precision';
	import { adjustScan, detectTilt, type ScanOptions } from './scan';
	import { RotateCcw, RotateCw, ScanLine } from '@lucide/svelte';
	let {
		preset,
		consume,
		source,
		region,
		busy,
		run,
		onpreview
	}: {
		preset: string;
		consume: () => void;
		source: HTMLCanvasElement;
		region: Rect | null;
		busy: boolean;
		run: (label: string, work: (s: AbortSignal) => Promise<void>) => Promise<void>;
		onpreview: (canvas: HTMLCanvasElement | null) => void;
	} = $props();
	const defaults: ScanOptions = {
		rotation: 0,
		straighten: 0,
		brightness: 0,
		contrast: 0,
		mode: 'color',
		threshold: 165,
		sharpen: false,
		crop: false
	};
	let options = $state({ ...defaults });
	let suggestion = $state('');
	let rendered = $state(false);
	$effect(() => {
		if (!preset || busy) return;
		const command = preset;
		consume();
		if (/ritaglia|crop/i.test(command)) {
			options.crop = true;
			return;
		}
		const straighten = /raddrizza|straighten|deskew/i.test(command);
		const clean = /pulisc|migliora|improve|clean|enhance|ottimizza/i.test(command);
		const rotate = /ruota|rotate/i.test(command);
		if (straighten || clean || rotate) {
			update({
				mode: clean ? 'paper' : 'color',
				contrast: clean ? 10 : 0,
				sharpen: clean,
				rotation: rotate
					? /180/.test(command)
						? 180
						: /sinistra|left/i.test(command)
							? 270
							: 90
					: 0,
				straighten: straighten ? detectTilt(source) : 0
			});
			void show();
		}
	});
	function invalidate() {
		rendered = false;
		onpreview(null);
	}
	function update(changes: Partial<ScanOptions>) {
		invalidate();
		Object.assign(options, changes);
	}
	async function show() {
		invalidate();
		await run('Preparing scan', async (signal) => {
			await new Promise((resolve) => setTimeout(resolve, 30));
			signal.throwIfAborted();
			if (options.crop && !region) throw new Error('Drag a rectangle to crop first.');
			report(
				signal,
				'Correcting scan',
				options.mode +
					' · ' +
					options.rotation +
					'° · tilt ' +
					options.straighten +
					'°' +
					(options.sharpen ? ' · sharpen' : '')
			);
			const result = adjustScan(source, region, options);
			report(signal, 'Rendering preview', result.width + ' × ' + result.height + ' px');
			onpreview(result);
			rendered = true;
		});
	}
	function tilt() {
		const angle = detectTilt(source);
		suggestion = angle
			? 'Suggested correction ' + angle.toFixed(1) + '°'
			: 'No clear tilt detected. Adjust the angle by hand.';
		update({ straighten: angle });
		void show();
	}
</script>

<div class="document-tools">
	<strong>Clean up a scan</strong>
	<p>
		Adjust the image before reading its text. Check decimal points, subscripts and faint marks
		against the original.
	</p>
	<div class="pair">
		<button
			disabled={busy}
			onclick={() => {
				update({ mode: 'paper', contrast: 10, sharpen: true });
				void show();
			}}>Clean paper</button
		>
		<button
			disabled={busy}
			onclick={() => {
				update({ mode: 'gray', contrast: 22, sharpen: true });
				void show();
			}}>Faint print</button
		>
	</div>
	<div class="pair">
		<button
			disabled={busy}
			aria-label="Rotate left"
			onclick={() => {
				update({ rotation: (options.rotation + 270) % 360 });
				void show();
			}}><RotateCcw size={15} /> 90°</button
		>
		<button
			disabled={busy}
			aria-label="Rotate right"
			onclick={() => {
				update({ rotation: (options.rotation + 90) % 360 });
				void show();
			}}><RotateCw size={15} /> 90°</button
		>
		<button disabled={busy} onclick={tilt}>Auto tilt</button>
	</div>
	{#if suggestion}<p>{suggestion}</p>{/if}
	<label
		>Straighten · {options.straighten}°
		<input
			type="range"
			min="-10"
			max="10"
			step=".1"
			bind:value={options.straighten}
			oninput={invalidate}
		/></label
	>
	<label
		>Color mode
		<select bind:value={options.mode} onchange={invalidate}>
			<option value="color">Color</option><option value="paper">Reduce shadows</option>
			<option value="gray">Grayscale</option><option value="mono">Black and white</option>
		</select></label
	>
	{#if options.mode === 'mono'}<label
			>Threshold · {options.threshold}<input
				type="range"
				min="0"
				max="255"
				bind:value={options.threshold}
				oninput={invalidate}
			/></label
		>{/if}
	<label
		>Brightness · {options.brightness}<input
			type="range"
			min="-100"
			max="100"
			bind:value={options.brightness}
			oninput={invalidate}
		/></label
	>
	<label
		>Contrast · {options.contrast}<input
			type="range"
			min="-100"
			max="100"
			bind:value={options.contrast}
			oninput={invalidate}
		/></label
	>
	<div class="pair">
		<label
			><input type="checkbox" bind:checked={options.sharpen} onchange={invalidate} /> Sharpen</label
		>
		<label
			><input type="checkbox" bind:checked={options.crop} onchange={invalidate} /> Crop to area</label
		>
	</div>
	<div class="pair">
		<button
			onclick={() => {
				update(defaults);
				suggestion = '';
			}}
			disabled={busy}>Reset</button
		>
		<button class="primary" disabled={busy} onclick={show}
			><ScanLine size={16} />Preview scan</button
		>
	</div>
	{#if rendered}<p>
			Keep edit places the scan above earlier layers. Hide it to see the underlying work.
		</p>{/if}
</div>
