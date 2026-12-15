<script lang="ts">
	import { Button } from '$lib/components/ui/button';
	import type { ImageAspect, ImageGenerationOptions } from '$lib/types/chat';

	interface Props {
		aspect: ImageAspect;
		maxSide: 'auto' | NonNullable<ImageGenerationOptions['maxSide']>;
		seed: string;
		strength: number;
		disabled: boolean;
		hasReference: boolean;
		invalidSeed: boolean;
	}

	let {
		aspect = $bindable(),
		maxSide = $bindable(),
		seed = $bindable(),
		strength = $bindable(),
		disabled,
		hasReference,
		invalidSeed
	}: Props = $props();

	const formats: ImageAspect[] = ['auto', '1:1', '16:9', '9:16', '4:3', '3:4'];
	const presets = [
		{ label: 'Light retouch', percent: 30 },
		{ label: 'Restyle', percent: 55 },
		{ label: 'Reimagine', percent: 78 }
	];
	const fieldClass =
		'h-8 rounded-lg border border-input bg-background px-2 text-xs text-foreground focus-visible:outline-2 focus-visible:outline-ring';
	const seedErrorId = $props.id();
</script>

<fieldset class="min-w-0 space-y-1.5 px-5 py-2 text-xs text-muted-foreground disabled:opacity-60" {disabled}>
	<legend class="sr-only">Image settings</legend>
	<div class="flex flex-wrap items-center gap-x-4 gap-y-1.5">
		<label class="flex items-center gap-2">
			Format
			<select class={fieldClass} bind:value={aspect}>
				{#each formats as format}
					<option value={format}>{format === 'auto' ? 'Auto' : format}</option>
				{/each}
			</select>
		</label>
		<label class="flex items-center gap-2">
			Size
			<select
				class={fieldClass}
				bind:value={maxSide}
				title="Longest side of the image. CPU output is limited to 512 px."
			>
				<option value="auto">Auto</option>
				{#each [512, 768, 1024] as size}
					<option value={size}>{size} px</option>
				{/each}
			</select>
		</label>
		<label class="flex items-center gap-2">
			Seed
			<input
				bind:value={seed}
				aria-invalid={invalidSeed}
				aria-describedby={invalidSeed ? seedErrorId : undefined}
				class="{fieldClass} w-27 tabular-nums placeholder:text-muted-foreground aria-invalid:border-destructive"
				type="text"
				inputmode="numeric"
				autocomplete="off"
				placeholder="Random"
				title="Leave blank for a random seed or enter the seed from a previous result."
			/>
		</label>
	</div>
	{#if invalidSeed}
		<p class="text-destructive" id={seedErrorId} role="status">
			Use a whole number from 0 to 2147483647 or leave the seed blank.
		</p>
	{/if}
	{#if hasReference}
		<div class="flex flex-wrap items-center gap-x-4 gap-y-1.5">
			<label class="flex min-w-0 max-w-xs flex-[1_1_14rem] items-center gap-2">
				Creativity
				<input
					bind:value={strength}
					aria-valuetext={strength + '%'}
					class="min-w-12 flex-1 accent-primary"
					type="range"
					min="15"
					max="85"
					step="1"
				/>
				<span class="w-8 tabular-nums text-foreground" aria-hidden="true">{strength}%</span>
			</label>
			<div class="flex flex-wrap items-center gap-1">
				{#each presets as preset}
					<Button
						aria-pressed={strength === preset.percent}
						class="h-8 rounded-full px-2.5 text-xs"
						{disabled}
						onclick={() => (strength = preset.percent)}
						title={preset.label + ' · ' + preset.percent + '%'}
						type="button"
						variant={strength === preset.percent ? 'secondary' : 'ghost'}
					>
						{preset.label}
					</Button>
				{/each}
			</div>
		</div>
		{#if aspect !== 'auto' || strength >= 70}
			<p role="status">
				{#if aspect !== 'auto'}The reference will be cropped from the center to fit {aspect}.{/if}
				{#if strength >= 70}Higher creativity can change objects and composition.{/if}
			</p>
		{/if}
	{/if}
</fieldset>
