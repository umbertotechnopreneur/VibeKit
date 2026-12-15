<script lang="ts">
	import { Server } from '@lucide/svelte';
	import { page } from '$app/state';
	import * as Dialog from '$lib/components/ui/dialog';
	import { PORTABLE_BACKEND_PREFIX } from '$lib/constants/backend.constants';
	import { modelsStore, serverStore } from '$lib/stores';

	let { open = $bindable(false) }: { open?: boolean } = $props();
	const props = $derived(serverStore.error ? null : serverStore.props);
	const launcherSettings = $derived(props?.ui_settings ?? props?.webui_settings);
	const contextSize = $derived(props ? serverStore.contextSize : null);
	const settings = $derived([
		{ label: 'Engine', value: props && 'llama.cpp' },
		{ label: 'Backend', value: launcherSettings?.[`${PORTABLE_BACKEND_PREFIX}runtime`] },
		{ label: 'API address', value: `${page.url.origin}/v1` },
		{ label: 'API model', value: props && modelsStore.singleModelName },
		{ label: 'Model file', value: props?.model_path?.split(/[\\/]/).pop() },
		{ label: 'Context', value: contextSize && `${contextSize.toLocaleString()} tokens` },
		{ label: 'GPU layers', value: launcherSettings?.[`${PORTABLE_BACKEND_PREFIX}gpuLayers`] },
		{ label: 'KV cache', value: launcherSettings?.[`${PORTABLE_BACKEND_PREFIX}cacheType`] },
		{ label: 'Model memory', value: launcherSettings?.[`${PORTABLE_BACKEND_PREFIX}modelMemory`] }
	]);
</script>

<Dialog.Root bind:open>
	<Dialog.Content class="max-h-[calc(100dvh-2rem)] max-w-lg overflow-y-auto">
		<Dialog.Header>
			<Dialog.Title class="flex items-center gap-2 pr-8">
				<Server class="size-5 shrink-0" />
				Backend configuration
			</Dialog.Title>
			<Dialog.Description>
				To make changes, open Settings in the launcher and restart the server.
			</Dialog.Description>
		</Dialog.Header>

		{#if !props}
			<p class="text-sm text-muted-foreground" role="status">
				{serverStore.loading ? 'Loading server configuration…' : 'Server configuration unavailable.'}
			</p>
		{/if}
		<dl class="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-2 text-sm">
			{#each settings as { label, value } (label)}
				{#if typeof value === 'string' && value}
					<dt class="text-muted-foreground">{label}</dt>
					<dd class="break-all">{value}</dd>
				{/if}
			{/each}
		</dl>
	</Dialog.Content>
</Dialog.Root>
