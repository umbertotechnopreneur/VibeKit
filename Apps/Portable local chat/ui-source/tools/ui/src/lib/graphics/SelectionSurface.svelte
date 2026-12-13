<script lang="ts">
	import { tick } from 'svelte';
	import type { Rect } from './precision';

	let {
		canvas,
		region,
		onselect,
		disabled
	}: {
		canvas: HTMLCanvasElement;
		region: Rect | null;
		onselect: (box: Rect) => void;
		disabled: boolean;
	} = $props();

	const handles = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'];
	const levels = [1, 1.5, 2, 3, 4];
	let level = $state(0);
	let pan = $state(true);
	let panning = $state(false);
	let panDrag: { id: number; x: number; y: number; left: number; top: number } | null = null;
	let viewport: HTMLDivElement;
	let width = $state(0);
	let height = $state(0);
	let preview: HTMLCanvasElement;
	let draft = $state<Rect | null>(null);
	let selection = $derived(draft ?? region);
	let fit = $derived(
		Math.max(0, Math.min((width - 20) / canvas.width, (height - 20) / canvas.height))
	);
	let scale = $derived(fit * levels[level]);
	let description = $derived(
		region
			? `${region.width} by ${region.height} pixels at ${region.x}, ${region.y}.`
			: 'Press Enter to start.'
	);
	let drag: { id: number; mode: string; x: number; y: number; box: Rect } | null = null;

	$effect(() => {
		preview.width = canvas.width;
		preview.height = canvas.height;
		preview.getContext('2d')?.drawImage(canvas, 0, 0);
	});

	function clamp(n: number, max: number, min = 0) {
		return Math.max(min, Math.min(n, max));
	}

	export async function focusArea(box: Rect) {
		level = levels.length - 1;
		await tick();
		const view = viewport.getBoundingClientRect();
		const image = preview.getBoundingClientRect();
		viewport.scrollLeft +=
			image.left +
			((box.x + box.width / 2) * image.width) / canvas.width -
			view.left -
			viewport.clientWidth / 2;
		viewport.scrollTop +=
			image.top +
			((box.y + box.height / 2) * image.height) / canvas.height -
			view.top -
			viewport.clientHeight / 2;
	}

	async function zoom(next: number) {
		if (drag || !scale || next === level) return;
		const view = viewport.getBoundingClientRect();
		const image = preview.getBoundingClientRect();
		// Prefer the selection on the first enlargement. Later steps retain the
		// center of the scrolled viewport, even when the user pans away from it.
		const focus = !level && region;
		const x = focus
			? (focus.x + focus.width / 2) / canvas.width
			: (view.left + viewport.clientWidth / 2 - image.left) / image.width;
		const y = focus
			? (focus.y + focus.height / 2) / canvas.height
			: (view.top + viewport.clientHeight / 2 - image.top) / image.height;
		level = clamp(next, levels.length - 1);
		await tick();
		const enlarged = preview.getBoundingClientRect();
		viewport.scrollLeft +=
			enlarged.left + enlarged.width * x - view.left - viewport.clientWidth / 2;
		viewport.scrollTop += enlarged.top + enlarged.height * y - view.top - viewport.clientHeight / 2;
	}

	function point(event: PointerEvent) {
		const rect = preview.getBoundingClientRect();
		return {
			x: clamp(Math.round(((event.clientX - rect.left) * canvas.width) / rect.width), canvas.width),
			y: clamp(
				Math.round(((event.clientY - rect.top) * canvas.height) / rect.height),
				canvas.height
			)
		};
	}

	function start(event: PointerEvent & { currentTarget: HTMLButtonElement }) {
		if (event.button !== 0 || drag || panDrag) return;
		if (pan) {
			panDrag = { id: event.pointerId, x: event.clientX, y: event.clientY,
				left: viewport.scrollLeft, top: viewport.scrollTop };
			panning = true;
			event.currentTarget.focus({ preventScroll: true });
			event.currentTarget.setPointerCapture(event.pointerId);
			return;
		}
		if (disabled) return;
		const mode = (event.target as HTMLElement).dataset.handle ?? 'new';
		const { x, y } = point(event);
		drag = { id: event.pointerId, mode, x, y, box: region ?? { x, y, width: 0, height: 0 } };
		event.currentTarget.focus({ preventScroll: true });
		event.currentTarget.setPointerCapture(event.pointerId);
	}

	function transform(box: Rect, mode: string, dx: number, dy: number): Rect {
		const { x, y, width: w, height: h } = box;
		if (mode === 'move') {
			return {
				...box,
				x: clamp(x + dx, canvas.width - w),
				y: clamp(y + dy, canvas.height - h)
			};
		}
		const left = mode.includes('w') ? clamp(x + dx, x + w - 1) : x;
		const top = mode.includes('n') ? clamp(y + dy, y + h - 1) : y;
		const right = mode.includes('e') ? clamp(x + w + dx, canvas.width, x + 1) : x + w;
		const bottom = mode.includes('s') ? clamp(y + h + dy, canvas.height, y + 1) : y + h;
		return { x: left, y: top, width: right - left, height: bottom - top };
	}

	function move(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			viewport.scrollLeft = panDrag.left - (event.clientX - panDrag.x);
			viewport.scrollTop = panDrag.top - (event.clientY - panDrag.y);
			return;
		}
		if (disabled || drag?.id !== event.pointerId) return;
		const { x, y } = point(event);
		const dx = x - drag.x;
		const dy = y - drag.y;
		draft =
			drag.mode === 'new'
				? {
						x: Math.min(x, drag.x),
						y: Math.min(y, drag.y),
						width: Math.abs(dx),
						height: Math.abs(dy)
					}
				: transform(drag.box, drag.mode, dx, dy);
	}

	function cancel(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			panDrag = null;
			panning = false;
		}
		if (drag?.id !== event.pointerId) return;
		drag = null;
		draft = null;
	}

	function finish(event: PointerEvent) {
		if (panDrag?.id === event.pointerId) {
			move(event);
			cancel(event);
			return;
		}
		if (drag?.id !== event.pointerId) return;
		move(event);
		const box = draft;
		cancel(event);
		if (!disabled && box && box.width && box.height) onselect(box);
	}

	function keydown(event: KeyboardEvent) {
		if (pan) {
			const step = event.shiftKey ? 160 : 40;
			const dx = event.key === 'ArrowLeft' ? -step : event.key === 'ArrowRight' ? step : 0;
			const dy = event.key === 'ArrowUp' ? -step : event.key === 'ArrowDown' ? step : 0;
			if (dx || dy) { event.preventDefault(); viewport.scrollBy(dx, dy); }
			return;
		}
		if (disabled || drag) return;
		const step = event.ctrlKey ? 10 : 1;
		const dx = event.key === 'ArrowLeft' ? -step : event.key === 'ArrowRight' ? step : 0;
		const dy = event.key === 'ArrowUp' ? -step : event.key === 'ArrowDown' ? step : 0;
		if (!dx && !dy && event.key !== 'Enter' && event.key !== ' ') return;
		event.preventDefault();
		const box = region ?? {
			x: Math.floor(canvas.width / 4),
			y: Math.floor(canvas.height / 4),
			width: Math.max(1, Math.floor(canvas.width / 2)),
			height: Math.max(1, Math.floor(canvas.height / 2))
		};
		const next = transform(box, event.shiftKey ? 'se' : 'move', dx, dy);
		onselect(next);
		if (level) {
			const view = viewport.getBoundingClientRect();
			const image = preview.getBoundingClientRect();
			const x =
				image.left - view.left + (next.x + (event.shiftKey || dx > 0 ? next.width : 0)) * scale;
			const y =
				image.top - view.top + (next.y + (event.shiftKey || dy > 0 ? next.height : 0)) * scale;
			if (dx) viewport.scrollLeft += x - clamp(x, viewport.clientWidth - 10, 10);
			if (dy) viewport.scrollTop += y - clamp(y, viewport.clientHeight - 10, 10);
		}
	}
</script>

<div class="surface">
	<div class="frame" bind:clientWidth={width} bind:clientHeight={height}>
		<div class="viewport" bind:this={viewport}>
			<div class="sheet">
				<button
					type="button"
					class="image"
					class:panning={panning}
					class:pan-mode={pan}
					data-testid="selection-surface"
					aria-label={pan ? 'Pan image. Drag with the left mouse button, or use arrow keys to scroll.' : `Edit image selection. ${description} Use arrows to move, Shift and arrows to resize, Ctrl for ten pixels.`}
					title={pan ? 'Drag to pan. Zoom in to move around the image.' : 'Drag to select. Use arrow keys to move and Shift + arrows to resize.'}
					disabled={disabled && !pan}
					style:width={`${canvas.width * scale}px`}
					style:height={`${canvas.height * scale}px`}
					onpointerdown={start}
					onpointermove={move}
					onpointerup={finish}
					onpointercancel={cancel}
					onlostpointercapture={cancel}
					onkeydown={keydown}
				>
					<canvas bind:this={preview} aria-hidden="true"></canvas>
					{#if selection}
						<span
							class="box"
							data-testid="selection-box"
							data-handle="move"
							style:left={`${selection.x * scale}px`}
							style:top={`${selection.y * scale}px`}
							style:width={`${selection.width * scale}px`}
							style:height={`${selection.height * scale}px`}
						>
							{#each handles as handle (handle)}
								<span
									class="handle"
									data-handle={handle}
									style:left={handle.includes('w') ? '0' : handle.includes('e') ? '100%' : '50%'}
									style:top={handle.includes('n') ? '0' : handle.includes('s') ? '100%' : '50%'}
									style:cursor={`${handle}-resize`}
								></span>
							{/each}
						</span>
					{/if}
				</button>
			</div>
		</div>
	</div>
	<div class="controls" role="group" aria-label="Preview zoom">
		<button type="button" aria-label="Zoom out" disabled={!level} onclick={() => zoom(level - 1)}
			>−</button
		>
		<output aria-label="Zoom relative to fit">{levels[level] * 100}%</output>
		<button
			type="button"
			aria-label="Zoom in"
			disabled={level === levels.length - 1}
			onclick={() => zoom(level + 1)}>+</button
		>
		<button type="button" disabled={!level} onclick={() => zoom(0)}>Fit</button>
		<button type="button" aria-pressed={pan} onclick={() => (pan = true)}>Pan</button>
		<button type="button" aria-pressed={!pan} {disabled} onclick={() => (pan = false)}>Select</button>
	</div>
</div>

<style>
	.surface {
		flex: 1 1 0;
		min-height: 0;
		min-width: 0;
		display: grid;
		grid-template: minmax(0, 1fr) auto / minmax(0, 1fr);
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
		min-width: 100%;
		min-height: 100%;
		width: max-content;
		height: max-content;
		padding: 10px;
	}
	.image {
		position: relative;
		display: block;
		border: 0;
		padding: 0;
		touch-action: none;
		user-select: none;
		cursor: crosshair;
		background: repeating-conic-gradient(#d9dce1 0 25%, #f2f4f7 0 50%) 0 0 / 18px 18px;
	}
	.controls {
		display: flex;
		justify-content: center;
		align-items: center;
		gap: 3px;
		font-size: 12px;
		min-width: 0;
	}
	.controls output {
		text-align: center;
		font-variant-numeric: tabular-nums;
		width: 4em;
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
	button:focus-visible {
		outline: 2px solid #3993ff;
		outline-offset: 3px;
	}
	canvas {
		display: block;
		width: 100%;
		height: 100%;
	}
	.box {
		position: absolute;
		cursor: move;
		outline: 2px dashed white;
		box-shadow: 0 0 0 2px #1251ae;
	}
	.handle {
		position: absolute;
		transform: translate(-50%, -50%);
		width: 10px;
		height: 10px;
		border: 2px solid #1251ae;
		border-radius: 3px;
		background: white;
	}
	.handle::after {
		content: '';
		position: absolute;
		inset: -4px;
	}
	button:disabled,
	button:disabled * {
		cursor: default !important;
		pointer-events: none;
	}
</style>
