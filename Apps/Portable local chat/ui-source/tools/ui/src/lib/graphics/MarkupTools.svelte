<script lang="ts">
	import { untrack } from 'svelte';
	import {
		ArrowUpRight,
		Circle,
		Highlighter,
		RectangleHorizontal,
		Square,
		Stamp,
		StickyNote,
		Underline
	} from '@lucide/svelte';
	import { paintMarkup, type Markup, type MarkupKind } from './markup';
	import type { Rect } from './precision';

	interface Props {
		instruction?: string;
		source: HTMLCanvasElement;
		region: Rect | null;
		busy: boolean;
		onpreview: (canvas: HTMLCanvasElement | null) => void;
	}
	let { source, region, busy, onpreview, instruction = '' }: Props = $props();

	const tools = [
		{ id: 'redact', label: 'Redact', icon: RectangleHorizontal },
		{ id: 'highlight', label: 'Highlight', icon: Highlighter },
		{ id: 'underline', label: 'Underline', icon: Underline },
		{ id: 'box', label: 'Box', icon: Square },
		{ id: 'arrow', label: 'Arrow', icon: ArrowUpRight },
		{ id: 'marker', label: 'Number', icon: Circle },
		{ id: 'note', label: 'Note', icon: StickyNote },
		{ id: 'watermark', label: 'Watermark', icon: Stamp }
	] as const;
	const directions = [
		'Right',
		'Down right',
		'Down',
		'Down left',
		'Left',
		'Up left',
		'Up',
		'Up right'
	];
	function requestedTool(text: string): MarkupKind {
		if (/oscura|anonimizza|redact/i.test(text)) return 'redact';
		if (/freccia|arrow/i.test(text)) return 'arrow';
		if (/evidenzia|highlight/i.test(text)) return 'highlight';
		if (/riquadro|box/i.test(text)) return 'box';
		if (/sottolinea|underline/i.test(text)) return 'underline';
		if (/filigrana|watermark/i.test(text)) return 'watermark';
		if (/marcatore|marker/i.test(text)) return 'marker';
		if (/nota|note/i.test(text)) return 'note';
		return 'redact';
	}
	let kind = $state<MarkupKind>(untrack(() => requestedTool(instruction)));
	let color = $state('#cb2348');
	let highlight = $state('#ffde29');
	let opacity = $state(55);
	let lineWidth = $state(4);
	let direction = $state(7);
	let number = $state(1);
	let note = $state(untrack(() => instruction.match(/["“«]([^"”»]{1,250})["”»]/)?.[1] ?? ''));
	let watermark = $state<Markup['watermark']>('DRAFT');
	let error = $state('');
	let stroke = $derived(kind === 'underline' || kind === 'box' || kind === 'arrow');

	$effect(() => {
		let result: HTMLCanvasElement | null = null;
		let warning = '';
		if (region && !(kind === 'note' && !note.trim())) {
			if (kind === 'marker' && (!Number.isInteger(number) || number < 1 || number > 999)) {
				warning = 'Enter a whole number from 1 to 999.';
			} else {
				try {
					result = paintMarkup(source, region, {
						kind,
						color: kind === 'highlight' ? highlight : color,
						opacity,
						lineWidth,
						direction,
						number,
						note,
						watermark
					});
				} catch (e) {
					warning = e instanceof Error ? e.message : 'Unable to draw this annotation.';
				}
			}
		}
		error = warning;
		untrack(() => onpreview(result));
	});
</script>

<fieldset disabled={busy} aria-label="Document markup">
	<div class="tools">
		{#each tools as tool (tool.id)}
			<button
				type="button"
				data-testid={'markup-tool-' + tool.id}
				aria-pressed={kind === tool.id}
				onclick={() => (kind = tool.id)}
			>
				<tool.icon size={16} aria-hidden="true" />{tool.label}
			</button>
		{/each}
	</div>
	{#if kind === 'redact'}
		<p>
			Cover all sensitive text, including its edges. The exported copy replaces every selected pixel
			with opaque black. The original stays unchanged.
		</p>
	{:else if kind === 'note'}
		<label
			>Note text
			<textarea rows="3" maxlength="300" placeholder="Add a visible comment…" bind:value={note}
			></textarea>
		</label>
	{:else if kind === 'watermark'}
		<label
			>Watermark label
			<select bind:value={watermark}>
				<option>DRAFT</option>
				<option>COPY</option>
				<option>REVIEW</option>
			</select>
		</label>
	{:else}
		<div class="properties">
			<label
				>Color
				{#if kind === 'highlight'}
					<input type="color" aria-label="Annotation color" bind:value={highlight} />
				{:else}
					<input type="color" aria-label="Annotation color" bind:value={color} />
				{/if}
			</label>
			{#if kind === 'highlight'}
				<label>
					<span>Highlight opacity <output>{opacity}%</output></span>
					<input
						type="range"
						min="10"
						max="85"
						step="5"
						aria-label="Highlight opacity"
						bind:value={opacity}
					/>
				</label>
			{:else if stroke}
				<label>
					<span>Line width <output>{lineWidth} px</output></span>
					<input type="range" min="1" max="32" aria-label="Line width" bind:value={lineWidth} />
				</label>
			{:else}
				<label
					>Marker number
					<input type="number" min="1" max="999" step="1" bind:value={number} />
				</label>
			{/if}
		</div>
		{#if kind === 'arrow'}
			<label
				>Arrow direction
				<select bind:value={direction}>
					{#each directions as name, i}
						<option value={i}>{name}</option>
					{/each}
				</select>
			</label>
		{/if}
	{/if}
	{#if error}
		<p role="alert">{error}</p>
	{:else if !region}
		<p>Drag on the image to select the area to mark.</p>
	{/if}
</fieldset>

<style>
	fieldset,
	label {
		display: grid;
		gap: 12px;
		border: 0;
		padding: 0;
		min-width: 0;
	}
	.tools,
	.properties {
		display: grid;
		grid-template-columns: repeat(2, minmax(0, 1fr));
		gap: 6px;
	}
	.properties {
		grid-template-columns: 48px minmax(0, 1fr);
		gap: 14px;
	}
	button,
	input:not([type='range']),
	textarea,
	select {
		background: var(--background);
		color: inherit;
		border: 1px solid var(--border);
		border-radius: 9px;
		padding: 7px 10px;
		min-height: 36px;
		font-size: 14px;
		font-weight: 400;
	}
	button {
		display: flex;
		align-items: center;
		gap: 8px;
		cursor: pointer;
	}
	button,
	label {
		font-size: 13px;
		font-weight: 550;
	}
	button:enabled:hover {
		background: var(--muted);
	}
	button[aria-pressed='true'],
	button[aria-pressed='true']:enabled:hover {
		background: var(--foreground);
		color: var(--background);
	}
	label {
		gap: 5px;
	}
	input,
	select,
	textarea {
		width: 100%;
		min-width: 0;
	}
	input[type='color'] {
		padding: 3px;
		cursor: pointer;
	}
	input[type='range'] {
		height: 36px;
		accent-color: var(--foreground);
	}
	span {
		display: flex;
		justify-content: space-between;
	}
	output {
		font-variant-numeric: tabular-nums;
	}
	textarea {
		resize: vertical;
		min-height: 64px;
		max-height: 25vh;
	}
	p {
		font-size: 12px;
		line-height: 1.5;
		color: var(--muted-foreground);
	}
	[role='alert'] {
		color: var(--destructive);
	}
	fieldset:disabled {
		opacity: 0.55;
	}
	button:disabled {
		cursor: default;
	}
	:focus-visible {
		outline: 2px solid #3993ff;
		outline-offset: 2px;
	}
</style>
