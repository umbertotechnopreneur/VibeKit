<script lang="ts">
	import { Maximize, Minus, Plus, PinOff } from '@lucide/svelte';

	type Point = { x: number; y: number };
	interface Props {
		src: string;
		point: Point | null;
		onpick: (point: Point | null) => void;
		italian: boolean;
		readOnly?: boolean;
	}

	let { src, point, onpick, italian, readOnly = false }: Props = $props();
	const helpId = $props.id();
	const levels = [1, 1.5, 2, 3, 4, 6, 8];
	const margin = 12;
	let level = $state(0);
	let width = $state(0);
	let height = $state(0);
	let image = $state<{ src: string; width: number; height: number }>();
	let center = $state({ x: 0.5, y: 0.5 });
	let panning = $state(false);
	let drag: { id: number; x: number; y: number; start: Point } | null = null;
	let local = $derived(/^(blob:|data:image\/(png|jpe?g|webp)[;,])/i.test(src));
	let loaded = $derived(image?.src === src ? image : undefined);
	let error = $derived.by(() => {
		if (!local || (loaded && (!loaded.width || !loaded.height))) {
			return italian ? 'Impossibile aprire l’immagine.' : 'Unable to open the image.';
		}
		if (loaded && (loaded.width > 8192 || loaded.height > 8192 || loaded.width * loaded.height > 40_000_000)) {
			return italian
				? 'Scegli un’immagine fino a 40 megapixel e 8192 pixel per lato.'
				: 'Choose an image up to 40 megapixels and 8192 pixels per side.';
		}
		return '';
	});
	let fit = $derived(
		loaded && !error
			? Math.max(0, Math.min((width - 2 * margin) / loaded.width, (height - 2 * margin) / loaded.height))
			: 0
	);
	let w = $derived((loaded?.width ?? 0) * fit * levels[level]);
	let h = $derived((loaded?.height ?? 0) * fit * levels[level]);
	let left = $derived(offset(width, w, center.x));
	let top = $derived(offset(height, h, center.y));
	let visibleCenter = $derived({ x: (width / 2 - left) / w, y: (height / 2 - top) / h });
	let zoomOut = $derived(italian ? 'Riduci' : 'Zoom out');
	let zoomIn = $derived(italian ? 'Ingrandisci' : 'Zoom in');
	let reset = $derived(italian ? 'Adatta alla finestra' : 'Fit to window');
	let clear = $derived(italian ? 'Rimuovi il punto di riferimento' : 'Remove reference point');

	function setImage(element: Element) {
		if (!(element instanceof HTMLImageElement) || element.getAttribute('src') !== src) return;
		drag = null;
		panning = false;
		level = 0;
		image = { src, width: element.naturalWidth, height: element.naturalHeight };
	}

	// Center a fitted axis and keep the edges reachable when zoomed in.
	function offset(frame: number, size: number, focus: number) {
		if (size <= frame - 2 * margin) return (frame - size) / 2;
		return Math.max(frame - size - margin, Math.min(margin, frame / 2 - focus * size));
	}

	function zoom(next: number) {
		if (!fit || drag || next < 0 || next >= levels.length) return;
		center = !level && point ? { ...point } : visibleCenter;
		level = next;
	}

	function start(event: PointerEvent & { currentTarget: HTMLButtonElement }) {
		if (!event.isPrimary || event.button !== 0 || drag || !fit) return;
		event.currentTarget.focus({ preventScroll: true });
		event.currentTarget.setPointerCapture(event.pointerId);
		drag = { id: event.pointerId, x: event.clientX, y: event.clientY, start: visibleCenter };
	}

	function move(event: PointerEvent) {
		if (drag?.id !== event.pointerId || !fit) return;
		const dx = event.clientX - drag.x;
		const dy = event.clientY - drag.y;
		if (!panning && Math.hypot(dx, dy) < 5) return;
		panning = true;
		if (level) center = { x: drag.start.x - dx / w, y: drag.start.y - dy / h };
	}

	function cancel(event: PointerEvent) {
		if (drag?.id !== event.pointerId) return;
		drag = null;
		panning = false;
	}

	function finish(event: PointerEvent & { currentTarget: HTMLButtonElement }) {
		if (drag?.id !== event.pointerId) return;
		move(event);
		const tap = !panning && fit;
		cancel(event);
		if (!tap || readOnly) return;
		const bounds = event.currentTarget.getBoundingClientRect();
		const x = ((event.clientX - bounds.left) * width / bounds.width - left) / w;
		const y = ((event.clientY - bounds.top) * height / bounds.height - top) / h;
		if (x >= 0 && x <= 1 && y >= 0 && y <= 1) onpick({ x, y });
	}

	function keydown(event: KeyboardEvent) {
		if (!loaded || !fit || drag || event.altKey || event.metaKey) return;
		const dx = event.key === 'ArrowLeft' ? -1 : event.key === 'ArrowRight' ? 1 : 0;
		const dy = event.key === 'ArrowUp' ? -1 : event.key === 'ArrowDown' ? 1 : 0;
		if (dx || dy) {
			event.preventDefault();
			if (event.ctrlKey || readOnly) {
				center = { x: visibleCenter.x + (64 * dx) / w, y: visibleCenter.y + (64 * dy) / h };
				return;
			}
			const from = point ?? visibleCenter;
			const step = event.shiftKey ? 10 : 1;
			const next = {
				x: Math.max(0, Math.min(1, from.x + (step * dx) / loaded.width)),
				y: Math.max(0, Math.min(1, from.y + (step * dy) / loaded.height))
			};
			const x = left + next.x * w;
			const y = top + next.y * h;
			if (x < margin || x > width - margin || y < margin || y > height - margin) center = next;
			onpick(next);
		} else if (!event.ctrlKey && (event.key === 'Delete' || event.key === 'Backspace')) {
			event.preventDefault();
			if (point) onpick(null);
		}
	}
</script>

<div class="viewer">
	{#if error}
		<p class="error" role="alert">{error}</p>
	{:else}
		<button
			type="button"
			class="frame"
			class:panning={panning && level > 0}
			class:preview={readOnly}
			bind:clientWidth={width}
			bind:clientHeight={height}
			disabled={!fit}
			aria-label={readOnly ? (italian ? 'Anteprima' : 'Preview') : (italian ? 'Scegli un punto di riferimento' : 'Set reference point')}
			aria-describedby={helpId}
			onpointerdown={start}
			onpointermove={move}
			onpointerup={finish}
			onpointercancel={cancel}
			onlostpointercapture={cancel}
			onkeydown={keydown}
			onclick={(event) => {
				if (!readOnly && !event.detail && fit) onpick(visibleCenter);
			}}
		>
			<span
				class="photo"
				style:left={left + 'px'}
				style:top={top + 'px'}
				style:width={w + 'px'}
				style:height={h + 'px'}
			>
				{#key src}
					<img
						{src}
						alt=""
						draggable="false"
						onload={(event) => setImage(event.currentTarget)}
						onerror={(event) => setImage(event.currentTarget)}
					/>
				{/key}
				{#if point && fit}
					<span class="pin" style:left={point.x * 100 + '%'} style:top={point.y * 100 + '%'}></span>
				{/if}
			</span>
		</button>
		<div class="controls" role="group" aria-label={italian ? 'Immagine' : 'Image'}>
			<p class="hint">
				{readOnly ? (italian ? 'Ingrandisci e trascina per spostarti.' : 'Zoom and drag to pan.') : italian
					? 'Tocca per scegliere un punto. Trascina per spostare la vista.'
					: 'Tap to set a reference point. Drag to pan.'}
			</p>
			<button type="button" title={zoomOut} aria-label={zoomOut} disabled={!fit || !level} onclick={() => zoom(level - 1)}>
				<Minus size={17} />
			</button>
			<output aria-label={italian ? 'Zoom rispetto alla vista iniziale' : 'Zoom relative to fit'}>{levels[level] * 100}%</output>
			<button type="button" title={zoomIn} aria-label={zoomIn} disabled={!fit || level === levels.length - 1} onclick={() => zoom(level + 1)}>
				<Plus size={17} />
			</button>
			<button type="button" title={reset} aria-label={reset} disabled={!fit || !level} onclick={() => zoom(0)}>
				<Maximize size={16} />
			</button>
			{#if !readOnly}
			<button type="button" title={clear} aria-label={clear} disabled={!point} onclick={() => onpick(null)}>
				<PinOff size={16} />
				<span>{italian ? 'Rimuovi' : 'Remove'}</span>
			</button>
			{/if}
		</div>
		<span id={helpId} class="sr-only">
			{readOnly ? (italian ? 'Usa le frecce per spostarti.' : 'Use the arrow keys to pan.') : italian
				? 'Invio posiziona il punto al centro. Muovilo con le frecce, usa Maiusc per dieci pixel. Ctrl e frecce spostano la vista. Canc rimuove il punto.'
				: 'Enter sets the point at the center. Move it with the arrow keys, hold Shift for ten pixels. Ctrl and arrows pan. Delete removes the point.'}
		</span>
		{#if !readOnly}<span class="sr-only" role="status">
			{#if point && loaded}
				{italian ? 'Punto di riferimento' : 'Reference point'} X {Math.round(point.x * loaded.width)}, Y {Math.round(point.y * loaded.height)}
			{:else}
				{italian ? 'Nessun punto di riferimento' : 'No reference point'}
			{/if}
		</span>{/if}
	{/if}
</div>

<style>
	.viewer {
		display: grid;
		grid-template: minmax(0, 1fr) auto / minmax(0, 1fr);
		flex: 1 1 0;
		min-width: 0;
		min-height: 0;
		overflow: hidden;
		container-type: inline-size;
		background: var(--muted);
		color: var(--foreground);
	}
	.frame {
		position: relative;
		min-width: 0;
		min-height: 0;
		padding: 0;
		border: none;
		overflow: hidden;
		touch-action: none;
		user-select: none;
		background: transparent;
		cursor: crosshair;
	}
	.frame.preview { cursor: grab; }
	.frame.panning { cursor: grabbing; }
	.photo {
		position: absolute;
		pointer-events: none;
		background: repeating-conic-gradient(#ddd 0 25%, #f8f8f8 0 50%) 0 0 / 16px 16px;
		box-shadow: 0 1px 5px #0002;
	}
	img {
		display: block;
		width: 100%;
		height: 100%;
	}
	.pin {
		position: absolute;
		transform: translate(-50%, -50%);
		border: 3px solid #e11d48;
		border-radius: 50%;
		width: 16px;
		height: 16px;
		box-shadow: 0 0 0 2px white, inset 0 0 0 1px white, 0 1px 5px 1px #000a;
	}
	.controls {
		display: flex;
		align-items: center;
		justify-content: center;
		gap: 4px;
		padding: 5px;
		font-size: 13px;
		background: var(--background);
		border-top: 1px solid var(--border);
	}
	.controls button {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		gap: 6px;
		min-width: 36px;
		min-height: 36px;
		padding: 0 8px;
		border-radius: 7px;
		cursor: pointer;
	}
	.controls button:hover:enabled { background: var(--muted); }
	.controls button:disabled { opacity: 0.45; cursor: default; }
	button:focus-visible { outline: 2px solid var(--ring); outline-offset: -3px; }
	output { width: 4em; text-align: center; font-variant-numeric: tabular-nums; }
	.hint { margin: 0 auto 0 8px; color: var(--muted-foreground); }
	.error { place-self: center; padding: 1rem; text-align: center; }
	@container (max-width: 670px) {
		.hint { display: none; }
	}
	@container (max-width: 310px) {
		.controls button span { display: none; }
	}
</style>
