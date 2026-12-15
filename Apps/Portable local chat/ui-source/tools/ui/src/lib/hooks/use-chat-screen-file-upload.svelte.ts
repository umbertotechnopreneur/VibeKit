/**
 * File upload lifecycle for the ChatScreen form.
 *
 * Owns the queue of processed `ChatUploadedFile`, the rejection-by-capability
 * dialog state, and the dual-layer validation pipeline (general format +
 * model modality). The caller provides the active model's capabilities and ID
 * as reactive getters so validation tracks the model in real time.
 */

import { getLocalDocumentMimeType, LOCAL_TABLE_MAX_BYTES, localTableMimeType } from '$lib/constants/local-attachment-formats';
import { MimeTypeImage } from '$lib/enums';
import { filterFilesByModalities, isFileTypeSupported, uuid } from '$lib/utils';
import { processFilesToChatUploaded } from '$lib/utils/browser-only';
import { toast } from 'svelte-sonner';

interface UseChatScreenFileUploadOptions {
	capabilities: () => { hasVision: boolean; hasAudio: boolean; hasVideo: boolean };
	activeModelId: () => string | null | undefined;
	imageGeneration?: () => boolean;
}

const IMAGE_GENERATION_FILE_LIMIT = 100 * 1024 * 1024;

function imageGenerationMimeType(file: Pick<File, 'name' | 'type'>) {
	switch (file.type) {
		case MimeTypeImage.PNG:
		case MimeTypeImage.JPEG:
		case MimeTypeImage.WEBP:
			return file.type;
		case MimeTypeImage.JPG:
			return MimeTypeImage.JPEG;
		case '':
		case 'application/octet-stream':
			if (/\.png$/i.test(file.name)) return MimeTypeImage.PNG;
			if (/\.jpe?g$/i.test(file.name)) return MimeTypeImage.JPEG;
			if (/\.webp$/i.test(file.name)) return MimeTypeImage.WEBP;
	}
}

export function imageGenerationAttachmentError(files: Pick<File, 'name' | 'type' | 'size'>[]) {
	if (files.length > 1) return 'Attach one image at a time for Image Gen.';
	const file = files[0];
	if (!file) return '';
	if (!imageGenerationMimeType(file)) return 'Choose a PNG, JPEG or WebP image.';
	if (file.size === 0 || file.size > IMAGE_GENERATION_FILE_LIMIT)
		return 'Choose a nonempty image up to 100 MiB.';
	return '';
}

export interface FileErrorData {
	generallyUnsupported: File[];
	modalityUnsupported: File[];
	modalityReasons: Record<string, string>;
	supportedTypes: string[];
}

export function useChatScreenFileUpload(options: UseChatScreenFileUploadOptions) {
	let uploadedFiles = $state<ChatUploadedFile[]>([]);
	let showFileErrorDialog = $state(false);
	let fileErrorData = $state<FileErrorData>({
		generallyUnsupported: [],
		modalityReasons: {},
		modalityUnsupported: [],
		supportedTypes: []
	});

	async function processFiles(files: File[]) {
		const generallySupported: File[] = [];
		const generallyUnsupported: File[] = [];

		for (const file of files) {
			if (localTableMimeType(file.name) && file.size > LOCAL_TABLE_MAX_BYTES) {
				toast.error(`${file.name} exceeds the 16 MiB spreadsheet limit.`);
				continue;
			}
			const type = getLocalDocumentMimeType(file.name, file.type);
			if (isFileTypeSupported(file.name, type)) {
				generallySupported.push(type === file.type ? file : new File([file], file.name, { type, lastModified: file.lastModified }));
			} else {
				generallyUnsupported.push(file);
			}
		}

		const { modalityReasons, supportedFiles, unsupportedFiles } = filterFilesByModalities(
			generallySupported,
			options.capabilities()
		);
		const allUnsupportedFiles = [...generallyUnsupported, ...unsupportedFiles];

		if (allUnsupportedFiles.length > 0) {
			const supportedTypes: string[] = ['text files', 'PDFs and scans', 'CSV and XLSX spreadsheets'];
			const caps = options.capabilities();

			if (caps.hasVision) supportedTypes.push('images');

			if (caps.hasAudio) supportedTypes.push('audio files');

			if (caps.hasVideo) supportedTypes.push('video files');

			fileErrorData = {
				generallyUnsupported,
				modalityReasons,
				modalityUnsupported: unsupportedFiles,
				supportedTypes
			};
			showFileErrorDialog = true;
		}

		if (supportedFiles.length > 0) {
			const processed = await processFilesToChatUploaded(
				supportedFiles,
				options.activeModelId() ?? undefined
			);

			uploadedFiles = [...uploadedFiles, ...processed];
		}
	}

	async function handleFileUpload(files: File[]) {
		if (!options.imageGeneration?.()) return processFiles(files);
		if (!files.length) return;

		const error = imageGenerationAttachmentError([...uploadedFiles, ...files]);
		if (error) {
			toast.error(error);
			return;
		}

		const original = files[0];
		const type = imageGenerationMimeType(original);
		if (!type) return;
		const file =
			original.type === type
				? original
				: new File([original], original.name, { type, lastModified: original.lastModified });
		const id = uuid();
		uploadedFiles = [{ file, id, name: file.name, size: file.size, type, isLoading: true }];
		const [processed] = await processFilesToChatUploaded([file]);
		if (!processed?.preview) {
			if (uploadedFiles.some((attachment) => attachment.id === id)) {
				handleFileRemove(id);
				toast.error('Could not read the attached image.');
			}
			return;
		}
		uploadedFiles = uploadedFiles.map((attachment) =>
			attachment.id === id ? { ...processed, id } : attachment
		);
	}

	function handleFileRemove(fileId: string) {
		uploadedFiles = uploadedFiles.filter((f) => f.id !== fileId);
	}

	return {
		get fileErrorData() {
			return fileErrorData;
		},
		handleFileRemove,
		handleFileUpload,
		get showFileErrorDialog() {
			return showFileErrorDialog;
		},
		set showFileErrorDialog(value) {
			showFileErrorDialog = value;
		},
		get uploadedFiles() {
			return uploadedFiles;
		},
		set uploadedFiles(value) {
			uploadedFiles = value;
		}
	};
}
