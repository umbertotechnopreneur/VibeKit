<script lang="ts">
	import { Download, X } from '@lucide/svelte';
	import type { DatabaseMessageExtraImageFile } from '$lib/types';
	import ReferenceImage from './ReferenceImage.svelte';

	let { image, description }: { image: DatabaseMessageExtraImageFile; description: string } = $props();
	let viewer = $state<HTMLDialogElement>();
	let expanded = $state(false);
	const italian = $derived(image.name === 'immagine.png');
</script>

{#if /^data:image\/png;base64,/i.test(image.base64Url)}
	<button type="button" class="preview" onclick={() => { expanded = true; viewer?.showModal(); }}
		aria-label={italian ? 'Ingrandisci immagine' : 'Expand image'}>
		<img loading="lazy" src={image.base64Url} alt={description} />
	</button>
	<a class="inline-flex items-center gap-2 py-2 text-sm hover:underline" href={image.base64Url} download={image.name}>
		<Download size={16} />{italian ? 'Scarica PNG' : 'Download PNG'}
	</a>
	<dialog bind:this={viewer} aria-label={description} onclose={() => expanded = false}>
		{#if expanded}
			<ReferenceImage src={image.base64Url} point={null} {italian} readOnly onpick={() => {}} />
		{/if}
		<button type="button" class="close" aria-label={italian ? 'Chiudi' : 'Close'} onclick={() => viewer?.close()}>
			<X size={20} />
		</button>
	</dialog>
{/if}

<style>
	.preview { display: block; max-width: 100%; cursor: zoom-in; }
	.preview img { display: block; max-width: 100%; max-height: 58dvh; object-fit: contain; border-radius: 10px; }
	dialog {
		background: var(--background); color: var(--foreground);
		width: 100vw; max-width: none; height: 100dvh; max-height: none;
		margin: 0; border: 0; padding: 0;
	}
	dialog[open] { display: flex; }
	.close {
		position: absolute; right: 1rem; top: 1rem; padding: 10px; cursor: pointer;
		border: 1px solid var(--border); background: var(--background); border-radius: 50%;
	}
</style>
