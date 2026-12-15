<script lang="ts">
	import { untrack } from 'svelte';
	import { StreamConnectionState } from '$lib/enums';
	import Waterfall from '$lib/graphics/Waterfall.svelte';
	import { finish, record, type Phase } from '$lib/graphics/progress';
	import { chatStore } from '$lib/stores';
	import type { DatabaseMessage, ModelLoadProgress } from '$lib/types';
	import { modelLoadStageLabel } from '$lib/utils/progress';

	let {
		active,
		message,
		modelLoadProgress
	}: {
		active: boolean;
		message: DatabaseMessage;
		modelLoadProgress: ModelLoadProgress | null;
	} = $props();

	// One timeline per mounted answer. Keep only phase timings and token counts.
	let rows = $state<Phase[]>([]);

	function generated(tokens?: number, rate?: number) {
		if (!tokens || tokens <= 0) return undefined;
		const count = `${tokens.toLocaleString()} tokens generated`;
		return rate && rate > 0 && Number.isFinite(rate) ? `${count} · ${rate.toFixed(1)} tokens/s` : count;
	}

	function currentPhase(): Omit<Phase, 'start'> {
		const stream = chatStore.chatStreamingStates.get(message.convId);
		if (stream?.messageId === message.id && stream.imageProgress) return stream.imageProgress;
		if (chatStore.streamConnectionState === StreamConnectionState.RESUMING) {
			return { label: 'Reconnecting' };
		}
		const state = chatStore.processing.getState(message.convId);
		const prompt = state?.promptProgress;
		// Prompt progress may be the last server event until the final timings
		// packet. Actual output takes priority even without per-token metrics.
		const response = stream?.response;
		if (chatStore.isReasoning || response) {
			return {
				label: chatStore.isReasoning ? 'Reasoning' : 'Writing response',
				detail: generated(state?.tokensDecoded, state?.tokensPerSecond)
			};
		}
		if (prompt && !state?.tokensDecoded) {
			const cached = prompt.cache || 0;
			const total = prompt.total - cached;
			const done = prompt.processed - cached;
			const detail = cached ? `Prompt tokens · ${cached.toLocaleString()} cached` : 'Prompt tokens';
			if (total > 0 && done >= 0 && done <= total) {
				return { label: 'Reading prompt', detail, done, total };
			}
			if (total === 0 && cached > 0) return { label: 'Using cached prompt', detail };
			return { label: 'Reading prompt', detail };
		}
		if (modelLoadProgress) {
			const label = modelLoadStageLabel(modelLoadProgress.current) || 'Loading model';
			const fraction = modelLoadProgress.value;
			if (Number.isFinite(fraction) && fraction >= 0 && fraction <= 1) {
				return { label, done: Math.floor(fraction * 100), total: 100 };
			}
			return { label };
		}
		return { label: 'Waiting for model' };
	}

	$effect(() => {
		const phase = active ? currentPhase() : null;
		const imageState = message.imageEdit;
		// The shared helpers update the array in place. Only engine events should
		// trigger recording, never the timeline's own writes or animation timer.
		untrack(() => {
			const last = rows.at(-1);
			if (phase) {
				if (last?.end !== undefined) rows = [];
				record(rows, phase.label, phase.detail, phase.done, phase.total);
				return;
			}
			if (!last) return;
			if (imageState === 'failed' || imageState === 'cancelled') {
				finish(rows, imageState);
				last.status = imageState;
				return;
			}
			if (last.end !== undefined) return;
			if (last.label === 'Writing response' || last.label === 'Reasoning') {
				const tokens = message.timings?.predicted_n;
				const ms = message.timings?.predicted_ms;
				const rate = tokens && ms ? (1000 * tokens) / ms : undefined;
				last.detail = generated(tokens, rate) ?? last.detail;
			}
			const failed = chatStore.streamConnectionState === StreamConnectionState.LOST ||
				!!chatStore.errorDialogState;
			finish(rows, failed ? 'failed' : undefined);
		});
	});
</script>

{#if rows.length}
	<div class="mt-4 w-full max-w-3xl" data-testid="chat-response-progress">
		<Waterfall {rows} {active} title="Response activity" />
	</div>
{/if}
