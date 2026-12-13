<script lang="ts">
	import Waterfall from './Waterfall.svelte';
	import { track, record, finish, report, type Phase } from './progress';
	let phases = $state<Phase[]>([]);
	let activity = $state('');
	import { onMount } from 'svelte';
	import {
		ImagePlus,
		X,
		ScanText,
		Download,
		Undo2,
		WandSparkles,
		Paperclip,
		Check,
		Image as ImageIcon
	} from '@lucide/svelte';
	import { loadGraphic, exportGraphic, type GraphicPage } from './files';
	import {
		inferStyle,
		paintEdit,
		refineRegion,
		fontFamilies,
		type Rect,
		type TextStyle
	} from './precision';
	import { repair, generate } from './engines';
	import { locate } from './locate';
	import SelectionSurface from './SelectionSurface.svelte';

	import { locateMany, overlaps } from './locate';
	import { compose, bitmapLayer, crop, dimensions, layerFits, type Layer } from './layers';
	import { encodeProject, decodeProject } from './project';
	import type { DocumentProfile } from './document-reader';
	import OcrPanel from './OcrPanel.svelte';
	import ScanTools from './ScanTools.svelte';
	import DocumentReader from './DocumentReader.svelte';
	import MarkupTools from './MarkupTools.svelte';
	import MaskSurface from './MaskSurface.svelte';
	import LayersPanel from './LayersPanel.svelte';
	import InfoSection from './InfoSection.svelte';
	import './document-tools.css';
	const modes = [
		['precise', 'Precise edit'],
		['scan', 'Scan'],
		['markup', 'Annotate'],
		['read', 'Read'],
		['creative', 'Creative'],
		['layers', 'Layers']
	] as const;
	type Mode = (typeof modes)[number][0];
	let mode = $state<Mode>('precise');
	let creative = $derived(mode === 'creative');
	let layers = $state.raw<Layer[]>([]);
	let history = $state.raw<Layer[][]>([]);
	let future = $state.raw<Layer[][]>([]);
	let mergeUntil = 0;
	let surface = $state<SelectionSurface>();
	function focusOCR(box: Rect) {
		select(box);
		void surface?.focusArea(box);
	}
	function redactOCR(rows: Rect[]) {
		if (!rows.length || !current) return;
		const pendingRows = rows.map(
			(box, index): Layer => ({
				name: 'Redaction ' + (index + 1),
				visible: true,
				opacity: 100,
				box: { ...box },
				background: '#000000',
				erase: true
			})
		);
		if (updateLayers([...layers, ...pendingRows]))
			hint = 'Check all redactions in the PNG before sharing. The project keeps the original.';
	}
	let aux = $state.raw<HTMLCanvasElement | null>(null);
	let mask = $state.raw<HTMLCanvasElement | null>(null);
	let drawing = $state<'rect' | 'smart' | 'brush' | 'subtract'>('rect');
	let brushSize = $state(25);
	let multiple = $state(false);
	let scanCommand = $state('');
	let edits = $state<Layer[]>([]);
	let selectedEdit = $state(0);
	let hint = $state('');
	let supportsMask = $derived(mode === 'precise' || creative || mode === 'markup');
	let lockedScan = $derived(mode === 'scan' && !!aux);
	function chooseSelection(next: typeof drawing) {
		if (next === 'rect' || drawing === 'rect') clearArea();
		drawing = next;
	}
	function drawSelection(next: HTMLCanvasElement | null, box: Rect | null) {
		if (!box || !next) {
			clearArea();
			return;
		}
		select(box);
		mask = next;
	}
	function updateLayers(next: Layer[], merge = false) {
		const base = original?.canvas;
		if (!base || busy) return false;
		if (!layerFits(next, base)) {
			error = 'A layer would be outside the page. Check the scan size and layer position.';
			return false;
		}
		const countPixels = (ls: Layer[]) =>
			ls.reduce(
				(n, l) => n + l.box.width * l.box.height * (Number(!!l.bitmap) + Number(!!l.mask)),
				0
			);
		if (next.length > 40 || countPixels(next) > 96_000_000) {
			error = 'This stack is too large. Save your work and continue on a flattened PNG.';
			return false;
		}
		const result = compose(base, next);
		if (!merge || Date.now() > mergeUntil) {
			const snapshots = [...history, layers].slice(-10);
			while (snapshots.length > 1 && snapshots.reduce((n, l) => n + countPixels(l), 0) > 96_000_000)
				snapshots.shift();
			history = snapshots;
		}
		mergeUntil = merge ? Date.now() + 550 : 0;
		future = [];
		layers = next;
		current = result;
		clearArea();
		return true;
	}
	function travel(redo = false) {
		if (!original) return;
		const past = redo ? future : history;
		if (!past.length) return;
		if (redo) {
			history = [...history, layers];
			future = past.slice(0, -1);
		} else {
			future = [...future, layers];
			history = past.slice(0, -1);
		}
		layers = past[past.length - 1];
		current = compose(original.canvas, layers);
		mergeUntil = 0;
		clearArea();
	}
	function saveProject() {
		const base = original?.canvas;
		if (!base) return;
		void run('Saving project', async (signal) => {
			report(signal, 'Encoding project', layers.length + ' layers');
			const data = await encodeProject(base, layers);
			signal.throwIfAborted();
			const link = document.createElement('a');
			link.href = URL.createObjectURL(data);
			link.download = (opened?.name.replace(/\.[^.]+$/, '') || 'image') + '.pngstudio';
			link.click();
			setTimeout(() => URL.revokeObjectURL(link.href), 60000);
		});
	}
	async function batch() {
		const source = current;
		if (!source) return;
		await run('Finding requested changes', async (signal) => {
			const found = await locateMany(source, request, model, signal);
			signal.throwIfAborted();
			report(signal, 'Matching fonts and colors', found.length + ' areas');
			const queue = found.map((m, i): Layer => {
				const box = m.kind === 'text' ? refineRegion(source, m.region) : m.region;
				return {
					box,
					visible: true,
					opacity: 100,
					name: m.oldText?.slice(0, 65) || 'Erase ' + (i + 1),
					...(m.kind === 'text'
						? { text: m.newText, style: inferStyle(source, box, m.oldText) }
						: { erase: true })
				};
			});
			if (queue.some((l, i) => queue.slice(i + 1).some((other) => overlaps(l.box, other.box))))
				throw new Error('The detected areas overlap. Try separate edits.');
			clearArea();
			drawing = 'rect';
			report(signal, 'Preparing changes', 'Independent layers', queue.length, queue.length);
			edits = queue;
			selectedEdit = 0;
			region = queue[0].box;
		});
	}
	function setQueued(index: number) {
		selectedEdit = index;
		region = edits[index].box;
		comparing = false;
	}
	function changeQueue(index: number) {
		edits = edits.filter((_, i) => i !== index);
		if (edits.length) setQueued(0);
		else clearArea();
	}
	interface Props {
		startMode?: Mode;
		file?: File;
		instruction: string;
		startCreative: boolean;
		autoLocate: boolean;
		model: string;
		vision: boolean;
		onclose: () => void;
		onattach: (file: File) => void;
	}
	let {
		file,
		instruction,
		startMode,
		startCreative,
		autoLocate,
		model,
		vision,
		onclose,
		onattach
	}: Props = $props();
	let profile = $derived<DocumentProfile>(
		/fattur|invoice/i.test(instruction)
			? 'invoice'
			: /refert|report|analisi/i.test(instruction)
				? 'report'
				: /ricett|prescri/i.test(instruction)
					? 'prescription'
					: /scientific|equazion|articolo/i.test(instruction)
						? 'scientific'
						: 'plain'
	);
	let dialog: HTMLDialogElement;
	let picker: HTMLInputElement;
	let request = $state('');

	let original = $state.raw<GraphicPage | null>(null);
	let current = $state.raw<HTMLCanvasElement | null>(null);

	let generated = $state.raw<HTMLCanvasElement | null>(null);
	let cleaned = $state.raw<HTMLCanvasElement | null>(null);
	let logo = $state.raw<HTMLCanvasElement | undefined>();
	let opened = $state.raw<File>();
	let pageNumber = $state(1);
	let region = $state<Rect | null>(null);
	let kind = $state<'text' | 'erase' | 'logo'>('text');
	let newText = $state('');
	let oldText = $state('');
	let style = $state<TextStyle>({
		family: 'Arial',
		size: 24,
		color: '#222222',
		bold: false,
		italic: false,
		align: 'center'
	});
	let fill = $state<'auto' | 'solid' | 'repair' | 'transparent' | 'original'>('auto');
	let color = $state('#ffffff');
	let comparing = $state(false);
	let busy = $state('');
	let error = $state('');
	let task = $state.raw<AbortController | null>(null);
	let identified = $derived(region && mode === 'precise');
	let canPaint = $derived(
		current &&
			identified &&
			(kind === 'erase' ||
				(kind === 'text' && newText.trim() && style.size > 0) ||
				(kind === 'logo' && logo)) &&
			(fill !== 'repair' || cleaned)
	);
	let pending = $derived.by((): Layer[] => {
		if (!current) return [];
		if (mode === 'scan') return aux ? [bitmapLayer(aux, 'Scan')] : [];
		if (mode === 'markup')
			return aux && region ? [bitmapLayer(aux, 'Annotation', region, mask)] : [];
		if (creative)
			return generated ? [bitmapLayer(generated, 'FLUX', region ?? dimensions(current), mask)] : [];
		if (mode !== 'precise') return [];
		if (edits.length) return edits;
		if (!region || !canPaint) return [];
		const bg =
			fill === 'solid' ? color : fill === 'transparent' || fill === 'original' ? fill : undefined;
		const clean = fill === 'repair' ? (cleaned ?? undefined) : undefined;
		if (kind === 'logo') {
			const stamp = paintEdit(current, region, {
				kind,
				text: '',
				style,
				logo,
				background: bg,
				cleaned: clean
			});
			return [bitmapLayer(stamp, 'Logo', region, mask)];
		}
		return [
			{
				box: { ...region },
				name: kind === 'text' ? newText.slice(0, 65) : 'Erase',
				visible: true,
				opacity: 100,
				...(kind === 'text' ? { text: newText, style: { ...style } } : { erase: true }),
				background: bg,
				bitmap: clean ? crop(clean, region) : undefined,
				mask: mask ? crop(mask, region) : undefined
			}
		];
	});
	let preview = $derived(
		creative && generated && !mask
			? generated
			: mode === 'scan'
				? aux
				: mode === 'markup' && !mask
					? aux
					: current && pending.length
						? compose(current, pending)
						: null
	);
	let output = $derived(
		preview ?? (!region && !creative && current && (layers.length || !opened) ? current : null)
	);
	let displayed = $derived(comparing ? original?.canvas : (preview ?? current));
	function clearArea() {
		mask = null;
		edits = [];
		aux = null;
		hint = '';
		region = null;
		oldText = '';
		newText = '';
		cleaned = null;
		logo = undefined;
		fill = 'auto';
		comparing = false;
		generated = null;
		error = '';
	}
	function select(box: Rect) {
		if (!current || busy || comparing) return;
		if (edits.length) {
			if (edits.some((l, i) => i !== selectedEdit && overlaps(l.box, box))) {
				error = 'Please separate overlapping edits.';
				return;
			}
			edits[selectedEdit].box = box;
		}
		aux = null;
		hint = '';
		cleaned = null;
		generated = null;
		region = box;
		error = '';
		if (kind === 'text' && fill !== 'original' && mode === 'precise' && !edits.length)
			style = inferStyle(current, box, oldText);
	}
	function cancel() {
		task?.abort();
	}
	async function run(label: string, work: (signal: AbortSignal) => Promise<void>) {
		if (busy) return;
		const ctrl = new AbortController();
		task = ctrl;
		activity = label;
		phases = [];
		const untrackProgress = track(ctrl.signal, (name, detail, done, total) =>
			record(phases, name, detail, done, total)
		);
		report(ctrl.signal, label);
		let failed = false;
		busy = label;
		error = '';
		try {
			await work(ctrl.signal);
			if (!ctrl.signal.aborted) await new Promise((resolve) => requestAnimationFrame(resolve));
		} catch (e) {
			failed = true;
			if (!ctrl.signal.aborted)
				error = e instanceof Error ? e.message : 'This edit could not be completed.';
		} finally {
			finish(phases, ctrl.signal.aborted ? 'cancelled' : failed ? 'failed' : undefined);
			untrackProgress();
			task = null;
			busy = '';
		}
	}
	async function openFile(next: File, page = 1) {
		await run('Opening document', async (signal) => {
			if (next.name.toLowerCase().endsWith('.pngstudio')) {
				report(
					signal,
					'Reading project',
					'PNG layers · ' + (next.size / 1048576).toFixed(1) + ' MiB'
				);
				const project = await decodeProject(next);
				report(signal, 'Compositing layers', project.layers.length + ' layers');
				signal.throwIfAborted();
				const canvas = project.base;
				if (!layerFits(project.layers, canvas))
					throw new Error('Invalid layer positions in this project.');
				const scene = compose(canvas, project.layers);
				original = {
					canvas,
					pages: 1,
					pageWidth: canvas.width * 0.75,
					pageHeight: canvas.height * 0.75
				};
				opened = next;
				pageNumber = 1;
				layers = project.layers;
				history = [];
				future = [];
				current = scene;
				drawing = 'rect';
				clearArea();
				mode = 'layers';
				return;
			}
			report(signal, 'Decoding source', (next.size / 1048576).toFixed(1) + ' MiB');
			const loaded = await loadGraphic(next, page);
			report(
				signal,
				'Rendering preview',
				loaded.canvas.width + ' × ' + loaded.canvas.height + ' px'
			);
			signal.throwIfAborted();
			opened = next;
			pageNumber = page;
			original = loaded;
			current = loaded.canvas;
			history = [];
			layers = [];
			future = [];
			drawing = 'rect';
			clearArea();
		});
	}
	async function find() {
		const canvas = current;
		if (!canvas || !vision || !request.trim()) return;
		if (multiple) return batch();
		await run('Finding the area with your vision model', async (signal) => {
			const match = await locate(canvas, request, model, signal);
			signal.throwIfAborted();
			report(signal, 'Refining selection', match.kind);
			const box = match.kind === 'text' ? refineRegion(canvas, match.region) : match.region;
			clearArea();
			drawing = 'rect';
			kind = match.kind;
			region = box;
			oldText = match.oldText;
			newText = match.newText;
			if (kind === 'text') {
				report(signal, 'Matching local fonts', fontFamilies.length + ' families');
				style = inferStyle(canvas, box, oldText);
				report(signal, 'Drawing replacement', style.family + ' · ' + style.size + ' px');
			}
		});
	}
	function rebuild() {
		const source = current,
			box = region;
		if (!source || !box) return;
		return run('Rebuilding the selected background with LaMa', async (signal) => {
			const result = await repair(source, box, signal, mask);
			signal.throwIfAborted();
			cleaned = result;
		});
	}
	function create() {
		if (!request.trim()) return;
		return run(current ? 'Editing with FLUX' : 'Creating with FLUX', async (signal) => {
			const result = await generate(request.trim(), current ?? undefined, signal, region);
			signal.throwIfAborted();
			comparing = false;
			generated = result;
		});
	}
	function commit() {
		if (!preview) return;
		if (!current) {
			const canvas = preview;
			original = {
				canvas,
				pages: 1,
				pageWidth: canvas.width * 0.75,
				pageHeight: canvas.height * 0.75
			};
			current = canvas;
			clearArea();
		} else if (
			!updateLayers([
				...layers,
				...pending.map((l) => ({
					...l,
					box: { ...l.box },
					style: l.style ? { ...l.style } : undefined
				}))
			])
		)
			return;
		request = '';
		if (creative) mode = 'precise';
		hint = 'Edit kept · ' + layers.length + ' layers';
	}
	function publish(format: 'png' | 'pdf', attach = false) {
		const result = output;
		if (!result) return;
		return run('Preparing your file', async (signal) => {
			const samePage =
				result.width === original?.canvas.width && result.height === original?.canvas.height;
			report(
				signal,
				'Encoding ' + format.toUpperCase(),
				result.width + ' × ' + result.height + ' px'
			);
			const blob = await exportGraphic(
				result,
				format,
				samePage ? original?.pageWidth : undefined,
				samePage ? original?.pageHeight : undefined
			);
			signal.throwIfAborted();
			report(
				signal,
				attach ? 'Attaching to chat' : 'Sending to Downloads',
				(blob.size / 1024).toFixed(1) + ' KiB'
			);
			const base = opened?.name.replace(/\.[^.]+$/, '') || 'image';
			const suffix = original && original.pages > 1 ? '-page-' + pageNumber : '';
			const name = base + suffix + '-edited.' + format;
			if (attach) {
				onattach(new File([blob], name, { type: blob.type }));
				return;
			}
			const href = URL.createObjectURL(blob);
			const link = document.createElement('a');
			link.href = href;
			link.download = name;
			link.click();
			setTimeout(() => URL.revokeObjectURL(href), 60000);
		});
	}
	function switchMode(value: Mode) {
		if (value === mode) return;
		if (preview) {
			if (!hint.startsWith('Keep edit first')) {
				hint = 'Keep edit first, or click a tab again to discard this preview.';
				return;
			}
			clearArea();
		}
		if (value === 'layers' || mode === 'layers' || ((value === 'scan' || value === 'read') && mask))
			clearArea();
		if (value === 'read' || value === 'scan' || value === 'layers') drawing = 'rect';
		mode = value;
		comparing = false;
		error = '';
		generated = null;
		aux = null;
		hint = '';
		if (mode === 'precise' && current && region && kind === 'text')
			style = inferStyle(current, region, oldText);
	}
	function choose(input: HTMLInputElement, isLogo = false) {
		const selected = input.files?.[0];
		input.value = '';
		if (!selected) return;
		if (!isLogo) {
			void openFile(selected);
			return;
		}
		void run('Loading logo', async (signal) => {
			const page = await loadGraphic(selected);
			signal.throwIfAborted();
			logo = page.canvas;
		});
	}
	onMount(() => {
		request = instruction;
		scanCommand = startMode === 'scan' ? instruction : '';
		mode = startMode ?? (startCreative ? 'creative' : 'precise');
		multiple =
			/(?:\b(?:e poi|inoltre|anche|and then|also|then)\b|(?:\be\b|\band\b|,|;)\s*(?:sostituisci|cambia|modifica|cancella|rimuovi|correggi|change|replace|remove|erase)\b)/i.test(
				instruction
			);
		dialog.showModal();
		if (file)
			void openFile(file).then(() => {
				if (
					mode === 'precise' &&
					/\b(?:aggiungi|inserisci|add|insert)\b.*\b(?:immagine|image|logo|testo|text|scritta)\b/i.test(
						instruction
					)
				) {
					kind = /\b(?:logo|immagine|image)\b/i.test(instruction) ? 'logo' : 'text';
					fill = 'original';
					if (kind === 'text') newText = instruction.match(/["“«]([^"”»]+)["”»]/)?.[1] ?? '';
					hint = 'Choose Select below the image, then drag a rectangle where you want to place the new element.';
				} else if (autoLocate && mode === 'precise' && !error && dialog?.open) void find();
			});
		return () => {
			cancel();
			dialog?.close();
		};
	});
</script>

<dialog
	bind:this={dialog}
	aria-label="Image studio"
	oncancel={(e) => {
		e.preventDefault();
		if (busy) cancel();
		else onclose();
	}}
>
	<div class="studio">
		<header>
			<div class="brand"><ImageIcon size={19} /><strong>Image studio</strong></div>
			<div class="tabs sections">
				{#each modes as option}
					<div class="tab-item">
					<button
						disabled={!!busy}
						aria-pressed={mode === option[0]}
						onclick={() => switchMode(option[0])}
					>
						{#if option[0] === 'creative'}<WandSparkles size={15} />{/if}{option[1]}{option[0] ===
							'layers' && layers.length
							? ' · ' + layers.length
							: ''}
					</button>
					<InfoSection section={option[0]} title={option[1]} />
					</div>
				{/each}
			</div>
			<button class="icon" aria-label="Close editor" onclick={onclose}><X size={20} /></button>
		</header>
		<div class="workspace" class:reader={mode === 'read'}>
			<section class="stage" aria-label="Artwork">
				<div class="bar">
					<button onclick={() => picker.click()} disabled={!!busy}
						><ImagePlus size={16} />{opened ? 'Open another' : 'Open file'}</button
					>
					<input
						hidden
						bind:this={picker}
						type="file"
						accept="image/png,image/jpeg,image/webp,application/pdf,.pngstudio"
						onchange={(e) => choose(e.currentTarget)}
					/>
					{#if opened}<span class="filename" title={opened.name}>{opened.name}</span>{/if}
					{#if opened && original && original.pages > 1}
						<select
							aria-label="PDF page"
							disabled={!!busy}
							value={pageNumber}
							onchange={(e) => {
								if (opened) void openFile(opened, Number(e.currentTarget.value));
							}}
						>
							{#each Array.from({ length: original.pages }, (_, i) => i + 1) as n}
								<option value={n}>Page {n} / {original.pages}</option>
							{/each}
						</select>
					{/if}
					{#if original && (output || current !== original.canvas)}
						<button
							class="compare"
							aria-pressed={comparing}
							onclick={() => (comparing = !comparing)}
							>{comparing ? 'Show edit' : 'Original'}</button
						>
					{/if}
				</div>
				{#if current && supportsMask && !edits.length}
					<div class="masks">
						<select
							aria-label="Selection method"
							disabled={!!busy}
							value={drawing}
							onchange={(e) => chooseSelection(e.currentTarget.value as typeof drawing)}
						>
							<option value="rect">Rectangle</option><option value="smart">Smart contour</option>
							<option value="brush">Brush</option><option value="subtract">Subtract brush</option>
						</select>
						{#if drawing === 'brush' || drawing === 'subtract'}<input
								aria-label="Brush size"
								type="range"
								min="1"
								max={Math.max(80, Math.round(Math.min(current.width, current.height) * 0.25))}
								bind:value={brushSize}
							/><span>{brushSize}px</span>
						{:else if drawing === 'smart'}<span>Choose Select below, then click an object.</span>
						{:else}<span>Choose Select below to draw or adjust an area.</span>{/if}
					</div>
				{/if}
				{#if displayed && current && supportsMask && drawing !== 'rect' && !comparing}
					<MaskSurface
						canvas={displayed}
						source={current}
						{mask}
						tool={drawing}
						size={brushSize}
						disabled={!!busy}
						onchange={drawSelection}
					/>
				{:else if displayed}
					<SelectionSurface
						bind:this={surface}
						canvas={displayed}
						region={!comparing && !lockedScan ? region : null}
						disabled={!!busy || comparing || !current || lockedScan || mode === 'layers'}
						onselect={select}
					/>
				{:else}
					<div class="empty">
						<div class="mark"><ImagePlus size={34} /></div>
						<strong
							>{creative ? 'Start with a description' : 'Choose a document or an image'}</strong
						>
						<p>
							{creative
								? 'Use a reference image to guide the result.'
								: 'PNG, JPEG, WebP, PDF or .pngstudio'}
						</p>
						<button class="outline" onclick={() => picker.click()} disabled={!!busy}
							>{creative ? 'Add reference' : 'Choose file'}</button
						>
					</div>
				{/if}
				{#if phases.length}<div class="timeline">
						<Waterfall
							rows={phases}
							active={!!busy}
							title={activity}
							detail={displayed ? displayed.width + ' × ' + displayed.height + ' px' : ''}
						/>
					</div>{/if}
				<div class="caption">
					<span
						>{displayed
							? displayed.width + ' × ' + displayed.height + ' px'
							: 'Files stay on this PC'}</span
					>
					<span
						>{comparing
							? 'Original'
							: creative
								? 'FLUX.2 Klein'
								: displayed
									? mode === 'layers'
										? 'Layer preview'
										: lockedScan
											? 'Scan preview'
											: mask
												? 'Custom selection'
														: 'Drag to pan · choose Select to edit'
									: ''}</span
					>
				</div>
			</section>
			<aside>
				<div class="scroll" class:large={mode === 'read'}>
					{#if mode === 'precise' || creative}
						<label class="field">
							<span>{creative ? 'Describe the image' : 'What should change?'}</span>
							<textarea
								rows="3"
								disabled={!!busy}
								bind:value={request}
								oninput={() => {
									generated = null;
									comparing = false;
								}}
								placeholder={creative
									? 'A watercolour garden on a sunny afternoon…'
									: 'Change the date to 25 MAGGIO'}
							></textarea>
						</label>
						{#if creative}
							<button class="main wide" disabled={!!busy || !request.trim()} onclick={create}
								><WandSparkles size={16} />{region
									? 'Edit selection'
									: current
										? 'Edit reference'
										: 'Generate image'}</button
							>
							{#if current}
								<p>
									{region
										? 'Only the selected rectangle will change. Check the edges before downloading.'
										: 'Choose Select below the image and drag to limit FLUX to a rectangle, or redraw the whole image. The original size and transparency are preserved.'}
								</p>
							{/if}
							<p>FLUX may change lettering or layout. Use Precise edit for exact text.</p>
						{:else}
							{#if vision}
								<label class="multi"
									><input type="checkbox" disabled={!!busy} bind:checked={multiple} />Find multiple
									edits · up to 8</label
								>
								<button
									class="outline wide"
									disabled={!!busy || !request.trim() || !current}
									onclick={find}><ScanText size={17} />Find and preview</button
								>
							{:else}
								<p>
									Choose Select below the image and drag to select an area. Automatic selection needs a vision model.
								</p>
							{/if}
							{#if edits.length}
								<strong>Review {edits.length} changes</strong>
								<p>Select a row to adjust its rectangle. Keep the changes as separate layers.</p>
								{#each edits as edit, i}
									<div class="queued" class:focused={i === selectedEdit}>
										<div class="row">
											<button class="queueName" onclick={() => setQueued(i)}
												>{i + 1}. {edit.name}</button
											>
											<button aria-label={'Remove edit ' + (i + 1)} onclick={() => changeQueue(i)}
												><X size={15} /></button
											>
										</div>
										{#if edit.style}<input
												aria-label={'Replacement ' + (i + 1)}
												maxlength="500"
												bind:value={edit.text}
												onfocus={() => setQueued(i)}
											/>{:else}<p>Erase selection</p>{/if}
									</div>
								{/each}
							{:else}
								<div class="tabs tools">
									{#each ['text', 'erase', 'logo'] as tool}
										<button
											disabled={!!busy}
											aria-pressed={kind === tool}
											onclick={() => {
												kind = tool as typeof kind;
												if (kind === 'erase' && fill === 'original') fill = 'auto';
												comparing = false;
											}}>{tool === 'text' ? 'Text' : tool === 'erase' ? 'Erase' : 'Logo'}</button
										>
									{/each}
								</div>
								{#if !region}
									<p>
										Select the complete text or object, including its edges. The surrounding artwork
										stays intact.
									</p>
								{:else}
									{#if kind === 'text'}
										{#if oldText}<p class="detected">Detected · {oldText}</p>{/if}
										<label class="field"
											><span>{fill === 'original' ? 'Text to add' : 'Replacement text'}</span><input
												type="text"
												disabled={!!busy}
												bind:value={newText}
												placeholder="New text"
												maxlength="500"
											/></label
										>
										<div class="row">
											<select
												aria-label="Typeface"
												style:font-family={style.family}
												bind:value={style.family}
											>
												{#each fontFamilies as family}<option
														value={family}
														style:font-family={family}>{family}</option
													>{/each}
											</select>
											<input
												type="number"
												aria-label="Font size"
												bind:value={style.size}
												min="1"
												max="8192"
											/>
											<input type="color" aria-label="Text color" bind:value={style.color} />
										</div>
										<div class="row">
											<button
												aria-label="Bold"
												class="outline"
												aria-pressed={style.bold}
												onclick={() => {
													style.bold = !style.bold;
													style.weight = style.bold ? 700 : 400;
												}}><b>B</b></button
											>
											<button
												aria-label="Italic"
												class="outline"
												aria-pressed={style.italic}
												onclick={() => (style.italic = !style.italic)}><i>I</i></button
											>
											<select aria-label="Text alignment" bind:value={style.align}
												><option value="left">Left</option><option value="center">Center</option
												><option value="right">Right</option></select
											>
										</div>
										<div class="row type-details">
											<label
												>Weight
												<select
													value={style.weight ?? (style.bold ? 700 : 400)}
													onchange={(e) => {
														style.weight = Number(e.currentTarget.value);
														style.bold = style.weight >= 600;
													}}
												>
													{#each [100, 200, 300, 400, 500, 600, 700, 800, 900] as weight}<option
															value={weight}>{weight}</option
														>{/each}
												</select></label
											>
											<label
												>Spacing (px)<input
													type="number"
													min="-100"
													max="100"
													step=".1"
													value={style.letterSpacing ?? 0}
													onchange={(e) =>
														(style.letterSpacing = Math.min(
															100,
															Math.max(-100, e.currentTarget.valueAsNumber || 0)
														))}
												/></label
											>
										</div>
									{:else if kind === 'logo'}
										<label class="field"
											><span>{fill === 'original' ? 'Image to add' : 'Replacement logo'}</span
											><input
												type="file"
												disabled={!!busy}
												accept="image/png,image/jpeg,image/webp"
												onchange={(e) => choose(e.currentTarget, true)}
											/></label
										>
									{/if}
									<label class="field">
										<span>Background</span>
										<select aria-label="Background" bind:value={fill} disabled={!!busy}>
											<option value="auto">Match nearby color</option>
											{#if kind !== 'erase'}<option value="original">Keep image underneath</option
												>{/if}
											<option value="transparent">Transparent · PNG</option>
											<option value="solid">Choose a color</option>
											<option value="repair">Rebuild texture · LaMa</option>
										</select>
									</label>
									{#if fill === 'solid'}<input
											aria-label="Background color"
											type="color"
											bind:value={color}
										/>{/if}
									{#if fill === 'repair' && !cleaned}<button
											class="outline wide"
											disabled={!!busy}
											onclick={rebuild}>Rebuild background</button
										>{/if}
								{/if}
							{/if}
						{/if}
					{:else if !current}
						<strong>Choose a PNG to begin</strong>
						<p>Open a local image or an editable .pngstudio project.</p>
						<button class="outline" disabled={!!busy} onclick={() => picker.click()}
							>Browse files</button
						>
					{:else if mode === 'scan'}
						{#key current}<ScanTools
								preset={scanCommand}
								consume={() => (scanCommand = '')}
								source={current}
								{region}
								busy={!!busy}
								{run}
								onpreview={(c) => {
									aux = c;
									comparing = false;
								}}
							/>{/key}
					{:else if mode === 'read'}
						{#key current}
							<OcrPanel
								source={current}
								{region}
								busy={!!busy}
								{run}
								onselect={focusOCR}
								onredact={redactOCR}
							/>
							<DocumentReader
								source={current}
								{region}
								{model}
								{vision}
								busy={!!busy}
								{run}
								initialProfile={profile}
							/>{/key}
					{:else if mode === 'markup'}
						<MarkupTools
							{instruction}
							source={current}
							{region}
							busy={!!busy}
							onpreview={(c) => {
								aux = c;
							}}
						/>
					{:else if mode === 'layers'}
						<LayersPanel {layers} busy={!!busy} onchange={updateLayers} onsave={saveProject} />
					{/if}
				</div>
				<div class="export">
					{#if hint}<p>{hint}</p>{/if}
					{#if !busy && (region || preview || history.length || future.length)}
						<div class="row actions">
							{#if region || preview}<button onclick={clearArea}>Reset area</button>{/if}
							{#if history.length}<button onclick={() => travel()}><Undo2 size={14} />Undo</button
								>{/if}
							{#if future.length}<button onclick={() => travel(true)}>Redo</button>{/if}
							{#if preview}<button
									class="outline"
									disabled={edits.some((l) => l.style && !l.text?.trim())}
									onclick={commit}><Check size={15} />Keep edit</button
								>{/if}
						</div>
					{/if}
					{#if error}<p role="alert">{error}</p>{/if}
					{#if busy}
						<div class="row">
							<span role="status">{busy}…</span><button class="outline" onclick={cancel}
								>Cancel</button
							>
						</div>
					{:else}
						{#if original && original.pages > 1}<p>Only page {pageNumber} will be exported.</p>{/if}
						<div class="row">
							<button
								class="main"
								disabled={!output || edits.some((l) => l.style && !l.text?.trim())}
								onclick={() => publish('png')}><Download size={16} />PNG</button
							>
							<button
								class="main"
								disabled={!output || edits.some((l) => l.style && !l.text?.trim())}
								onclick={() => publish('pdf')}><Download size={16} />PDF</button
							>
							{#if vision}<button
									class="outline"
									title="Attach edited PNG to chat"
									aria-label="Attach edited PNG to chat"
									disabled={!output || edits.some((l) => l.style && !l.text?.trim())}
									onclick={() => publish('png', true)}><Paperclip size={16} /></button
								>{/if}
						</div>
					{/if}
				</div>
			</aside>
		</div>
	</div>
</dialog>

<style>
	dialog {
		width: 100vw;
		height: 100dvh;
		margin: auto;
		padding: 0;
		max-width: 100vw;
		max-height: 100dvh;
		pointer-events: auto;
		overflow: hidden;
		color: var(--foreground);
		background: var(--background);
		border: 0;
		border-radius: 0;
		box-shadow: 0 24px 88px #0004;
		font-size: 14px;
	}
	dialog::backdrop {
		background: #07142288;
		backdrop-filter: blur(5px);
	}
	.studio,
	.stage,
	aside,
	.scroll,
	.field,
	.empty {
		display: flex;
		flex-direction: column;
		min-height: 0;
		min-width: 0;
	}
	.studio {
		height: 100%;
	}
	header,
	.brand,
	.bar,
	.tabs,
	.caption,
	.row,
	button,
	.mark {
		display: flex;
		align-items: center;
		gap: 8px;
	}
	header,
	.caption {
		justify-content: space-between;
	}
	header {
		padding: 14px 20px;
		border-bottom: 1px solid var(--border);
	}
	.brand {
		font-size: 16px;
	}
	.workspace {
		display: grid;
		grid-template-columns: minmax(0, 1fr) 340px;
		min-height: 0;
		flex: 1;
	}
	.stage {
		background: var(--muted);
		padding: 12px 16px;
		gap: 10px;
	}
	.bar {
		min-width: 0;
		font-size: 13px;
	}
	.bar select {
		width: auto;
		max-width: 135px;
	}
	.filename {
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
		color: var(--muted-foreground);
	}
	.compare {
		margin-left: auto;
	}
	.empty {
		margin: auto;
		align-items: center;
		text-align: center;
		gap: 10px;
	}
	.empty strong {
		font-size: 18px;
	}
	.empty button,
	.bar button {
		background: var(--background);
	}
	.mark {
		padding: 16px;
		border-radius: 22px;
		background: var(--background);
		margin-bottom: 6px;
	}
	.caption,
	p {
		color: var(--muted-foreground);
		font-size: 12px;
		line-height: 1.5;
		overflow-wrap: anywhere;
	}
	aside {
		border-left: 1px solid var(--border);
	}
	.scroll {
		padding: 20px;
		overflow: auto;
		gap: 14px;
		flex: 1;
	}
	.scroll > * {
		flex-shrink: 0;
	}
	.field {
		gap: 6px;
		font-size: 13px;
		font-weight: 550;
	}
	input,
	textarea,
	select {
		border: 1px solid var(--border);
		border-radius: 9px;
		padding: 8px 10px;
		min-width: 0;
		width: 100%;
		background: var(--background);
		color: inherit;
		font-size: 14px;
		font-weight: 400;
	}
	textarea {
		resize: vertical;
		min-height: 64px;
		max-height: 25vh;
	}
	input[type='number'] {
		width: 72px;
	}
	input[type='color'] {
		flex: none;
		width: 40px;
		height: 38px;
		padding: 3px;
		cursor: pointer;
	}
	button {
		justify-content: center;
		white-space: nowrap;
		font-size: 13px;
		font-weight: 550;
		min-height: 36px;
		padding: 6px 11px;
		border-radius: 9px;
		cursor: pointer;
		transition: background 0.15s;
	}
	button:disabled {
		opacity: 0.48;
		cursor: default;
	}
	button:enabled:hover {
		background: var(--muted);
		box-shadow: inset 0 0 0 1px var(--border);
	}
	button:focus-visible,
	input:focus-visible,
	select:focus-visible,
	textarea:focus-visible {
		outline: 2px solid var(--primary);
		outline-offset: 1px;
	}
	.icon {
		padding: 6px 8px;
	}
	.tabs {
		background: var(--muted);
		padding: 4px;
		gap: 2px;
		border-radius: 12px;
	}
	.tabs button {
		min-height: 32px;
		flex: 1;
	}
	.tab-item { display: flex; align-items: center; min-width: 0; }
	.tabs button[aria-pressed='true'] {
		background: var(--background);
		box-shadow: 0 1px 4px #0002;
	}
	.outline {
		border: 1px solid var(--border);
	}
	.outline[aria-pressed='true'],
	.main,
	.main:enabled:hover {
		background: var(--primary);
		color: var(--primary-foreground);
	}
	.main:enabled:hover {
		opacity: 0.86;
	}
	.wide {
		width: 100%;
	}
	.export {
		border-top: 1px solid var(--border);
		padding: 14px 20px;
	}
	.export p {
		margin-bottom: 8px;
		max-height: 80px;
		overflow: auto;
	}
	.export button {
		min-height: 40px;
	}
	.export .main {
		flex: 1;
	}
	.row {
		justify-content: space-between;
	}
	.scroll > .row:has(button:not([aria-label])) {
		flex-wrap: wrap;
	}
	.row button {
		padding-inline: 9px;
	}
	[role='alert'] {
		color: var(--destructive);
	}
	@media (max-width: 760px) {
		dialog {
			width: 100vw;
			height: 100dvh;
			border: none;
			border-radius: 0;
		}
		.workspace {
			grid-template-columns: 100%;
			grid-template-rows: minmax(0, 41%) minmax(0, 1fr);
		}
		header,
		.stage {
			padding: 6px 10px;
			gap: 4px;
		}
		.brand {
			font-size: 13px;
		}
		.tabs button {
			padding: 5px 8px;
			font-size: 12px;
		}
		.empty {
			gap: 5px;
		}
		.empty strong {
			font-size: 15px;
		}
		.mark,
		.filename {
			display: none;
		}
		aside {
			border-left: 0;
			border-top: 1px solid var(--border);
		}
		.scroll,
		.export {
			padding: 10px 14px;
			gap: 10px;
		}
		.bar {
			gap: 4px;
		}
		.bar button {
			font-size: 12px;
			padding: 4px 7px;
		}
		.bar select {
			max-width: 108px;
			font-size: 12px;
		}
		.caption {
			font-size: 11px;
		}
	}
	@media (max-width: 430px) {
		.brand strong {
			display: none;
		}
	}
	@media (max-height: 520px) and (min-width: 580px) {
		.workspace {
			grid-template-columns: minmax(0, 1fr) 305px;
			grid-template-rows: 100%;
		}
		.mark,
		.filename {
			display: none;
		}
		.stage,
		header {
			padding: 5px;
		}
	}

	.masks,
	.multi {
		display: flex;
		align-items: center;
		gap: 10px;
		font-size: 12px;
	}
	.masks select {
		width: 154px;
		flex: none;
		background: var(--background);
		font-size: 13px;
		padding: 6px;
		border-radius: 9px;
	}
	.masks span {
		color: var(--muted-foreground);
	}
	.masks input[type='range'] {
		max-width: 155px;
		padding: 0;
	}
	.multi input {
		width: auto;
		accent-color: var(--primary);
	}
	.type-details label {
		flex: 1;
		min-width: 0;
		font-size: 12px;
	}
	.actions {
		flex-wrap: wrap;
		margin-bottom: 8px;
		gap: 3px;
	}
	.actions button {
		min-height: 32px;
		padding: 5px 7px;
		gap: 4px;
	}
	.queued {
		border: 1px solid var(--border);
		border-radius: 10px;
		padding: 4px 8px 8px;
	}
	.queued.focused {
		border-color: var(--primary);
	}
	.queueName {
		overflow: hidden;
		text-overflow: ellipsis;
		display: block;
		min-width: 0;
		text-align: left;
	}
	.scroll.large {
		gap: 10px;
	}
	@media (min-width: 960px) {
		.workspace.reader {
			grid-template-columns: minmax(0, 1fr) 410px;
		}
	}
	@media (max-width: 880px) {
		header .brand strong {
			display: none;
		}
		.sections button {
			font-size: 12px;
			padding: 4px 7px;
		}
	}
	@media (max-width: 640px) {
		header .brand {
			display: none;
		}
		.sections {
			min-width: 0;
			overflow-x: auto;
			flex: 1;
		}
		.sections button {
			font-size: 11px;
			padding: 4px 6px;
		}
		.sections button :global(svg) {
			display: none;
		}
		.masks span {
			font-size: 10px;
		}
	}
	@media (max-width: 460px) {
		.sections {
			display: grid;
			grid-template-columns: repeat(3, 1fr);
			padding: 2px;
		}
		.sections button {
			min-height: 27px;
			font-size: 12px;
		}
	}
	input[type='checkbox'] {
		appearance: auto;
		min-height: 16px;
		width: 16px;
		padding: 0;
	}
	.timeline {
		width: 100%;
		flex: none;
		z-index: 2;
	}
	.stage {
		position: relative;
	}
	@media (max-height: 690px), (max-width: 760px) {
		.timeline:has(:global(button[aria-expanded='true'])) {
			position: absolute;
			bottom: 4px;
			left: 6px;
			width: calc(100% - 12px);
		}
		.timeline :global(.log) {
			max-height: min(155px, 21vh);
		}
	}
</style>
