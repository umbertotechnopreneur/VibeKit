<script lang="ts">
	import { report } from './progress';
	import { onDestroy } from 'svelte';
	import type { Rect } from './precision';
	import { clipOcrBox, recognizeLines, type OcrLine } from './ocr-lines';

	interface Props {
		source: HTMLCanvasElement;
		region: Rect | null;
		busy: boolean;
		run: (label: string, work: (signal: AbortSignal) => Promise<void>) => Promise<void>;
		onselect: (box: Rect) => void;
		onredact: (boxes: Rect[]) => void;
	}

	let { source, region, busy, run, onselect, onredact }: Props = $props();
	const threshold = 0.85;
	let progress = $state('');
	let scope = $state('');
	let lines = $state.raw<OcrLine[]>([]);
	let search = $state('');
	let uncertain = $state(false);
	let marked = $state<number[]>([]);
	let reviewing = $state(false);
	let active = $state(-1);
	let pending: AbortController | null = null;
	let query = $derived(search.trim().toLocaleLowerCase());
	let low = $derived(lines.filter((line) => line.confidence < threshold).length);
	let checked = $derived(new Set(marked));
	let selected = $derived(lines.filter((line) => checked.has(line.id)));
	let visible = $derived(
		reviewing
			? selected
			: lines.filter(
					(line) =>
						(!uncertain || line.confidence < threshold) &&
						(!query || line.text.toLocaleLowerCase().includes(query))
				)
	);

	onDestroy(() => pending?.abort());

	function clear() {
		scope = '';
		lines = [];
		search = '';
		uncertain = false;
		marked = [];
		reviewing = false;
		active = -1;
	}

	function scan() {
		return run('Reading text with PP-OCRv5', async (signal) => {
			const label = region ? 'Selection' : 'Page';
			const controller = new AbortController();
			const cancel = () => controller.abort();
			signal.throwIfAborted();
			pending = controller;
			signal.addEventListener('abort', cancel, { once: true });
			try {
				const located = await recognizeLines(
					source,
					region,
					controller.signal,
					(value) => (progress = value),
					signal
				);
				controller.signal.throwIfAborted();
				clear();
				lines = located;
				report(
					signal,
					'Verifying confidence',
					located.filter((l) => l.confidence < threshold).length +
						' below 85% · ' +
						located.length +
						' recognized'
				);
				scope = label;
			} finally {
				signal.removeEventListener('abort', cancel);
				pending = null;
				progress = '';
			}
		});
	}

	function toggle(id: number) {
		marked = checked.has(id) ? marked.filter((n) => n !== id) : [...marked, id];
		if (!marked.length) reviewing = false;
	}

	function redact() {
		if (!reviewing || !selected.length || busy) return;
		// Cover antialiased edges while keeping every box within the current page.
		onredact(selected.map((line) => clipOcrBox(line.box, source.width, source.height, 2)));
	}

	function download() {
		const text = lines.map((line) => line.text).join('\n');
		const link = document.createElement('a');
		link.href = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
		link.download = 'ocr-lines.txt';
		link.click();
		setTimeout(() => URL.revokeObjectURL(link.href), 10000);
	}
</script>

<section aria-label="Local OCR">
	<div class="row">
		<strong>Local OCR</strong>
		<span>PP-OCRv5</span>
		<button class="primary" type="button" disabled={busy || reviewing} onclick={scan}>
			{region ? 'OCR selection' : 'Run OCR'}
		</button>
	</div>
	{#if progress}
		<p role="status">{progress}</p>
	{:else if !scope}
		<p>
			Read the page or a selected area without a vision model. Install from Setup &gt; OCR in
			LLM.cmd.
		</p>
	{:else if !lines.length}
		<p role="status">No lines found. Select a clearer area or straighten the page in Scan.</p>
	{:else}
		{#if reviewing}
			<strong>Review {selected.length} marked {selected.length === 1 ? 'line' : 'lines'}</strong>
			<p>
				Select each line to check its location. Black rectangles extend two pixels beyond the
				detected text. Uncheck any line to keep it.
			</p>
		{:else}
			<div class="row">
				<span aria-live="polite">{scope} · {visible.length} / {lines.length} lines</span>
				<button type="button" aria-pressed={uncertain} onclick={() => (uncertain = !uncertain)}>
					Low confidence ({low})
				</button>
			</div>
			<input
				bind:value={search}
				type="search"
				aria-label="Search OCR lines"
				placeholder="Search names, numbers or text"
				autocomplete="off"
				spellcheck="false"
			/>
			<p>
				Select text to locate it. Check a box to mark the entire line for redaction. Review scores
				below 85%.
			</p>
		{/if}

		<div class="lines" role="group" aria-label="Recognized lines">
			{#each visible as line (line.id)}
				<div class="line">
					<input
						type="checkbox"
						aria-label={'Mark OCR line ' + (line.id + 1)}
						checked={checked.has(line.id)}
						disabled={busy}
						onchange={() => toggle(line.id)}
					/>
					<button
						type="button"
						class="locate"
						aria-pressed={active === line.id}
						disabled={busy}
						onclick={() => {
							active = line.id;
							onselect({ ...line.box });
						}}
					>
						<span dir="auto">{line.text || '[unclear]'}</span>
						<small class:low={line.confidence < threshold} title="OCR confidence">
							{Math.floor(line.confidence * 100)}%
						</small>
					</button>
				</div>
			{:else}
				<p>No lines match these filters.</p>
			{/each}
		</div>

		{#if reviewing}
			<p>
				OCR can miss text. Inspect the flattened PNG before sharing it. The editable project retains
				the original.
			</p>
			<div class="row">
				<button type="button" disabled={busy} onclick={() => (reviewing = false)}>Back</button>
				<button type="button" class="primary" disabled={busy} onclick={redact}>
					Redact {selected.length}
					{selected.length === 1 ? 'line' : 'lines'}
				</button>
			</div>
		{:else}
			{#if selected.length}
				<div class="row">
					<button type="button" disabled={busy} onclick={() => (marked = [])}>Unmark all</button>
					<button type="button" class="primary" disabled={busy} onclick={() => (reviewing = true)}>
						Review redactions ({selected.length})
					</button>
				</div>
				<p>The TXT download includes all recognized lines, even those marked for redaction.</p>
			{/if}
			<div class="row">
				<button type="button" disabled={busy} onclick={download}>Download TXT</button>
				<button type="button" disabled={busy} onclick={clear}>Clear OCR</button>
			</div>
		{/if}
	{/if}
</section>

<style>
	section {
		display: flex;
		flex-direction: column;
		flex: none;
		gap: 8px;
		font-size: 13px;
		border-bottom: 1px solid var(--border);
		padding-bottom: 14px;
		min-width: 0;
		overflow-wrap: anywhere;
	}
	.row,
	.line,
	.locate {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 6px;
	}
	.row {
		flex-wrap: wrap;
	}
	p,
	.row span,
	small {
		font-size: 12px;
		line-height: 1.4;
		color: var(--muted-foreground);
	}
	button,
	input[type='search'] {
		border-radius: 8px;
		border: 1px solid var(--border);
		background: var(--background);
		color: inherit;
		padding: 6px 9px;
		min-height: 34px;
		min-width: 0;
	}
	button,
	input[type='checkbox'] {
		cursor: pointer;
	}
	input[type='checkbox'] {
		width: 16px;
		height: 16px;
		flex: none;
		accent-color: var(--primary);
	}
	input[type='search'] {
		width: 100%;
		font-size: 14px;
	}
	button:enabled:hover,
	button[aria-pressed='true'] {
		background: var(--muted);
	}
	button[aria-pressed='true'] {
		border-color: var(--primary);
	}
	button.primary,
	button.primary:enabled:hover {
		background: var(--primary);
		color: var(--primary-foreground);
	}
	button:disabled {
		opacity: 0.5;
		cursor: default;
	}
	.lines {
		max-height: min(32vh, 260px);
		overflow-y: auto;
		padding: 3px;
	}
	.line + .line {
		margin-top: 3px;
	}
	.locate {
		text-align: start;
		flex: 1;
		border-color: transparent;
		line-height: 1.35;
	}
	.locate span {
		min-width: 0;
		overflow-wrap: anywhere;
		white-space: pre-wrap;
	}
	small {
		flex: none;
		font-variant-numeric: tabular-nums;
	}
	small.low {
		color: var(--destructive);
		font-weight: 650;
	}
	:focus-visible {
		outline: 2px solid var(--primary);
		outline-offset: 1px;
	}
</style>
