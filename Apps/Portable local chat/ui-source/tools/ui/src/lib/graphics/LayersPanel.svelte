<script lang="ts">
	import { Eye, EyeOff, Trash2, ArrowUp, ArrowDown, Save } from '@lucide/svelte';
	import type { Layer } from './layers';
	import { fontFamilies, type TextStyle } from './precision';
	let {
		layers,
		onchange,
		onsave,
		busy
	}: {
		layers: Layer[];
		onchange: (next: Layer[], merge?: boolean) => void;
		onsave: () => void;
		busy: boolean;
	} = $props();
	let active = $state<number | null>(null);
	let index = $derived(Math.min(active ?? layers.length - 1, layers.length - 1));
	let selected = $derived(layers[index]);
	function edit(patch: Partial<Layer>, at = index, merge = false) {
		onchange(
			layers.map((l, i) => (i === at ? { ...l, ...patch } : l)),
			merge
		);
	}
	function format(patch: Partial<TextStyle>) {
		if (selected?.style) edit({ style: { ...selected.style, ...patch } }, index, true);
	}
	function move(step: number) {
		const target = index + step;
		const next = [...layers];
		[next[index], next[target]] = [next[target], next[index]];
		onchange(next);
		active = target;
	}
</script>

<div class="document-tools">
	<button class="primary" onclick={onsave} disabled={busy}><Save size={15} />Save project</button>
	<p>
		<strong>Private working file.</strong> Includes the unedited original, hidden layers and covered data.
		Share the flattened PNG after reviewing it.
	</p>
	{#if layers.length}
		<div class="stack">
			{#each layers as _, i}
				{@const pos = layers.length - 1 - i}
				{@const layer = layers[pos]}
				<div class="line">
					<button
						aria-label={(layer.visible ? 'Hide ' : 'Show ') + layer.name}
						onclick={() => edit({ visible: !layer.visible }, pos)}
						>{#if layer.visible}<Eye size={16} />{:else}<EyeOff size={16} />{/if}</button
					>
					<button class="name" aria-pressed={index === pos} onclick={() => (active = pos)}
						>{layer.name}</button
					>
				</div>
			{/each}
			<p>Original · locked</p>
		</div>
		{#if selected}
			<label
				>Layer name<input
					type="text"
					maxlength="80"
					value={selected.name}
					onchange={(e) => edit({ name: e.currentTarget.value.trim() || 'Layer' })}
				/></label
			>
			<div class="pair">
				<button
					aria-label="Move layer up"
					disabled={index === layers.length - 1}
					onclick={() => move(1)}><ArrowUp size={15} /> Up</button
				>
				<button aria-label="Move layer down" disabled={!index} onclick={() => move(-1)}
					><ArrowDown size={15} /> Down</button
				>
				<button
					aria-label="Delete layer"
					onclick={() => {
						onchange(layers.filter((_, i) => i !== index));
						active = null;
					}}><Trash2 size={15} /></button
				>
			</div>
			{#if selected.full}
				<p>This scan covers the page. Hide it to see earlier layers.</p>
			{:else}
				<label
					>Opacity · {selected.opacity}%<input
						type="range"
						min="0"
						max="100"
						value={selected.opacity}
						oninput={(e) => edit({ opacity: e.currentTarget.valueAsNumber }, index, true)}
					/></label
				>
				<div class="pair">
					{#each ['x', 'y'] as axis}
						<label
							>{axis.toUpperCase()}<input
								type="number"
								min="0"
								max="8192"
								value={axis === 'x' ? selected.box.x : selected.box.y}
								onchange={(e) => {
									if (e.currentTarget.validity.valid && e.currentTarget.value)
										edit({ box: { ...selected.box, [axis]: e.currentTarget.valueAsNumber } });
								}}
							/></label
						>
					{/each}
				</div>
			{/if}
			{#if selected.style}
				<label
					>Layer text<input
						type="text"
						maxlength="500"
						value={selected.text}
						oninput={(e) => edit({ text: e.currentTarget.value }, index, true)}
					/></label
				>
				<div class="pair">
					<select
						aria-label="Layer font"
						value={selected.style.family}
						style:font-family={selected.style.family}
						onchange={(e) => format({ family: e.currentTarget.value })}
					>
						{#each fontFamilies as family}<option value={family} style:font-family={family}
								>{family}</option
							>{/each}
					</select>
					<input
						aria-label="Layer font size"
						type="number"
						min="1"
						max="8192"
						value={selected.style.size}
						onchange={(e) => {
							if (e.currentTarget.validity.valid && e.currentTarget.value)
								format({ size: e.currentTarget.valueAsNumber });
						}}
					/>
					<input
						aria-label="Layer text color"
						type="color"
						value={selected.style.color}
						oninput={(e) => format({ color: e.currentTarget.value })}
					/>
				</div>
				<div class="pair">
					<button
						aria-pressed={selected.style.bold}
						onclick={() => format({ bold: !selected.style!.bold })}><b>B</b></button
					>
					<button
						aria-pressed={selected.style.italic}
						onclick={() => format({ italic: !selected.style!.italic })}><i>I</i></button
					>
					<select
						aria-label="Layer alignment"
						value={selected.style.align}
						onchange={(e) => format({ align: e.currentTarget.value as TextStyle['align'] })}
						><option value="left">Left</option><option value="center">Center</option><option
							value="right">Right</option
						></select
					>
				</div>
			{/if}
		{/if}
	{:else}
		<p>Use Keep edit to add a layer. Reopen a .pngstudio file with Open file.</p>
	{/if}
</div>

<style>
	.stack {
		max-height: 168px;
		overflow: auto;
		display: flex;
		flex-direction: column;
		gap: 5px;
	}
	.line {
		display: flex;
		gap: 4px;
	}
	.name {
		flex: 1;
		min-width: 0;
		justify-content: start !important;
		overflow: hidden;
		white-space: nowrap;
	}
</style>
