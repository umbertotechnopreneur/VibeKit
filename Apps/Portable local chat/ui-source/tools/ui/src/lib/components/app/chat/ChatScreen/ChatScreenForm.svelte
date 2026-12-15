<script lang="ts">
	import { afterNavigate } from '$app/navigation';
	import { page } from '$app/state';
	import { ChatForm } from '$lib/components/app';
	import { AttachmentType, MessageRole } from '$lib/enums';
	import { useDraftMessages } from '$lib/hooks/use-draft-messages.svelte';
	import { conversationsStore, deviceStore } from '$lib/stores';
	import type { ImageAspect, ImageGenerationOptions, ImageRecipe } from '$lib/types/chat';
	import { onMount, tick } from 'svelte';
	import { toast } from 'svelte-sonner';

	interface Props {
		class?: string;
		disabled?: boolean;
		imageGeneration?: boolean;
		initialMessage?: string;
		isLoading?: boolean;
		onFileRemove?: (fileId: string) => void;
		onFileUpload?: (files: File[]) => void;
		onSend?: (
			message: string,
			files?: ChatUploadedFile[],
			imageOptions?: ImageGenerationOptions
		) => Promise<boolean>;
		onStop?: () => void;
		onSystemPromptAdd?: (draft: { message: string; files: ChatUploadedFile[] }) => void;
		uploadedFiles?: ChatUploadedFile[];
	}

	let {
		class: className,
		disabled = false,
		imageGeneration = $bindable(false),
		initialMessage = '',
		isLoading = false,
		onFileRemove,
		onFileUpload,
		onSend,
		onStop,
		onSystemPromptAdd,
		uploadedFiles = $bindable([])
	}: Props = $props();

	let chatFormRef: ChatForm | undefined = $state(undefined);
	let imageStrengthPercent = $state(55);
	let imageAspect = $state<ImageAspect>('auto');
	let imageMaxSide = $state<'auto' | NonNullable<ImageGenerationOptions['maxSide']>>('auto');
	// Keep the raw field so an empty seed means random and malformed input never silently becomes random.
	let imageSeed = $state('');
	const invalidImageSeed = $derived(
		imageSeed !== '' && (!/^\d+$/.test(imageSeed) || Number(imageSeed) > 2147483647)
	);

	let formWrapperEl: HTMLDivElement | undefined = $state();
	let chatId = $derived(page.params.id as string | undefined);

	$effect(() => {
		if (!formWrapperEl) return;

		const formEl = formWrapperEl.querySelector('form') as HTMLElement | null;

		if (!formEl) return;

		const updateHeight = () => {
			const height = Math.round(formEl.getBoundingClientRect().height);

			document.documentElement.style.setProperty('--chat-form-height', `${height}px`);
		};

		updateHeight();

		const resizeObserver = new ResizeObserver(updateHeight);

		resizeObserver.observe(formEl);

		return () => {
			resizeObserver.disconnect();
			document.documentElement.style.removeProperty('--chat-form-height');
		};
	});
	let hasLoadingAttachments = $derived(uploadedFiles.some((f) => f.isLoading));
	let allowImageOnly = $derived(
		conversationsStore.activeMessages.at(-1)?.imageEdit === 'clarification'
	);
	const hasImageReference = $derived.by(() => {
		if (uploadedFiles.length) return uploadedFiles.length === 1;
		// Follow only an adjacent image or its pending clarification, never an older unrelated turn.
		const branch = conversationsStore.activeMessages;
		for (let i = branch.length - 1; i >= 0; i -= 2) {
			const reply = branch[i];
			const request = branch[i - 1];
			if (reply.role !== MessageRole.ASSISTANT) return false;
			if (reply.imageEdit === 'result') return true;
			if (reply.imageEdit && reply.imageEdit !== 'clarification') return false;
			if (request?.role === MessageRole.USER &&
				request.extra?.some(item => item.type === AttachmentType.IMAGE)) return true;
			if (reply.imageEdit !== 'clarification') return false;
		}
		return false;
	});
	let message = $derived(initialMessage);
	let previousIsLoading = $derived(isLoading);
	let previousInitialMessage = $derived(initialMessage);

	const { clearDraft } = useDraftMessages({
		getChatId: () => chatId,
		getFiles: () => uploadedFiles,
		getInitialMessage: () => initialMessage,
		getMessage: () => message,
		setFiles: (f) => (uploadedFiles = f),
		setMessage: (m) => (message = m)
	});

	function handleFilesAdd(files: File[]) {
		onFileUpload?.(files);
	}

	export function focusImagePrompt() {
		void tick().then(() => chatFormRef?.focus());
	}

	export function useImageSettings(recipe: ImageRecipe) {
		imageGeneration = true;
		imageAspect = recipe.aspect;
		const side = Math.max(recipe.width, recipe.height);
		imageMaxSide = side === 512 || side === 768 || side === 1024 ? side : 'auto';
		imageSeed = String(recipe.seed);
		imageStrengthPercent = Math.round((recipe.strength ?? 0.55) * 100);
		if (!message.trim()) message = recipe.prompt;
		focusImagePrompt();
	}

	async function handleSubmit() {
		if ((!message.trim() && uploadedFiles.length === 0) || disabled || hasLoadingAttachments)
			return;

		if (imageGeneration) {
			if (isLoading || invalidImageSeed || (!message.trim() && !allowImageOnly)) return;
		} else if (!chatFormRef?.checkModelSelected()) return;

		const submittedChat = chatId;
		const messageToSend = message.trim();
		const filesToSend = [...uploadedFiles];
		const imageOptions: ImageGenerationOptions | undefined = imageGeneration
			? {
					aspect: imageAspect,
					...(imageMaxSide !== 'auto' && { maxSide: imageMaxSide }),
					...(imageSeed !== '' && { seed: Number(imageSeed) }),
					...(hasImageReference && { strength: imageStrengthPercent / 100 })
				}
			: undefined;

		message = '';
		uploadedFiles = [];
		clearDraft();

		chatFormRef?.resetTextareaHeight();

		let success = false;
		try {
			success = (await onSend?.(messageToSend, filesToSend, imageOptions)) ?? false;
		} catch (error) {
			toast.error(error instanceof Error ? error.message : 'Could not send the message.');
		}
		if (!success && chatId === submittedChat && !message && uploadedFiles.length === 0) {
			message = messageToSend;
			uploadedFiles = filesToSend;
		}
	}

	function handleSystemPromptClick() {
		onSystemPromptAdd?.({ files: uploadedFiles, message });
	}

	function handleUploadedFileRemove(fileId: string) {
		onFileRemove?.(fileId);
	}

	// Auto-focus must not steal focus already claimed elsewhere (e.g. the system
	// message editor opened just before a navigation)
	function focusFormUnlessCaptured() {
		const active = document.activeElement;

		if (active instanceof HTMLTextAreaElement || active instanceof HTMLInputElement) return;

		chatFormRef?.focus();
	}

	onMount(() => {
		if (!deviceStore.isMobile) {
			setTimeout(focusFormUnlessCaptured, 100);
		}
	});

	afterNavigate((navigation) => {
		if (navigation?.from != null && !deviceStore.isMobile) {
			setTimeout(focusFormUnlessCaptured, 100);
		}
	});

	$effect(() => {
		if (initialMessage !== previousInitialMessage) {
			message = initialMessage;
			previousInitialMessage = initialMessage;
		}
	});

	$effect(() => {
		if (previousIsLoading && !isLoading) {
			setTimeout(focusFormUnlessCaptured, 10);
		}

		previousIsLoading = isLoading;
	});
</script>
<div bind:this={formWrapperEl} class="chat-screen-form-wrapper">
	<ChatForm
		bind:this={chatFormRef}
		bind:imageAspect
		bind:imageMaxSide
		bind:imageSeed
		bind:imageStrengthPercent
		bind:uploadedFiles
		bind:value={message}
		class="mx-auto max-w-3xl {className}"
		{disabled}
		{hasImageReference}
		{imageGeneration}
		{invalidImageSeed}
		{allowImageOnly}
		{isLoading}
		onFilesAdd={handleFilesAdd}
		onImageGenerationToggle={() => (imageGeneration = !imageGeneration)}
		{onStop}
		onSubmit={() => handleSubmit()}
		onSystemPromptClick={handleSystemPromptClick}
		onUploadedFileRemove={handleUploadedFileRemove}
	/>
</div>
