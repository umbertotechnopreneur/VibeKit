<script lang="ts">
	import { ChevronRight, Check, Activity, CircleAlert } from '@lucide/svelte';
	import type { Phase } from './progress';
	let {
		rows,
		active,
		title = 'Activity',
		detail = '',
		loop = ''
	}: { rows: Phase[]; active: boolean; title?: string; detail?: string; loop?: string } = $props();
	let manual = $state<boolean | null>(null);
	let open = $derived(manual ?? active);
	let log = $state<HTMLDivElement>();
	let follow = true;
	$effect(() => {
		const el = log;
		const count = rows.length;
		if (!el || !active || !count) return;
		if (follow) el.scrollTop = el.scrollHeight;
	});
	let now = $state(performance.now());
	let last = $derived(rows[rows.length - 1]);
	let origin = $derived(rows[0]?.start ?? 0);
	let total = $derived(Math.max(0.01, (last?.end ?? now) - origin));
	let phaseState = $derived(last?.status ?? (active ? 'running' : 'done'));
	let timed = $derived(rows.filter((row) => row.end !== undefined).length);
	$effect(() => {
		if (!active) return;
		now = performance.now();
		const id = setInterval(() => (now = performance.now()), 160);
		return () => clearInterval(id);
	});
	function duration(ms: number) {
		if (ms < 1) return '<1 ms';
		if (ms < 1000) return Math.round(ms) + ' ms';
		if (ms >= 60000) return Math.floor(ms / 60000) + 'm ' + Math.floor((ms / 1000) % 60) + 's';
		return (ms / 1000).toFixed(ms < 10000 ? 2 : 1) + ' s';
	}
	function percent(row: Phase) {
		if (
			row.done === undefined ||
			!row.total ||
			row.total <= 0 ||
			!Number.isFinite(row.done / row.total)
		)
			return null;
		return Math.floor(100 * Math.max(0, Math.min(1, row.done / row.total)));
	}
</script>

{#if last}
	<section class="water" class:live={active} data-testid="phase-waterfall" aria-label={title}>
		<button
			type="button"
			aria-expanded={open}
			onclick={() => (manual = !open)}
			aria-label={open ? 'Collapse progress' : 'Expand progress'}
		>
			<span class:turned={open}><ChevronRight size={14} /></span>
			{#if active}<Activity size={14} />{:else if last.status}<CircleAlert size={14} />{:else}<Check
					size={14}
				/>{/if}
			{#if loop}<b class="loop" aria-live="polite">{loop}</b>{/if}
			<strong {title}>{active ? last.label : title}</strong>
			{#if active && percent(last) !== null}<b>{percent(last)}%</b>{:else}<span
					>{active ? 'Step ' + rows.length : phaseState === 'done' ? timed + ' steps' : phaseState}</span
				>{/if}
			<time>{duration(total)}</time>
		</button>
		{#if active}
			<div class="meter" class:indefinite={percent(last) === null}>
				<i style:width={percent(last) === null ? '28%' : percent(last) + '%'}></i>
			</div>
		{/if}
		{#if open}
			<div
				class="log"
				bind:this={log}
				onscroll={(e) => {
					const el = e.currentTarget;
					follow = el.scrollHeight - el.scrollTop - el.clientHeight < 20;
				}}
			>
				<div class="summary">
					{title} · {timed}/{rows.length} phases ended{detail ? ' · ' + detail : ''}
				</div>
				{#each rows as row, i}
					{@const ms = Math.max(0, (row.end ?? now) - row.start)}
					{@const start = Math.max(0, row.start - origin)}
					{@const pc = percent(row)}
					<div class="event" class:current={!row.end && active} class:issue={!!row.status}>
						<div class="line">
							<span>{i + 1}. {row.label}{row.status ? ' · ' + row.status : ''}</span><time
								>{duration(ms)}</time
							>
						</div>
						<div class="axis">
							<span>{start < 1 ? '+0' : '+' + duration(start)}</span>
							<div class="lane">
								<i
									style:left={Math.min(100, (100 * start) / total) + '%'}
									style:width={Math.min(100, (100 * ms) / total) + '%'}
								></i>
							</div>
						</div>
						{#if row.detail || pc !== null}<div class="more">
								{row.detail ?? ''}
								{pc === null ? '' : row.done + ' / ' + row.total + ' · ' + pc + '%'}
							</div>{/if}
					</div>
				{/each}
			</div>
		{/if}
	</section>
{/if}

<style>
	.water {
		position: relative;
		width: 100%;
		color: var(--foreground);
		background: var(--background);
		border: 1px solid var(--border);
		border-radius: 11px;
		overflow: hidden;
		font-size: 12px;
		line-height: 1.35;
		pointer-events: auto;
		--accent-step: #108379;
		min-width: 0;
	}
	.water button {
		display: flex;
		align-items: center;
		width: 100%;
		gap: 7px;
		padding: 9px 12px;
		text-align: left;
		cursor: pointer;
		min-height: 35px;
		color: inherit;
		font-size: 12px;
	}
	button strong {
		flex: 1;
		min-width: 0;
		overflow: hidden;
		white-space: nowrap;
		text-overflow: ellipsis;
		font-weight: 600;
	}
	.loop {
		flex: none;
		padding: 2px 7px;
		border-radius: 6px;
		background: color-mix(in srgb, var(--accent-step) 18%, transparent);
		white-space: nowrap;
	}
	button:focus-visible {
		outline: 2px solid var(--primary);
		outline-offset: -3px;
	}
	button:hover {
		background: var(--muted);
	}
	button span {
		color: var(--muted-foreground);
	}
	.turned {
		transform: rotate(90deg);
	}
	time,
	.line,
	.axis,
	.more,
	button b {
		font-variant-numeric: tabular-nums;
	}
	time {
		white-space: nowrap;
		font-weight: 550;
	}
	.meter,
	.lane {
		background: var(--muted);
		position: relative;
		height: 3px;
		overflow: hidden;
	}
	i {
		position: absolute;
		top: 0;
		height: 100%;
		background: var(--accent-step);
		border-radius: 6px;
		min-width: 2px;
	}
	.meter.indefinite i {
		animation: flow 1.7s ease-in-out infinite alternate;
	}
	@keyframes flow {
		from {
			left: 0;
		}
		to {
			left: 72%;
		}
	}
	@media (prefers-reduced-motion: reduce) {
		.meter.indefinite i {
			animation: none;
			width: 100% !important;
			opacity: 0.4;
		}
	}
	.log {
		overflow: auto;
		max-height: min(225px, 26vh);
		padding: 7px 12px 10px;
		display: flex;
		flex-direction: column;
		gap: 7px;
		overscroll-behavior: contain;
	}
	.line,
	.axis {
		display: flex;
		justify-content: space-between;
		gap: 6px;
		align-items: center;
	}
	.summary,
	.more,
	.axis {
		font-size: 11px;
		color: var(--muted-foreground);
		overflow-wrap: anywhere;
	}
	.summary {
		padding-bottom: 5px;
		border-bottom: 1px solid var(--border);
	}
	.event {
		flex-shrink: 0;
	}
	.axis span {
		width: 54px;
		white-space: nowrap;
	}
	.lane {
		height: 5px;
		flex: 1;
		border-radius: 6px;
		background: repeating-linear-gradient(90deg, var(--border) 0 1px, var(--muted) 1px 25%);
	}
	.lane i {
		opacity: 0.72;
	}
	.current .lane i {
		opacity: 1;
	}
	.current .line {
		font-weight: 600;
	}
	.issue .lane i {
		background: var(--destructive);
	}
</style>
