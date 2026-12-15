/**
 * ConversationTransferService - Stateless conversation import/export layer
 *
 * Owns the session file format (one JSONL record per line: a SESSION header
 * followed by MESSAGE records), ZIP archiving and browser downloads.
 * DB access and store refreshes stay in conversationsStore.
 */

import { EXPORT_CONV, ZIP_MAGIC } from '$lib/constants';
import {
	FileExtensionText,
	MimeTypeApplication,
	MimeTypeText
} from '$lib/enums';
import { strToU8, Unzip, UnzipInflate, unzipSync, zipSync, type UnzipFileInfo, type Zippable } from 'fflate';
import {
	HISTORY_LIMITS,
	readConversationHistory,
	validatedHistoryImage,
	writeConversationHistory,
	type HistoryReadBudget
} from './conversation-history-format';
import { decodeInlineImage } from './image-archive';

const ZIP_READ_CHUNK_BYTES = 8 * 1024; // Limit work before each output budget check.
const IMAGE_ENTRY = /^images\/i\d{1,4}\.(png|jpeg|jpg|webp)$/;

function zipImageUrl(bytes: Uint8Array, format: string) {
	const chunks = ['data:image/' + format + ';base64,'];
	// A multiple of three avoids adding base64 padding in the middle of the data.
	for (let i = 0; i < bytes.length; i += 24576) {
		chunks.push(btoa(String.fromCharCode(...bytes.subarray(i, i + 24576))));
	}
	return validatedHistoryImage(chunks.join(''));
}

export class ConversationTransferService {
	/**
	 * Triggers a browser download of the provided exported conversation data
	 * @param data - The exported conversation payload (a single conversation with its messages)
	 * @param filename - Filename; if omitted, a deterministic name is generated
	 */
	static downloadConversationFile(data: ExportedConversation, filename?: string): void {
		const { conv: conversation, messages: msgs } = data;

		if (!conversation) {
			console.error('Invalid data: missing conversation');

			return;
		}

		const downloadFilename =
			filename ?? ConversationTransferService.generateConversationFilename(conversation, msgs);
		const jsonl = ConversationTransferService.serializeSessionToJsonl(data);
		const blob = new Blob([jsonl], { type: MimeTypeText.JSONL });
		if (msgs.length > HISTORY_LIMITS.messages || blob.size > HISTORY_LIMITS.fileBytes)
			throw new Error('This conversation exceeds the history export limit.');

		ConversationTransferService.triggerDownload(blob, downloadFilename);
	}

	/**
	 * Triggers a browser download of multiple conversations as a `.zip`, one
	 * `.jsonl` file per conversation.
	 * @param data - The conversations to export
	 */
	static downloadConversationsArchive(data: ExportedConversation[]): void {
		if (data.length === 0) {
			console.error('Invalid data: no conversations to export');

			return;
		}

		const usedNames = new Set<string>();
		const files: Zippable = {};
		if (data.length > HISTORY_LIMITS.sessions)
			throw new Error('Select fewer conversations for one export.');
		let expandedBytes = 0;
		let messages = 0;
		const images = new Map<string, string>();

		function storeImage(url: string) {
			const existing = images.get(url);
			if (existing) return existing;
			if (!/^data:image\/(png|jpeg|jpg|webp);base64,/i.test(url)) return undefined;
			const { bytes, mime } = decodeInlineImage(url);
			const name = 'images/i' + images.size + '.' + mime.slice('image/'.length);
			expandedBytes += bytes.byteLength;
			if (images.size >= HISTORY_LIMITS.images || bytes.byteLength > HISTORY_LIMITS.imageBytes ||
				expandedBytes > HISTORY_LIMITS.expandedBytes)
				throw new Error('The selected images exceed the history export limit.');
			// PNG, JPEG and WebP are already compressed. Leave compression to the JSONL records.
			files[name] = [bytes, { level: 0 }];
			images.set(url, name);
			return name;
		}

		for (const session of data) {
			messages += session.messages.length;
			if (messages > HISTORY_LIMITS.messages) throw new Error('Select fewer conversations for one export.');
			const baseName = ConversationTransferService.generateConversationFilename(
				session.conv,
				session.messages
			);

			// Disambiguate any duplicate filenames within the archive.
			let entryName = baseName;
			let suffix = 1;

			while (usedNames.has(entryName)) {
				entryName = baseName.replace(
					new RegExp(`${FileExtensionText.JSONL}$`),
					`_${suffix++}${FileExtensionText.JSONL}`
				);
			}
			usedNames.add(entryName);

			const bytes = strToU8(writeConversationHistory(session, storeImage));
			expandedBytes += bytes.byteLength;
			if (bytes.byteLength > HISTORY_LIMITS.entryBytes || expandedBytes > HISTORY_LIMITS.expandedBytes)
				throw new Error('The selected conversations exceed the history export limit.');
			files[entryName] = bytes;
		}

		const archiveName = `${new Date().toISOString().split(EXPORT_CONV.ISO_DATE_TIME_SEPARATOR)[0]}_conversations${FileExtensionText.ZIP}`;
		const zipped = zipSync(files);
		if (zipped.byteLength > HISTORY_LIMITS.fileBytes)
			throw new Error('The archive exceeds the history export limit. Select fewer conversations.');
		const blob = new Blob([zipped], { type: MimeTypeApplication.ZIP });

		ConversationTransferService.triggerDownload(blob, archiveName);
	}

	/**
	 * Generates a sanitized filename for a conversation export
	 * @param conversation - The conversation metadata
	 * @param msgs - Optional array of messages belonging to the conversation
	 * @returns The generated filename string
	 */
	static generateConversationFilename(
		conversation: { id?: string; name?: string },
		msgs?: DatabaseMessage[]
	): string {
		const conversationName = (conversation.name ?? '').trim().toLowerCase();
		const sanitizedName = conversationName
			.replace(EXPORT_CONV.NON_ALPHANUMERIC_REGEX, EXPORT_CONV.NONALNUM_REPLACEMENT)
			.replace(EXPORT_CONV.MULTIPLE_UNDERSCORE_REGEX, '_')
			.substring(0, EXPORT_CONV.NAME_SUFFIX_MAX_LENGTH);
		// If we have messages, use the timestamp of the newest message
		const referenceDate = msgs?.length
			? new Date(msgs.reduce((latest, message) => Math.max(latest, message.timestamp), 0))
			: new Date();
		const iso = referenceDate.toISOString().slice(0, EXPORT_CONV.ISO_TIMESTAMP_SLICE);
		const formattedDate = iso
			.replace(EXPORT_CONV.ISO_DATE_TIME_SEPARATOR, EXPORT_CONV.ISO_DATE_TIME_SEPARATOR_REPLACEMENT)
			.replaceAll(EXPORT_CONV.ISO_TIME_SEPARATOR, EXPORT_CONV.ISO_TIME_SEPARATOR_REPLACEMENT);
		const trimmedConvId = conversation.id?.slice(0, EXPORT_CONV.ID_TRIM_LENGTH).replace(/[^a-z0-9_-]/gi, '_') ?? '';

		return `${formattedDate}_conv_${trimmedConvId}_${sanitizedName}${FileExtensionText.JSONL}`;
	}

	/**
	 * Reads versioned JSONL and ZIP collections, including pre-version JSONL
	 * exports. All archives share a byte and record budget.
	 * @param file - The user-selected file
	 * @returns The parsed conversations with their messages
	 */
	static async parseImportFile(file: File): Promise<ExportedConversation[]> {
		if (!file.size || file.size > HISTORY_LIMITS.fileBytes) {
			throw new Error('Choose a conversation history file up to 256 MiB.');
		}
		const bytes = new Uint8Array(await file.arrayBuffer());
		const budget: HistoryReadBudget = { conversations: new Set(), messageCount: 0 };
		return ZIP_MAGIC.every((byte, index) => bytes[index] === byte)
			? readZipHistory(bytes, budget)
			: readConversationHistory(new TextDecoder('utf-8', { fatal: true }).decode(bytes), budget);
	}

	/**
	 * Parses the JSONL session format produced by {@link serializeSessionToJsonl}.
	 * A `SessionRecordType.SESSION` line starts a new session; following
	 * `SessionRecordType.MESSAGE` lines are appended to it. Supports multiple
	 * sessions in a single file.
	 * @param text - The JSONL file contents
	 * @returns The parsed conversations with their messages
	 */
	static parseSessionsJsonl(text: string): ExportedConversation[] {
		if (text.length > HISTORY_LIMITS.entryBytes) {
			throw new Error('The conversation history is too large.');
		}
		return readConversationHistory(text, { conversations: new Set(), messageCount: 0 });
	}

	/**
	 * Serializes a session (a conversation with its messages) as JSONL.
	 * The first line is the session header (a `SessionRecordType.SESSION` record
	 * carrying the conversation properties); each subsequent line is a single message.
	 * @param data - The exported conversation payload
	 * @returns The JSONL string (one record per line)
	 */
	static serializeSessionToJsonl(data: ExportedConversation): string {
		return writeConversationHistory(data);
	}

	/**
	 * Triggers a browser download of a blob under the given filename.
	 */
	private static triggerDownload(blob: Blob, filename: string): void {
		const url = URL.createObjectURL(blob);
		const a = document.createElement('a');

		a.href = url;
		a.download = filename;
		document.body.appendChild(a);
		a.click();
		document.body.removeChild(a);
		URL.revokeObjectURL(url);
	}
}

function readZipHistory(bytes: Uint8Array, budget: HistoryReadBudget): ExportedConversation[] {
	const expected = new Map<string, UnzipFileInfo>();
	let declaredBytes = 0;
	let imageCount = 0;
	let historyCount = 0;
	// Inspect the ZIP directory before allowing even the first entry to inflate.
	unzipSync(bytes, {
		filter(entry) {
			const isImage = IMAGE_ENTRY.test(entry.name);
			if (isImage) imageCount++;
			else historyCount++;
			if ((!isImage && !/^[^/\\:\u0000-\u001f]{1,251}\.jsonl$/i.test(entry.name)) ||
				expected.has(entry.name) || historyCount > HISTORY_LIMITS.sessions ||
				imageCount > HISTORY_LIMITS.images || (isImage && entry.originalSize > HISTORY_LIMITS.imageBytes) ||
				![0, 8].includes(entry.compression) || !Number.isSafeInteger(entry.originalSize) ||
				entry.originalSize < 1 || entry.originalSize > HISTORY_LIMITS.entryBytes ||
				!Number.isSafeInteger(entry.size) || entry.size < 1 || entry.size > bytes.length ||
				(entry.compression === 0 && entry.size !== entry.originalSize)) {
				throw new Error('The ZIP contains an invalid, duplicate or oversized history entry.');
			}
			declaredBytes += entry.originalSize;
			if (declaredBytes > HISTORY_LIMITS.expandedBytes) {
				throw new Error('The ZIP expands beyond the conversation history limit.');
			}
			expected.set(entry.name, entry);
			return false;
		}
	});
	if (!historyCount) throw new Error('The ZIP contains no conversation history.');

	// Entry order is arbitrary. Resolve references only once all binary entries have been bounded.
	const histories: string[] = [];
	const images = new Map<string, string>();
	const started = new Set<string>();
	let completed = 0;
	let expanded = 0;
	const archive = new Unzip((file) => {
		const entry = expected.get(file.name);
		if (!entry || started.has(file.name) || entry.size !== file.size ||
			entry.originalSize !== file.originalSize || entry.compression !== file.compression) {
			throw new Error('The ZIP history entry does not match its directory.');
		}
		started.add(file.name);
		const format = IMAGE_ENTRY.exec(file.name)?.[1];
		const image = format ? new Uint8Array(entry.originalSize) : undefined;
		const decoder = new TextDecoder('utf-8', { fatal: true });
		const chunks: string[] = [];
		let fileBytes = 0;
		file.ondata = (error, chunk, final) => {
			if (error) throw error;
			fileBytes += chunk.length;
			expanded += chunk.length;
			if (fileBytes > entry.originalSize || expanded > HISTORY_LIMITS.expandedBytes) {
				throw new Error('The ZIP expands beyond the conversation history limit.');
			}
			if (image) image.set(chunk, fileBytes - chunk.length);
			else chunks.push(decoder.decode(chunk, { stream: !final }));
			if (final) {
				if (fileBytes !== entry.originalSize) throw new Error('The ZIP history entry is incomplete.');
				if (format && image) images.set(file.name, zipImageUrl(image, format));
				else histories.push(chunks.join(''));
				completed++;
			}
		};
		file.start();
	});
	archive.register(UnzipInflate);
	for (let start = 0; start < bytes.length; start += ZIP_READ_CHUNK_BYTES) {
		const end = Math.min(bytes.length, start + ZIP_READ_CHUNK_BYTES);
		archive.push(bytes.subarray(start, end), end === bytes.length);
	}
	if (completed !== expected.size) throw new Error('The ZIP history is incomplete.');
	return histories.flatMap(history => readConversationHistory(history, budget, images));
}
