<script lang="ts">
	import { serverStore } from '$lib/stores';

	interface Props {
		isEmpty: boolean;
		hasVision: boolean;
	}

	let { isEmpty = false, hasVision = false }: Props = $props();
</script>

<div
	class={[
		'pointer-events-none mb-4 hidden px-4 text-center text-balance',
		isEmpty && 'mb-[calc(50dvh-8rem)] md:mb-8 pointer-events-auto block!'
	]}
>
	<p class="mb-2 text-xs font-semibold tracking-widest uppercase text-primary">Portable local chat</p>
	<h1 class="mb-2 text-2xl font-semibold tracking-tight md:text-3xl">What would you like to work on?</h1>

	<p class="text-muted-foreground md:text-lg">
		{serverStore.props?.modalities?.audio ? 'Record audio, type a message' : 'Type a message'} or add a file to get started.
	</p>
	<p class="mx-auto mt-3 max-w-xl text-sm text-muted-foreground">
		Use the plus button to attach text or a PDF.
		{#if hasVision}
			This model also supports images.
		{:else}
			Images require a vision model with its matching projector.
		{/if}
	</p>
	<p class="mt-2 text-xs text-muted-foreground">Conversation history is stored in this browser.</p>
</div>
