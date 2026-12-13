<script lang="ts">
	import { CircleHelp, X } from '@lucide/svelte';

	type Section = 'precise' | 'scan' | 'markup' | 'read' | 'creative' | 'layers';
	let { section, title }: { section: Section; title: string } = $props();
	let dialog: HTMLDialogElement;
	let trigger: HTMLButtonElement;
	const help: Record<Section, { introduction: string; steps: string[]; note: string }> = {
		precise: {
			introduction: 'Change text, remove an area, or place a logo on an image.',
			steps: [
				'Describe a single edit and choose Find and preview, or select the area yourself.',
				'Use Text, Erase or Logo and adjust the selection, font and background.',
				'Choose Keep edit to add a layer, or download the current preview as PNG.'
			],
			note: 'Check the full selection and the replacement text before saving. Font matching is an estimate.'
		},
		scan: {
			introduction: 'Improve the readability and orientation of a scanned image.',
			steps: [
				'Use Clean paper or Faint print, or adjust the color, brightness, contrast and sharpening.',
				'Rotate or straighten the page. To crop, first select an area and enable Crop to area.',
				'Choose Preview scan, compare with Original, then choose Keep edit.'
			],
			note: 'Compare small characters, punctuation and faint marks against the original after cleanup.'
		},
		markup: {
			introduction: 'Add annotations and cover selected areas.',
			steps: [
				'Select an area, then choose Redact, Highlight, Underline, Box, Arrow, Number, Note or Watermark.',
				'Adjust the options and choose Keep edit to add the annotation as a layer.'
			],
			note: 'A project keeps its original image and hidden layers. For sharing, export a PNG and inspect every redaction.'
		},
		read: {
			introduction: 'Extract text locally with OCR or ask the vision model for structured information.',
			steps: [
				'Use Run OCR to read the page or select an area first. Search and select the detected lines.',
				'Choose a document profile and Read page for a draft with fields and tables.',
				'Review the result and download it as text, CSV or JSON.'
			],
			note: 'OCR and model output can contain errors, including high-confidence errors. Check names, numbers and medical information against the original.'
		},
		creative: {
			introduction: 'Use the local FLUX model to generate or redraw an image from a description.',
			steps: [
				'Type what you want to create or change. Add a reference image if useful.',
				'Choose Select below the image and drag a rectangle to restrict the visible replacement, or leave the whole image selected.',
				'Choose Generate image or Edit reference and review the result before keeping it.'
			],
			note: 'FLUX may redraw text, fine details and layout. The selected area can have visible seams. Enable FLUX in LLM.cmd if it is unavailable.'
		},
		layers: {
			introduction: 'Organize accepted changes and save an editable project.',
			steps: [
				'Choose a layer to change its name, position, visibility or opacity. Text layers also retain editable text and styling.',
				'Use Save project to download a .pngstudio file, then open that file later in Image studio.',
				'Use PNG to export the visible image as a flattened copy.'
			],
			note: 'The project includes the original image and hidden layers. Keep it private if it contains covered information.'
		}
	};

	function close() {
		dialog.close();
		trigger.focus();
	}
</script>

<button
	bind:this={trigger}
	type="button"
	class="info-trigger"
	aria-label={'About ' + title}
	title={'About ' + title}
	onclick={() => dialog.showModal()}
><CircleHelp size={16} /></button>

<dialog bind:this={dialog} aria-label={'About ' + title} onclose={() => trigger?.focus()}>
	<div class="help-content">
		<div class="help-heading">
			<div><span>IMAGE STUDIO GUIDE</span><h2>{title}</h2></div>
			<button type="button" class="close" aria-label="Close help" onclick={close}><X size={19} /></button>
		</div>
		<p>{help[section].introduction}</p>
		<ol>
			{#each help[section].steps as step}<li>{step}</li>{/each}
		</ol>
		<p>Drag the image with the left mouse button to pan. Use the zoom controls to see details, then choose Select or Brush when you want to mark an area.</p>
		<p class="note">{help[section].note}</p>
		<button type="button" class="done" onclick={close}>Got it</button>
	</div>
</dialog>

<style>
	.info-trigger { flex: none; display: inline-flex; align-items: center; justify-content: center; width: 26px; height: 32px; padding: 3px; border-radius: 8px; color: var(--muted-foreground); cursor: pointer; }
	.info-trigger:hover { color: var(--foreground); background: var(--background); }
	button:focus-visible { outline: 2px solid var(--primary); outline-offset: 2px; }
	dialog { pointer-events: auto; max-width: min(480px, calc(100vw - 32px)); max-height: min(650px, calc(100dvh - 32px)); margin: auto; padding: 0; overflow: auto; border: 1px solid var(--border); border-radius: 18px; color: var(--foreground); background: var(--background); box-shadow: 0 24px 80px #0005; }
	dialog::backdrop { background: #0009; }
	.help-content { display: flex; flex-direction: column; gap: 15px; padding: 24px; font-size: 14px; line-height: 1.55; }
	.help-heading { display: flex; justify-content: space-between; align-items: start; gap: 16px; }
	.help-heading span { font-size: 10px; font-weight: 700; letter-spacing: .08em; color: var(--muted-foreground); }
	h2 { margin: 4px 0 0; font-size: 20px; line-height: 1.2; }
	.close { padding: 6px; border-radius: 8px; cursor: pointer; }
	p { margin: 0; }
	ol { margin: 0; padding-left: 20px; }
	li + li { margin-top: 8px; }
	.note { padding: 12px; border-radius: 10px; background: var(--muted); }
	.done { align-self: flex-end; border: 0; border-radius: 9px; background: var(--primary); color: var(--primary-foreground); font-weight: 600; padding: 9px 17px; cursor: pointer; }
	@media (max-width: 640px) { .info-trigger { width: 23px; height: 28px; } .help-content { padding: 18px; } }
</style>
