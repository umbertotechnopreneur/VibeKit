<script lang="ts">
	import { tick } from 'svelte';
	import {
		brush,
		commitMask,
		selectContour,
		showMask,
		type MaskPoint,
		type MaskTool
	} from './mask';
	import type { Rect } from './precision';

	let {
		canvas,
		source,
		mask,
		tool,
		size,
		disabled,
		onchange
	}: {
		canvas: HTMLCanvasElement;
		source?: HTMLCanvasElement;
		mask: HTMLCanvasElement | null;
		tool: MaskTool;
		size: number;
		disabled: boolean;
		onchange: (mask: HTMLCanvasElement | null, box: Rect | null) => void;
	} = $props();

	const levels = [1, 1.5, 2, 3, 4];
	let level = $state(0);
	let pan = $state(true);
	let panning = $state(false);
	let panDrag: { id: number; x: number; y: number; left: number; top: number } | null = null;
	let tolerance = $state(38);
	let width = $state(0);
	let height = $state(0);
	let viewport: HTMLDivElement;
	let image: HTMLCanvasElement;
	let overlay: HTMLCanvasElement;
	let cursor = $state<MaskPoint | null>(null);
	let stroke: { id: number; last: MaskPoint } | null = null;
	let fit = $derived(
		Math.max(0, Math.min((width - 4) / canvas.width, (height - 4) / canvas.height))
	);
	let scale = $derived(fit * levels[level]);
	let diameter = $derived(tool === 'smart' ? 9 : Math.max(3, size * scale));

	$effect(() => {
		// Keep the preview at display resolution. Only the overlay needs full resolution.
		const factor = Math.min(1, scale * window.devicePixelRatio);
		image.width = Math.max(1, Math.round(canvas.width * factor));
		image.height = Math.max(1, Math.round(canvas.height * factor));
		image.getContext('2d')?.drawImage(canvas, 0, 0, image.width, image.height);
	});

	$effect(() => {
		if (overlay.width !== canvas.width) overlay.width = canvas.width;
		if (overlay.height !== canvas.height) overlay.height = canvas.height;
		showMask(overlay, mask);
	});

	async function zoom(next: number) {
		if (!scale || stroke) return;
		const view = viewport.getBoundingClientRect();
		const before = image.getBoundingClientRect();
		const x = (view.left + viewport.clientWidth / 2 - before.left) / before.width;
		const y = (view.top + viewport.clientHeight / 2 - before.top) / before.height;
		level = next;
		await tick();
		const after = image.getBoundingClientRect();
		viewport.scrollLeft += after.left + after.width * x - view.left - viewport.clientWidth / 2;
		viewport.scrollTop += after.top + after.height * y - view.top - viewport.clientHeight / 2;
	}

	function point(x: number, y: number): MaskPoint {
		return {
			x: Math.max(0, Math.min(canvas.width - 1, Math.floor(x))),
			y: Math.max(0, Math.min(canvas.height - 1, Math.floor(y)))
		};
	}

	function pointer(event: PointerEvent) {
		const rect = image.getBoundingClientRect();
		return point(
			((event.clientX - rect.left) * canvas.width) / rect.width,
			((event.clientY - rect.top) * canvas.height) / rect.height
		);
	}

	function publish() {
		const result = commitMask(overlay);
		if (!result.mask) showMask(overlay, null);
		onchange(result.mask, result.box);
	}

	function mark(at: MaskPoint) {
		if (tool === 'smart') selectContour(source ?? canvas, overlay, at, tolerance);
		else brush(overlay, at, at, size, tool === 'subtract');
	}

	function start(event: PointerEvent & { currentTarget: HTMLButtonElement }) {
		if (stroke || panDrag || event.button !== 0) return;
		if (pan) {
			panDrag = { id: event.pointerId, x: event.clientX, y: event.clientY,
				left: viewport.scrollLeft, top: viewport.scrollTop };
			panning = true;
			cursor = null;
			event.currentTarget.focus({ preventScroll: true });
			event.currentTarget.setPointerCapture(event.pointerId);
			return;
		}
		if (disabled) return;
		event.currentTarget.focus({ preventScroll: true });
		cursor = pointer(event);
		mark(cursor);
		if (tool === 'smart') {
			publish();
			return;
		}
		stroke = { id: event.pointerId, last: cursor };
		event.currentTarget.setPointerCapture(event.pointerId);
	}

	function move(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			viewport.scrollLeft = panDrag.left - (event.clientX - panDrag.x);
			viewport.scrollTop = panDrag.top - (event.clientY - panDrag.y);
			return;
		}
		if (disabled || pan || (stroke && stroke.id !== event.pointerId)) return;
		cursor = pointer(event);
		if (!stroke || (stroke.last.x === cursor.x && stroke.last.y === cursor.y)) return;
		brush(overlay, stroke.last, cursor, size, tool === 'subtract');
		stroke.last = cursor;
	}

	function cancel(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			panDrag = null;
			panning = false;
		}
		if (stroke?.id !== event.pointerId) return;
		stroke = null;
		showMask(overlay, mask);
	}

	function finish(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			move(event);
			cancel(event);
			return;
		}
		if (stroke?.id !== event.pointerId) return;
		if (disabled || pan) return cancel(event);
		move(event);
		stroke = null;
		publish();
	}

	function keydown(event: KeyboardEvent) {
		if (pan) {
			const step = event.shiftKey ? 160 : 40;
			const dx = event.key === 'ArrowLeft' ? -step : event.key === 'ArrowRight' ? step : 0;
			const dy = event.key === 'ArrowUp' ? -step : event.key === 'ArrowDown' ? step : 0;
			if (dx || dy) { event.preventDefault(); viewport.scrollBy(dx, dy); }
			return;
		}
		if (disabled || stroke || pan) return;
		const step = event.shiftKey ? 10 : 1;
		const dx = event.key === 'ArrowLeft' ? -step : event.key === 'ArrowRight' ? step : 0;
		const dy = event.key === 'ArrowUp' ? -step : event.key === 'ArrowDown' ? step : 0;
		if (!dx && !dy && event.key !== 'Enter' && event.key !== ' ') return;
		event.preventDefault();
		const last = cursor ?? point(canvas.width / 2, canvas.height / 2);
		cursor = point(last.x + dx, last.y + dy);
		if (!dx && !dy && !event.repeat) {
			mark(cursor);
			publish();
		}
	}
</script>

<div class="mask-surface">
	<div class="frame" bind:clientWidth={width} bind:clientHeight={height}>
		<div class="viewport" bind:this={viewport}>
			<div class="sheet">
				<button
					type="button"
					class="image"
					class:panning={panning}
					class:pan-mode={pan}
					data-testid="mask-surface"
					aria-label={pan ? 'Pan image. Drag with the left mouse button, or use arrow keys to scroll.' : 'Edit mask. Move with arrows, Shift for ten pixels. Press Space to select.'}
					title={pan ? 'Drag to pan. Zoom in to move around the image.' : 'Draw or click to edit the selection.'}
					disabled={disabled && !pan}
					style:width={`${canvas.width * scale}px`}
					style:height={`${canvas.height * scale}px`}
					onpointerdown={start}
					onpointermove={move}
					onpointerup={finish}
					onpointercancel={cancel}
					onlostpointercapture={cancel}
					onpointerleave={() => (cursor = null)}
					onkeydown={keydown}
				>
					<canvas bind:this={image} aria-hidden="true"></canvas>
					<canvas bind:this={overlay} class="overlay" aria-hidden="true"></canvas>
					{#if cursor && !disabled && !pan}
						<span
							class="cursor"
							style:left={`${(cursor.x + 0.5) * scale}px`}
							style:top={`${(cursor.y + 0.5) * scale}px`}
							style:width={`${diameter}px`}
							style:height={`${diameter}px`}
						></span>
					{/if}
				</button>
			</div>
		</div>
	</div>
	<div class="controls" role="group" aria-label="Mask controls">
		{#if tool === 'smart'}
			<label>
				Tolerance
				<input type="range" min="0" max="255" step="1" bind:value={tolerance} {disabled} />
				<output>{tolerance}</output>
			</label>
		{/if}
		<div class="zoom">
			<button type="button" aria-label="Zoom out" disabled={!level} onclick={() => zoom(level - 1)}
				>−</button
			>
			<output>{levels[level] * 100}%</output>
			<button
				type="button"
				aria-label="Zoom in"
				disabled={level === levels.length - 1}
				onclick={() => zoom(level + 1)}>+</button
			>
			<button type="button" disabled={!level} onclick={() => zoom(0)}>Fit</button>
			<button type="button" aria-pressed={pan} onclick={() => (pan = true)}>Pan</button>
			<button type="button" aria-pressed={!pan} {disabled} onclick={() => (pan = false)}>{tool === 'smart' ? 'Select' : 'Brush'}</button>
		</div>
	</div>
</div>

<style>
	.mask-surface {
		display: grid;
		grid-template: minmax(0, 1fr) auto / minmax(0, 1fr);
		flex: 1 1 0;
		min-height: 0;
		min-width: 0;
		overflow: hidden;
	}
	.frame {
		position: relative;
	}
	.viewport {
		position: absolute;
		inset: 0;
		overflow: auto;
		overscroll-behavior: contain;
	}
	.sheet {
		display: grid;
		place-items: center;
		box-sizing: border-box;
		width: max-content;
		height: max-content;
		min-width: 100%;
		min-height: 100%;
		padding: 2px;
	}
	.image {
		position: relative;
		overflow: hidden;
		border: 0;
		padding: 0;
		touch-action: none;
		user-select: none;
		cursor: crosshair;
		background: repeating-conic-gradient(#d9dce1 0 25%, #f2f4f7 0 50%) 0 0 / 18px 18px;
	}
	.image:disabled {
		pointer-events: none;
	}
	canvas {
		display: block;
		width: 100%;
		height: 100%;
		pointer-events: none;
	}
	.overlay {
		position: absolute;
		inset: 0;
		opacity: 0.5;
	}
	.cursor {
		position: absolute;
		transform: translate(-50%, -50%);
		border-radius: 50%;
		border: 1px solid white;
		box-shadow: 0 0 0 1px black;
		pointer-events: none;
	}
	.controls,
	.zoom,
	label {
		display: flex;
		align-items: center;
		justify-content: center;
		gap: 4px;
		font-size: 12px;
		font-variant-numeric: tabular-nums;
	}
	.controls {
		flex-wrap: wrap;
		gap: 3px 10px;
	}
	.controls input {
		width: clamp(66px, 12vw, 150px);
	}
	.controls output {
		text-align: center;
		min-width: 2em;
	}
	.zoom output {
		min-width: 3.5em;
	}
	.controls button {
		background: var(--background);
		border: 1px solid var(--border);
		border-radius: 6px;
		height: 28px;
		min-width: 28px;
		padding: 0 7px;
		cursor: pointer;
	}
	.controls button:disabled {
		opacity: 0.55;
	}
	.controls button[aria-pressed='true'] {
		background: var(--foreground);
		color: var(--background);
	}
	.image.pan-mode, .image.pan-mode * { cursor: grab !important; }
	.image.panning, .image.panning * { cursor: grabbing !important; }
</style>
