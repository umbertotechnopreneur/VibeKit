<script lang="ts">
	import { ScanText } from '@lucide/svelte';
	import { untrack } from 'svelte';
	import {
		type DocumentProfile,
		exportReading,
		fieldLabel,
		invoiceCheck,
		profiles,
		readDocument,
		type Reading,
		type ReadingFormat
	} from './document-reader';
	import type { Rect } from './precision';

	interface Props {
		source: HTMLCanvasElement;
		region: Rect | null;
		model: string;
		vision: boolean;
		busy: boolean;
		run: (label: string, work: (signal: AbortSignal) => Promise<void>) => Promise<void>;
		initialProfile?: DocumentProfile;
	}
	let { source, region, model, vision, busy, run, initialProfile = 'plain' }: Props = $props();
	let profile = $state<DocumentProfile>(untrack(() => initialProfile));
	let review = $state<Reading | null>(null);
	let original = $state('');
	let area = $state('');
	let tab = $state<'Text' | 'Fields' | 'Table'>('Text');
	let row = $state(0);
	let dirty = $state(false);
	let replacing = $state(false);
	const formats: ReadingFormat[] = ['txt', 'csv', 'json'];

	function clear() {
		review = null;
		original = '';
		area = '';
		dirty = false;
		replacing = false;
	}

	async function read() {
		if (!vision || busy) return;
		if (dirty && !replacing) {
			replacing = true;
			return;
		}
		replacing = false;
		const canvas = source;
		const box = region && { ...region };
		await run('Reading with the local vision model', async (signal) => {
			const result = await readDocument(canvas, box, profile, model, signal);
			signal.throwIfAborted();
			if (canvas !== source) return;
			original = result.transcript;
			area = box ? 'Selection at ' + box.x + ', ' + box.y : 'Whole page';
			tab = 'Text';
			row = 0;
			dirty = false;
			review = result;
		});
	}

	function save(format: ReadingFormat) {
		if (!review) return;
		const url = URL.createObjectURL(exportReading(review, format));
		const link = document.createElement('a');
		link.href = url;
		link.download = review.profile + '-review.' + format;
		link.click();
		setTimeout(() => URL.revokeObjectURL(url), 10000);
	}

	function changed() {
		dirty = true;
		replacing = false;
	}
</script>

<section class="reader" aria-label="Document reader">
	<label>
		Document profile
		<select bind:value={profile} disabled={busy}>
			{#each Object.entries(profiles) as [id, spec]}
				<option value={id}>{spec.label}</option>
			{/each}
		</select>
	</label>

	{#if !vision}
		<p>Choose a local vision model and its matching projector to read documents.</p>
	{:else}
		<p>
			{region
				? 'Only the selected area will be read.'
				: 'Drag over a paragraph or table for finer detail.'}
			Download your draft before changing tools or pages.
		</p>
	{/if}

	{#if replacing}
		<p role="alert">Reading again will replace your corrections. Download a copy to keep them.</p>
		<div class="actions">
			<button type="button" onclick={() => (replacing = false)}>Keep draft</button>
			<button type="button" class="primary" disabled={busy} onclick={read}>Replace draft</button>
		</div>
	{:else}
		<button type="button" class="primary" disabled={busy || !vision} onclick={read}>
			<ScanText size={16} />
			{region ? 'Read selection' : 'Read page'}
		</button>
	{/if}

	{#if review}
		{@const draft = review}
		{@const check = draft.profile === 'invoice' ? invoiceCheck(draft.fields) : ''}
		<div class="review">
			<strong>{profiles[draft.profile].label} · {area}</strong>
			<p>Check the draft against the image. Text, fields and table edits are independent.</p>
			{#if draft.profile === 'prescription' || draft.profile === 'report'}
				<p class="notice">
					Transcription only. Verify names, doses, signs and units with the original. Do not use
					this draft for medical decisions.
				</p>
			{/if}
			{#if draft.warnings.length}
				<div class="notice" role="status">
					<strong>Check these areas</strong>
					{#each draft.warnings as warning}
						<p>{warning}</p>
					{/each}
				</div>
			{/if}

			{#if draft.profile !== 'plain'}
				<div class="actions" role="group" aria-label="Review sections">
					<button type="button" aria-pressed={tab === 'Text'} onclick={() => (tab = 'Text')}
						>Text</button
					>
					<button type="button" aria-pressed={tab === 'Fields'} onclick={() => (tab = 'Fields')}
						>Fields</button
					>
					{#if draft.columns.length}
						<button type="button" aria-pressed={tab === 'Table'} onclick={() => (tab = 'Table')}
							>Table ({draft.rows.length})</button
						>
					{/if}
				</div>
			{/if}

			{#if tab === 'Text'}
				<label>
					Reviewed text
					<textarea
						bind:value={draft.transcript}
						disabled={busy}
						rows="7"
						spellcheck="false"
						autocomplete="off"
						oninput={changed}
					></textarea>
				</label>
				<details>
					<summary>Original transcript</summary>
					<textarea aria-label="Original transcript" value={original} rows="5" readonly></textarea>
				</details>
			{:else if tab === 'Fields'}
				{#if check}<p class="notice">{check}</p>{/if}
				{#each Object.keys(draft.fields) as key}
					<label>
						{fieldLabel(key)}
						<textarea
							bind:value={draft.fields[key]}
							disabled={busy}
							rows={['equations', 'captions', 'notes', 'findings', 'conclusion'].includes(key)
								? 4
								: 1}
							autocomplete="off"
							spellcheck="false"
							oninput={changed}
						></textarea>
					</label>
				{/each}
			{:else}
				{#if draft.rows.length}
					<div class="actions">
						<button type="button" disabled={!row} onclick={() => row--}>Previous</button>
						<span aria-live="polite">{row + 1} / {draft.rows.length}</span>
						<button type="button" disabled={row >= draft.rows.length - 1} onclick={() => row++}
							>Next</button
						>
					</div>
					{#each draft.columns as column, index}
						<label>
							{column}
							<textarea
								bind:value={draft.rows[row][index]}
								disabled={busy}
								rows="1"
								autocomplete="off"
								spellcheck="false"
								oninput={changed}
							></textarea>
						</label>
					{/each}
				{:else}
					<p>No rows detected. Add a row from the original if needed.</p>
				{/if}
				<div class="actions">
					<button
						type="button"
						disabled={busy}
						onclick={() => {
							draft.rows.push(draft.columns.map(() => ''));
							row = draft.rows.length - 1;
							changed();
						}}>Add row</button
					>
					<button
						type="button"
						disabled={busy || !draft.rows.length}
						onclick={() => {
							draft.rows.splice(row, 1);
							row = Math.max(0, Math.min(row, draft.rows.length - 1));
							changed();
						}}>Remove row</button
					>
				</div>
			{/if}

			<div class="actions" role="group" aria-label="Download review">
				{#each formats as format}
					<button type="button" disabled={busy} onclick={() => save(format)}
						>{format.toUpperCase()}</button
					>
				{/each}
			</div>
			<p>
				{draft.profile === 'plain'
					? 'TXT saves the reviewed text. CSV saves one line per row. JSON includes review notes.'
					: 'TXT saves the reviewed text. CSV saves fields and rows. JSON includes all three and review notes.'}
			</p>
			<button type="button" disabled={busy} onclick={clear}>Clear draft</button>
		</div>
	{/if}
</section>

<style>
	.reader,
	.review,
	label {
		display: flex;
		flex-direction: column;
		gap: 9px;
		min-width: 0;
		font-size: 13px;
		overflow-wrap: anywhere;
	}
	.reader {
		flex: none;
	}
	.review {
		padding-top: 12px;
		border-top: 1px solid var(--border);
	}
	label {
		gap: 4px;
		font-weight: 550;
	}
	button,
	select,
	textarea {
		border: 1px solid var(--border);
		padding: 7px 9px;
		border-radius: 9px;
		color: inherit;
		background: var(--background);
		min-width: 0;
		min-height: 35px;
	}
	select,
	textarea {
		width: 100%;
		font-size: 14px;
		font-weight: 400;
	}
	textarea {
		max-height: 40vh;
		resize: vertical;
		line-height: 1.4;
	}
	p {
		color: var(--muted-foreground);
		font-size: 12px;
		line-height: 1.45;
	}
	.notice {
		background: var(--muted);
		padding: 9px;
		border-radius: 8px;
		color: inherit;
		font-size: 12px;
	}
	.actions,
	button {
		display: flex;
		align-items: center;
		gap: 6px;
	}
	.actions button {
		flex: 1;
	}
	button {
		justify-content: center;
		font-weight: 550;
	}
	button,
	summary,
	select {
		cursor: pointer;
	}
	summary {
		margin-bottom: 5px;
	}
	button:enabled:hover {
		background: var(--muted);
	}
	button.primary,
	button.primary:enabled:hover,
	button[aria-pressed='true'] {
		background: var(--primary);
		color: var(--primary-foreground);
	}
	button:disabled {
		opacity: 0.5;
		cursor: default;
	}
	:focus-visible {
		outline: 2px solid var(--primary);
		outline-offset: 1px;
	}
</style>
