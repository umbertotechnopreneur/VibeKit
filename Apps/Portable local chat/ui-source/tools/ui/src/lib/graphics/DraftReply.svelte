<script lang="ts">
	import { onMount } from 'svelte';
	import { Download, Maximize2, MapPin, Paperclip, ScanText, X } from '@lucide/svelte';
	import { createDraft, type DraftRequest, type Point } from './draft-engine';
	import { renderDraft } from './draft-render';
	import { exportGraphic } from './files';
	import { readPickList, updatePickList, type PickList } from './pick-list';
	import { refineDraft, type Trial } from './draft-refine';
	import { levels, defaultQuality, type Quality } from './draft-quality';
	import { finish, record, report, track, type Phase } from './progress';
	import ReferenceImage from './ReferenceImage.svelte';
	import Waterfall from './Waterfall.svelte';

	interface Props {
		request: DraftRequest;
		file: File;
		model: string;
		vision: boolean;
		quality: Quality;
		chooseQuality: (level: Quality) => void;
		qualityError: boolean;
		onclose: () => void;
		onattach: (file: File) => void;
	}

	let { request, file, model, vision, quality, chooseQuality, qualityError, onclose, onattach }: Props = $props();
	let it = $derived(request.italian);
	let original = $state('');
	let point = $state<Point | null>(null);
	let picked = $state<Point | null>(null);
	let dialog: HTMLDialogElement;
	let view = $state<'point' | 'source' | 'result'>('source');
	let activity = $state<Phase[]>([]);
	let error = $state('');
	let job = $state<AbortController | null>(null);
	let source = $state.raw<PickList | null>(null);
	let ready = $state(false);
	let refine = $derived(quality.loops > 1);
	let previousQuality = $state.raw<Quality>(defaultQuality);
	let limit = $state<number>(1);
	let loop = $state(0);
	let reading = $state(0);
	let readLimit = $state(0);
	let trials = $state<Trial[]>([]);
	let deadline = $state(false);
	let loopText = $derived(loop ? (it ? 'Stampa ' : 'Print ') + loop + '/' + limit :
		reading ? (it ? 'Lettura ' : 'Read ') + reading + '/' + readLimit : '');
	function toggleRefine() {
		if (refine) previousQuality = quality;
		chooseQuality(refine ? levels[0] : previousQuality);
	}
	type Plan = Awaited<ReturnType<typeof createDraft>>;
	let result = $state.raw<{
		plan: Plan;
		url: string;
		file: File;
		styled: boolean;
		scan: boolean;
		page: boolean;
		notice: string;
		best?: Trial;
		reprint?: boolean;
	}>();
	let detail = $derived(result?.plan.draft);
	let title = $derived(it ? 'Bozza AI locale' : 'Local AI draft');

	function inspect(mode: typeof view) {
		picked = point;
		view = mode;
		if (!dialog.open) dialog.showModal();
	}

	function usePoint() {
		dialog.close();
		point = picked;
		void run();
	}

	async function run(reuse?: Plan, styled = true, scan = false, page = true) {
		if (job) return;
		error = '';
		if (!vision || !model) {
			error = it ? 'Seleziona un modello visivo locale e allega di nuovo il PNG.'
				: 'Select a local vision model and attach the PNG again.';
			return;
		}
		const ctrl = new AbortController();
		job = ctrl;
		const { signal } = ctrl;
		const profile = quality;
		const timeout = AbortSignal.timeout(profile.seconds * 1000);
		activity = [];
		loop = 0;
		reading = 0;
		trials = [];
		deadline = false;
		const release = track(signal, (...args) => record(activity, ...args));
		try {
			if (!reuse && result) {
				URL.revokeObjectURL(result.url);
				result = undefined;
			}
			const plan = reuse ?? await createDraft(file, request, point, model, signal, {
				limit: profile.loops, timeout, enabled: () => refine,
				onRead: (n, max) => { reading = n; readLimit = max; }
			});
			signal.throwIfAborted();
			const sheet = source && updatePickList(source, plan.draft);
			if (!reuse) scan = sheet ? !sheet.flat : plan.style.scan !== 'clean';
			let notice = '';
			if (page && plan.draft.kind === 'table' && !plan.draft.placement) {
				page = false;
				notice = it ? 'Posizione della tabella non confermata. Mostro solo la tabella.'
					: 'Table position not verified. Showing the extracted table only.';
			}
			const filename = (sheet && page ? 'distinta-' : 'document-') + plan.draft.kind + '.png';
			report(signal, page ? 'Preparing full page' : 'Reflowing document',
				sheet && page ? 'Warehouse print' : page ? 'Updating scan' : styled ? 'Estimated layout' : 'Standard layout');
			await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
			signal.throwIfAborted();
			if (page) {
				limit = profile.loops - Math.max(0, reading - 1);
				try {
					deadline = await refineDraft({
						sheet: sheet && { ...sheet, flat: !scan }, file, plan, model, it, signal,
						quality: profile, limit, timeout,
						enabled: () => refine,
						onStart: n => loop = n,
						onResult: (trial, best) => {
							trials.push(trial);
							if (!best) return;
							const output = new File([best], filename, {type: 'image/png'});
							const url = URL.createObjectURL(output);
							if (result) URL.revokeObjectURL(result.url);
							result = { plan, file: output, url, styled, scan, page: true, notice: '',
								best: trial, reprint: !!sheet };
						}
					});
					signal.throwIfAborted();
					report(signal, it ? 'Anteprima pronta' : 'Preview ready', (it ? 'Stampa ' : 'Print ') + result?.best?.loop, 1, 1);
					return;
				} catch (e) {
					signal.throwIfAborted();
					if (reuse || sheet || trials.length || !(e instanceof RangeError)) throw e;
					loop = 0;
					page = false;
					notice = it ? 'Spazio insufficiente sulla pagina. Mostro il documento reimpaginato.'
						: 'Insufficient space on the page. Showing the reflowed document.';
				}
			}
			const canvas = renderDraft(plan.draft, it, styled ? plan.style : null, scan);
			try {
				report(signal, 'Encoding PNG', canvas.width + ' × ' + canvas.height + ' px');
				const blob = await exportGraphic(canvas, 'png');
				signal.throwIfAborted();
				const output = new File([blob], filename, { type: 'image/png' });
				const url = URL.createObjectURL(output);
				if (result) URL.revokeObjectURL(result.url);
				result = { plan, file: output, url, styled, scan, page, notice };
				report(signal, 'Preview ready', (blob.size / 1024).toFixed(0) + ' KiB', 1, 1);
			} finally {
				canvas.width = canvas.height = 0;
			}
		} catch (e) {
			if (!signal.aborted)
				error = e instanceof Error && !(e instanceof TypeError)
					? e.message
					: (it ? 'Modello locale non raggiungibile.' : 'The local model is unavailable.');
		} finally {
			finish(activity, signal.aborted ? 'cancelled' : error ? 'failed' : undefined);
			release();
			job = null;
		}
	}

	onMount(() => {
		if (!file.size || file.size > 100 * 1024 * 1024 || !/^image\/(png|jpeg|webp)$/i.test(file.type)) {
			error = it ? 'Allega un PNG, JPEG o WebP fino a 100 MiB.' : 'Attach one PNG, JPEG or WebP up to 100 MiB.';
			return;
		}
		original = URL.createObjectURL(file);
		let disposed = false;
		void readPickList(file).catch(() => null).then(value => {
			if (disposed) return;
			source = value;
			ready = true;
			if (request.needsPoint) inspect('point');
			else void run();
		});
		return () => {
			disposed = true;
			job?.abort();
			dialog?.close();
			URL.revokeObjectURL(original);
			if (result) URL.revokeObjectURL(result.url);
		};
	});
</script>

<section class="reply" aria-label={title} lang={it ? 'it' : 'en'}>
	<header>
		<ScanText size={20} />
		<div><h2>{title}</h2><small>{model}</small></div>
		<button type="button" onclick={onclose} aria-label={it ? 'Torna alla chat' : 'Back to chat'}><X size={18} /></button>
	</header>
	<p class="bubble" dir="auto">{request.instruction}</p>
	{#if !result || result.best}
		<div class="refine">
			<label>
				<input type="checkbox" role="switch" checked={refine} onchange={toggleRefine} />
				{it ? 'Affina automaticamente' : 'Auto-refine'} · {quality.name}
			</label>
			<small>{refine
				? it ? 'Fino a ' + quality.loops + ' passate in ' + quality.seconds + ' s. Ogni rilettura usa una passata. Si ferma quando OCR e AI concordano.' : 'Up to ' + quality.loops + ' passes in ' + quality.seconds + ' s. Each retry uses one pass. Stops when OCR and AI agree.'
				: it ? 'Un solo tentativo con verifica.' : 'Single attempt with verification.'}</small>
			{#if qualityError}<small role="alert">{it ? 'Preferenza disponibile solo per questa sessione.' : 'Preference available only in this session.'}</small>{/if}
		</div>
	{/if}
	{#if result && detail}
		<div class="summary">
			<button type="button" class="thumbnail" aria-label={it ? 'Espandi anteprima' : 'Expand preview'} onclick={() => inspect('result')}>
				<img src={result.url} alt={it ? 'Documento elaborato' : 'Processed document'} /><Maximize2 size={16} />
			</button>
			<div class="change">
				{#if detail.kind === 'field'}
					<strong>{detail.label}</strong>
					<p>{detail.before} → {detail.after}</p>
					<p dir="auto">{detail.updatedLine}</p>
				{:else}
					<strong>{it ? 'Nuove righe' : 'New rows'} · {detail.additions.length}</strong>
					{#each detail.additions as row}
						<p>{#each row as value, i}{#if value}<span>{detail.columns[i]} {value} </span>{/if}{/each}</p>
					{/each}
				{/if}
				<div class="options">
					{#if result.reprint}
					<label><input type="checkbox" checked={result.scan} disabled={!!job}
						onchange={(e) => result && run(result.plan, true, e.currentTarget.checked)} />
						{it ? 'Difetti di scansione' : 'Scan effects'}</label>
					{:else if detail.kind === 'field' || detail.placement}
					<label><input type="checkbox" checked={result.page} disabled={!!job}
						onchange={(e) => result && run(result.plan, result.styled, result.scan, e.currentTarget.checked)} />
						{it ? 'Pagina intera' : 'Full page'}</label>
					{/if}
					{#if !result.page}
					<label><input type="checkbox" checked={result.styled} disabled={!!job}
						onchange={(e) => result && run(result.plan, e.currentTarget.checked, result.scan, false)} />
						{it ? 'Stile stimato' : 'Estimated style'}</label>
					<label><input type="checkbox" checked={result.scan} disabled={!!job}
						onchange={(e) => result && run(result.plan, result.styled, e.currentTarget.checked, false)} />
						{it ? 'Scansione simulata' : 'Simulated scan'}</label>
					{/if}
				</div>
			</div>
		</div>
		{#if result.notice}<p role="status">{result.notice}</p>{/if}
		{#if result.best}
			{@const best = result.best}
			{@const check = best.check}
			<div class="verification" class:uncertain={best.score < check.total * 2}>
				<b>{it ? 'Stampa scelta' : 'Selected print'} · {best.loop} · {best.size} px</b>
				<div>{it ? 'Riscontri' : 'Matches'} · {best.score}/{check.total * 2}
					{#if best.score === check.total * 2} · {it ? 'Tutti i campi confermati' : 'All fields matched'}{/if}
				</div>
				{#if deadline}<div>{it ? 'Tempo esaurito. Mostro il risultato migliore.' : 'Time limit reached. Showing the best result.'}</div>{/if}
				{#each [['OCR', check.ocr], ['AI', check.vision]] as entry}
					{#if !entry[1]}<div>{entry[0]} · {it ? 'Verifica incompleta' : 'Incomplete check'}</div>
					{:else if Array.isArray(entry[1]) && entry[1].length}
						<div>{entry[0]} · {it ? 'Da controllare' : 'Check'} · {entry[1].join(', ')}</div>
					{/if}
				{/each}
				{#if trials.length > 1}
					<details><summary>{it ? 'Confronta i tentativi' : 'Compare attempts'}</summary>
						{#each trials as trial}
							<div>{it ? 'Stampa' : 'Print'} {trial.loop} · {trial.size} px · {trial.score}/{2 * trial.check.total}</div>
						{/each}
					</details>
				{/if}
			</div>
		{/if}
		{#if result.reprint}
			<small>{it ? 'Distinta sintetica ristampata. Il PNG include i dati attuali della distinta.' : 'Reprinted sample. The PNG includes the current pick list data.'}</small>
		{:else}
			<small>{it
				? 'Controlla il testo e i dati personali prima di condividere il documento.'
				: 'Review the text and personal data before sharing the document.'}</small>
		{/if}
	{:else if ready && !job && !error}
		<p>{request.needsPoint && !point
			? (it ? 'Indica dove intervenire sulla pagina.' : 'Choose a reference point on the page.')
			: (it ? 'Elaborazione interrotta.' : 'Processing stopped.')}</p>
	{/if}
	{#if error}<p role="alert">{error}</p>{/if}
	{#if reading > 1 && (result || error)}
		<small>{it ? 'Tentativi di lettura' : 'Reading attempts'} · {reading}/{readLimit}</small>
	{/if}
	<Waterfall rows={activity} active={!!job} {title} loop={loopText} />
	<footer>
		{#if job}
			<button type="button" onclick={() => job?.abort()}>{result?.best
				? it ? 'Ferma e tieni il migliore' : 'Stop and keep best'
				: it ? 'Interrompi' : 'Stop'}</button>
		{:else if ready}
			<button type="button" onclick={onclose}>{it ? 'Torna al messaggio' : 'Back to prompt'}</button>
			{#if original}
				<button type="button" onclick={() => inspect('point')}><MapPin size={15} />{it ? 'Indica punto' : 'Pick point'}</button>
			{/if}
			{#if result}
				{#if result.best}
					<button type="button" onclick={() => result && run(result.plan, true, result.scan)}>{it ? 'Rielabora' : 'Run again'}</button>
				{/if}
				<button type="button" onclick={() => result && onattach(result.file)}><Paperclip size={15} />{it ? 'Allega bozza' : 'Attach draft'}</button>
				<a class="primary" href={result.url} download={result.file.name}><Download size={15} />PNG</a>
			{:else if original && (!request.needsPoint || point)}
				<button type="button" class="primary" onclick={() => run()}>{it ? 'Riprova' : 'Retry'}</button>
			{/if}
		{/if}
	</footer>
</section>

<dialog bind:this={dialog} aria-label={title} lang={it ? 'it' : 'en'}>
	<div class="panel">
		<header>
			{#if view === 'point'}
				<h2>{it ? 'Fai clic sulla riga interessata' : 'Click the target row'}</h2>
			{:else}
				<button type="button" aria-pressed={view === 'source'} onclick={() => inspect('source')}>{it ? 'Originale' : 'Original'}</button>
				<button type="button" aria-pressed={view === 'result'} onclick={() => inspect('result')}>
					{result?.reprint ? it ? 'Ristampa' : 'Reprint' : it ? 'Elaborato' : 'Processed'}
				</button>
			{/if}
			<button type="button" aria-label={it ? 'Chiudi' : 'Close'} onclick={() => dialog.close()}><X size={20} /></button>
		</header>
		{#if original}
			<ReferenceImage
				src={view === 'result' && result ? result.url : original}
				point={view === 'point' ? picked : null}
				italian={it}
				readOnly={view !== 'point'}
				onpick={(p) => picked = p}
			/>
		{/if}
		{#if view === 'point'}
			<footer>
				<p>{request.instruction}</p>
				<button type="button" class="primary" disabled={(!picked && request.needsPoint) || !!job} onclick={usePoint}>
					{it ? 'Genera bozza' : 'Create draft'}
				</button>
			</footer>
		{/if}
	</div>
</dialog>

<style>
	.reply, dialog {
		pointer-events: auto;
		color: var(--foreground);
		background: var(--background);
		border: 1px solid var(--border);
		font-size: 14px;
		line-height: 1.45;
		overflow-wrap: anywhere;
	}
	.reply {
		display: grid;
		grid-template-columns: minmax(0, 1fr);
		gap: 12px;
		margin: 0 auto;
		padding: 16px;
		max-width: 48rem;
		max-height: calc(100dvh - 108px);
		overflow: auto;
		border-radius: 20px;
		box-shadow: 0 6px 22px #0001;
	}
	header, footer, button, a, .options, label { display: flex; align-items: center; gap: 8px; }
	header div { min-width: 0; }
	header button:last-child { margin-left: auto; }
	h2, strong { font-size: 15px; font-weight: 650; }
	small { display: block; font-size: 12px; color: var(--muted-foreground); }
	.bubble { justify-self: end; padding: 9px 15px; border-radius: 15px 15px 3px 15px; background: var(--muted); }
	.summary { display: flex; align-items: center; gap: 18px; }
	.thumbnail { position: relative; flex: none; width: clamp(80px, 20vw, 160px); padding: 0; overflow: hidden; border: 1px solid var(--border); }
	.thumbnail img { width: 100%; height: 138px; object-fit: contain; background: var(--muted); }
	.thumbnail :global(svg) { position: absolute; right: 5px; bottom: 5px; background: var(--background); }
	.change { min-width: 0; display: grid; gap: 4px; }
	.change span { margin-right: 6px; }
	.options { flex-wrap: wrap; font-size: 13px; column-gap: 18px; margin-top: 6px; }
	.refine, .verification { display: grid; gap: 4px; font-size: 13px; }
	.refine label { font-weight: 600; }
	.refine input { appearance: none; width: 34px; height: 20px; border-radius: 12px; background: #747e87; padding: 3px; }
	.refine input:checked { background: #00756c; }
	.refine input::after { content: ''; display: block; width: 14px; height: 14px; background: white; border-radius: 50%; }
	.refine input:checked::after { transform: translateX(14px); }
	.verification { border-inline-start: 3px solid #108379; padding-inline-start: 10px; }
	.verification.uncertain { border-color: #cb8431; }
	summary { cursor: pointer; }
	label, button, a { cursor: pointer; }
	input { accent-color: #108379; }
	footer { flex-wrap: wrap; justify-content: flex-end; }
	button, a { padding: 8px 11px; font-size: 13px; font-weight: 550; border-radius: 9px; justify-content: center; }
	button:hover, button[aria-pressed='true'] { background: var(--muted); }
	.primary, .primary:hover { color: var(--primary-foreground); background: var(--primary); }
	button:disabled { opacity: .55; cursor: default; }
	button:focus-visible, a:focus-visible { outline: 2px solid var(--primary); outline-offset: 1px; }
	[role='alert'] { color: var(--destructive); }
	dialog { max-width: none; max-height: none; width: 100vw; height: 100dvh; padding: 0; margin: 0; border: 0; }
	.panel { display: grid; height: 100%; grid-template: auto minmax(0, 1fr) auto / minmax(0, 1fr); }
	.panel header, .panel footer { padding: 10px 16px; }
	.panel footer p { margin-right: auto; overflow: auto; max-height: 16dvh; }
	@media (max-width: 560px) {
		.reply { padding: 12px; }
		.summary { gap: 10px; }
		footer { gap: 3px; }
	}
</style>
