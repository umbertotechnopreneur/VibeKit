<script lang="ts">
	import { Download, ImagePlus, SlidersHorizontal, X } from '@lucide/svelte';
	import { getContext } from 'svelte';
	import type { ImageRecipe } from '$lib/types/chat';
	import { imageComposerKey, type ImageComposer } from './image-composer';
	import type { DatabaseMessageExtraImageFile } from '$lib/types';
	import ReferenceImage from './ReferenceImage.svelte';

	let { image, description, recipe }: {
		image: DatabaseMessageExtraImageFile; description: string; recipe?: ImageRecipe
	} = $props();
	const composer = getContext<ImageComposer | undefined>(imageComposerKey);
	let viewer = $state<HTMLDialogElement>();
	let expanded = $state(false);
	const italian = $derived(image.name === 'immagine.png');
</script>

{#if /^data:image\/png;base64,/i.test(image.base64Url)}
	<button type="button" class="preview" onclick={() => { expanded = true; viewer?.showModal(); }}
		aria-label={italian ? 'Ingrandisci immagine' : 'Expand image'}>
		<img loading="lazy" src={image.base64Url} alt={description} />
	</button>
	<div class="flex flex-wrap items-center gap-x-5 gap-y-1 py-2 text-sm">
		<a class="inline-flex items-center gap-2 hover:underline" href={image.base64Url} download={image.name}>
			<Download size={16} />{italian ? 'Scarica PNG' : 'Download PNG'}
		</a>
		{#if composer}
			<button type="button" class="inline-flex items-center gap-2 hover:underline" onclick={() => composer.attach(image)}>
				<ImagePlus size={16} />{italian ? 'Usa come riferimento' : 'Use as reference'}
			</button>
			{#if recipe}
				<button type="button" class="inline-flex items-center gap-2 hover:underline" onclick={() => recipe && composer.reuse(recipe)}>
					<SlidersHorizontal size={16} />{italian ? 'Riusa impostazioni' : 'Reuse settings'}
				</button>
			{/if}
		{/if}
	</div>
	{#if recipe}
		<details class="mb-2 max-w-xl text-xs leading-5 text-muted-foreground">
			<summary class="cursor-pointer tabular-nums">
				{recipe.modelId.toUpperCase()} · {recipe.width} × {recipe.height} · Seed {recipe.seed}
				{#if recipe.strength !== undefined} · {Math.round(recipe.strength * 100)}%{/if}
			</summary>
			<p>{recipe.sampler} · {recipe.steps} {italian ? 'passaggi' : 'steps'} · CFG {recipe.cfg}</p>
			{#if recipe.backend}
				<p>{recipe.backend.toUpperCase()}
					{#if recipe.maxVramGiB} · {recipe.maxVramGiB} GiB VRAM {italian ? 'per i pesi' : 'for weights'}{/if}
					{#if recipe.memoryNote} · {recipe.memoryNote}{/if}
				</p>
			{/if}
			{#if recipe.renderWidth && recipe.renderHeight && (recipe.renderWidth !== recipe.width || recipe.renderHeight !== recipe.height)}
				<p>SDXL · {recipe.renderWidth} × {recipe.renderHeight}</p>
			{/if}
			<p class="break-words">{recipe.prompt}</p>
		</details>
	{/if}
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
