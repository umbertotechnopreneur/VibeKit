import { EXPORT_CONV } from '$lib/constants/message-export.constants';
import { LOCAL_TABLE_MAX_BYTES, localTableMimeType } from '$lib/constants/local-attachment-formats';
import {
	AttachmentType,
	MessageRole,
	MessageType,
	MimeTypeAudio,
	MimeTypeImage,
	MimeTypeVideo,
	ReasoningEffort,
	SessionRecordType,
	ToolSource
} from '$lib/enums';
import type {
	DatabaseConversation,
	DatabaseMessage,
	DatabaseMessageExtra,
	ExportedConversation
} from '$lib/types/database';
import type { ChatMessageTimings, ImageRecipe } from '$lib/types/chat';

const FORMAT = 'portable-local-chat';
const VERSION = 2;
const IMAGE_ASPECTS = ['auto', '1:1', '4:3', '3:4', '16:9', '9:16'] as const;
const MiB = 1024 * 1024;
export const HISTORY_LIMITS = {
	fileBytes: 256 * MiB,
	entryBytes: 256 * MiB,
	expandedBytes: 384 * MiB,
	images: 4096,
	imageBytes: 100 * MiB,
	sessions: 512,
	messages: 50_000
} as const;
const MAX_RECORD_CHARS = 256 * MiB;
const MAX_TEXT_CHARS = 16 * MiB;
const MAX_MEDIA_CHARS = 140 * MiB;
const MAX_ID_CHARS = 128;
type RecordFields = Record<string, unknown>;
export type HistoryReadBudget = { conversations: Set<string>; messageCount: number };

function record(value: unknown): RecordFields {
	if (!value || typeof value !== 'object' || Array.isArray(value)) {
		throw new Error('The conversation archive contains an invalid record.');
	}
	return value as RecordFields;
}

function text(value: unknown, limit = MAX_TEXT_CHARS): string {
	if (typeof value !== 'string' || value.length > limit || value.includes('\0')) {
		throw new Error('The conversation archive contains an invalid or oversized text field.');
	}
	return value;
}

function optionalText(value: unknown, limit = MAX_TEXT_CHARS): string | undefined {
	return value == null ? undefined : text(value, limit);
}

function id(value: unknown): string {
	const token = text(value, MAX_ID_CHARS);
	if (!/^[A-Za-z0-9_.:-]+$/.test(token)) throw new Error('The archive contains an invalid identifier.');
	return token;
}

function count(value: unknown, max = Number.MAX_SAFE_INTEGER): number {
	if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0 || value > max) {
		throw new Error('The conversation archive contains an invalid count.');
	}
	return value;
}

function metric(value: unknown): number {
	if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
		throw new Error('The conversation archive contains invalid timing data.');
	}
	return value;
}

function flag(value: unknown): boolean {
	if (typeof value !== 'boolean') throw new Error('The conversation archive contains an invalid flag.');
	return value;
}

function choice<T extends string>(value: unknown, choices: readonly T[]): T {
	if (typeof value !== 'string' || !choices.includes(value as T)) {
		throw new Error('The conversation archive contains an unsupported field value.');
	}
	return value as T;
}

function list<T>(value: unknown, max: number, read: (value: unknown) => T): T[] {
	if (!Array.isArray(value) || value.length > max) {
		throw new Error('The conversation archive contains an invalid or oversized list.');
	}
	return value.map(read);
}

function binary(value: unknown): string {
	const data = text(value, MAX_MEDIA_CHARS);
	let bodyLength = data.length;
	while (bodyLength > 0 && data[bodyLength - 1] === '=') bodyLength--;
	const padding = data.length - bodyLength;
	if (!bodyLength || padding > 2 || (padding > 0 && data.length % 4 !== 0) ||
		bodyLength % 4 === 1 || /[^a-z0-9+/]/i.test(data.slice(0, bodyLength))) {
		throw new Error('The conversation archive contains invalid inline media.');
	}
	return data;
}

export function validatedHistoryImage(value: unknown): string {
	const url = text(value, MAX_MEDIA_CHARS + 128);
	const comma = url.indexOf(',');
	const header = comma >= 0 && comma <= 96 ? /^data:(image\/[\w.+-]+);base64$/i.exec(url.slice(0, comma)) : null;
	if (!header) throw new Error('An imported image must be stored as inline media.');
	const mimeType = header[1].toLowerCase();
	choice(mimeType, Object.values(MimeTypeImage));
	const data = binary(url.slice(comma + 1));
	const bytes = atob(data.slice(0, 16));
	const valid =
		(mimeType !== 'image/png' || bytes.startsWith('\x89PNG\r\n\x1a\n')) &&
		(!['image/jpeg', 'image/jpg'].includes(mimeType) || bytes.startsWith('\xff\xd8\xff')) &&
		(mimeType !== 'image/webp' || (bytes.startsWith('RIFF') && bytes.slice(8, 12) === 'WEBP'));
	if (!valid) throw new Error('An imported image does not match its declared format.');
	return url;
}

function stringMap(value: unknown): Record<string, string> {
	const entries = Object.entries(record(value));
	if (entries.length > 128) throw new Error('The archive contains too many tool arguments.');
	return Object.fromEntries(entries.map(([key, value]) => [text(key, 256), text(value, 64 * 1024)]));
}

type ImageCatalog = {
	inline: Map<string, string>;
	files?: ReadonlyMap<string, string>;
};

/** References never resolve against another user's local database or a network URL. */
function attachmentImage(data: RecordFields, catalog?: ImageCatalog) {
	if (data.imageRef == null) return validatedHistoryImage(data.base64Url);
	if (!catalog) throw new Error('Image references require conversation history version 2.');
	const key = text(data.imageRef, 64);
	if (data.base64Url != null) {
		if (!/^i\d{1,4}$/.test(key) || catalog.inline.has(key) || catalog.inline.size >= HISTORY_LIMITS.images)
			throw new Error('The archive contains an invalid or duplicate image reference.');
		const url = validatedHistoryImage(data.base64Url);
		catalog.inline.set(key, url);
		return url;
	}
	const url = catalog.inline.get(key) ?? catalog.files?.get(key);
	if (!url) throw new Error('The conversation archive references a missing image.');
	return url;
}

function attachment(value: unknown, catalog?: ImageCatalog): DatabaseMessageExtra {
	const data = record(value);
	const fields = {
		name: text(data.name, 1024),
		size: data.size == null ? undefined : count(data.size, HISTORY_LIMITS.entryBytes)
	};
	switch (data.type) {
		case AttachmentType.IMAGE:
			return { ...fields, type: data.type, base64Url: attachmentImage(data, catalog) };
		case AttachmentType.AUDIO:
			return {
				...fields, type: data.type, base64Data: binary(data.base64Data),
				mimeType: choice(data.mimeType, Object.values(MimeTypeAudio))
			};
		case AttachmentType.VIDEO:
			return {
				...fields, type: data.type, base64Data: binary(data.base64Data),
				mimeType: choice(data.mimeType, Object.values(MimeTypeVideo))
			};
		case AttachmentType.PDF: {
			const base64Data = binary(data.base64Data);
			if (!atob(base64Data.slice(0, 1372)).slice(0, 1024).includes('%PDF-')) {
				throw new Error('An imported PDF does not match its declared format.');
			}
			return {
				...fields, type: data.type, base64Data, content: text(data.content),
				images: data.images == null ? undefined : list(data.images, 1024, validatedHistoryImage),
				processedAsImages: flag(data.processedAsImages)
			};
		}
		case AttachmentType.TABLE: {
			const mimeType = localTableMimeType(fields.name);
			if (!mimeType) throw new Error('The archive contains an unsupported spreadsheet format.');
			const base64Data = binary(data.base64Data);
			const padding = base64Data.endsWith('==') ? 2 : base64Data.endsWith('=') ? 1 : 0;
			if (Math.floor(base64Data.length * 3 / 4) - padding > LOCAL_TABLE_MAX_BYTES) {
				throw new Error('The archive contains a spreadsheet larger than 16 MiB.');
			}
			return { ...fields, type: data.type, base64Data };
		}
		case AttachmentType.TEXT:
		case AttachmentType.LEGACY_CONTEXT:
			return { ...fields, type: AttachmentType.TEXT, content: text(data.content) };
		case AttachmentType.MCP_PROMPT:
			return {
				...fields, type: data.type, serverName: text(data.serverName, 1024),
				promptName: text(data.promptName, 1024), content: text(data.content),
				arguments: data.arguments == null ? undefined : stringMap(data.arguments)
			};
		case AttachmentType.MCP_RESOURCE:
			return {
				...fields, type: data.type, serverName: text(data.serverName, 1024),
				uri: text(data.uri, 8192), content: text(data.content), mimeType: optionalText(data.mimeType, 256)
			};
		default:
			throw new Error('The conversation archive contains an unsupported attachment.');
	}
}

function toolCalls(value: unknown): string | undefined {
	if (value == null || value === '') return undefined;
	const calls = typeof value === 'string' ? JSON.parse(text(value)) as unknown : value;
	return JSON.stringify(list(calls, 1024, (item) => {
		const call = record(item);
		const fn = call.function == null ? undefined : record(call.function);
		return {
			id: optionalText(call.id, 1024),
			type: optionalText(call.type, 64),
			index: call.index == null ? undefined : count(call.index, 1024),
			function: fn && { name: optionalText(fn.name, 1024), arguments: optionalText(fn.arguments) }
		};
	}));
}

function timings(value: unknown): ChatMessageTimings {
	const data = record(value);
	const llmFields = (value: unknown) => {
		const llm = record(value);
		return {
			predicted_n: count(llm.predicted_n),
			predicted_ms: metric(llm.predicted_ms),
			prompt_n: count(llm.prompt_n),
			prompt_ms: metric(llm.prompt_ms)
		};
	};
	const toolTimings = (value: unknown) => list(value, 1024, (item) => {
		const tool = record(item);
		return { name: text(tool.name, 1024), duration_ms: metric(tool.duration_ms), success: flag(tool.success) };
	});
	const agentic = data.agentic == null ? undefined : record(data.agentic);
	return {
		cache_n: data.cache_n == null ? undefined : count(data.cache_n),
		predicted_n: data.predicted_n == null ? undefined : count(data.predicted_n),
		predicted_ms: data.predicted_ms == null ? undefined : metric(data.predicted_ms),
		prompt_n: data.prompt_n == null ? undefined : count(data.prompt_n),
		prompt_ms: data.prompt_ms == null ? undefined : metric(data.prompt_ms),
		agentic: agentic && {
			turns: count(agentic.turns, 1024),
			toolCallsCount: count(agentic.toolCallsCount),
			toolsMs: metric(agentic.toolsMs),
			llm: llmFields(agentic.llm),
			toolCalls: agentic.toolCalls == null ? undefined : toolTimings(agentic.toolCalls),
			perTurn: agentic.perTurn == null ? undefined : list(agentic.perTurn, 1024, (item) => {
				const turn = record(item);
				return {
					turn: count(turn.turn, 1024), llm: llmFields(turn.llm),
					toolCalls: toolTimings(turn.toolCalls), toolsMs: metric(turn.toolsMs)
				};
			})
		}
	};
}

function readConversation(data: RecordFields): DatabaseConversation {
	const versioned = data.format === FORMAT && (data.version === VERSION || data.version === 1);
	const previous = data.harness === EXPORT_CONV.HARNESS && data.format == null && data.version == null;
	if (!versioned && !previous) throw new Error('This conversation archive format or version is unsupported.');
	return {
		id: id(data.id),
		currNode: data.currNode == null || data.currNode === '' ? null : id(data.currNode),
		lastModified: count(data.lastModified, 8.64e15),
		name: text(data.name, 4096),
		cwd: optionalText(data.cwd, 8192),
		pinned: data.pinned == null ? undefined : flag(data.pinned),
		thinkingEnabled: data.thinkingEnabled == null ? undefined : flag(data.thinkingEnabled),
		reasoningEffort: data.reasoningEffort == null ? undefined : choice(data.reasoningEffort, Object.values(ReasoningEffort)),
		disabledTools: data.disabledTools == null ? undefined : list(data.disabledTools, 4096, (value) => text(value, 1024)),
		disabledToolCategories: data.disabledToolCategories == null ? undefined :
			list(data.disabledToolCategories, 16, (value) => choice(value, Object.values(ToolSource))),
		forkedFromConversationId: data.forkedFromConversationId == null ? undefined : id(data.forkedFromConversationId)
	};
}

function creativity(value: unknown) {
	const strength = value == null ? undefined : metric(value);
	if (strength !== undefined && (strength < 0.15 || strength > 0.85)) {
		throw new Error('An imported image request specifies an invalid creativity value.');
	}
	return strength;
}

function readRecipe(value: unknown): ImageRecipe {
	const data = record(value);
	const width = count(data.width, 8192);
	const height = count(data.height, 8192);
	const steps = count(data.steps, 1000);
	const cfg = metric(data.cfg);
	if (!width || !height || !steps || cfg > 1000) throw new Error('Invalid image recipe parameters.');
	return {
		seed: count(data.seed, 2147483647), width, height, steps, cfg,
		renderWidth: data.renderWidth == null ? undefined : count(data.renderWidth, 8192),
		renderHeight: data.renderHeight == null ? undefined : count(data.renderHeight, 8192),
		backend: data.backend == null ? undefined : choice(data.backend, ['cpu', 'cuda'] as const),
		maxVramGiB: data.maxVramGiB == null ? undefined : count(data.maxVramGiB, 64),
		memoryNote: optionalText(data.memoryNote, 400),
		sampler: text(data.sampler, 2000), modelId: text(data.modelId, 2000),
		strength: creativity(data.strength), prompt: text(data.prompt, 2000),
		aspect: choice(data.aspect, IMAGE_ASPECTS),
		sourceId: data.sourceId == null ? undefined : id(data.sourceId),
		review: optionalText(data.review, 2000)
	};
}

function readMessage(value: unknown, catalog?: ImageCatalog): DatabaseMessage {
	const data = record(value);
	const options = data.imageGeneration == null ? undefined : record(data.imageGeneration);
	const maxSide = options?.maxSide ?? undefined;
	if (maxSide !== undefined && maxSide !== 512 && maxSide !== 768 && maxSide !== 1024)
		throw new Error('Invalid image size in the conversation archive.');
	return {
		id: id(data.id),
		convId: id(data.convId),
		type: choice(data.type, Object.values(MessageType)),
		role: choice(data.role, Object.values(MessageRole)),
		timestamp: count(data.timestamp, 8.64e15),
		content: text(data.content),
		parent: data.parent === null ? null : id(data.parent),
		children: [], // Rebuilt from parent IDs at the database boundary.
		reasoningContent: optionalText(data.reasoningContent ?? data.thinking),
		toolCalls: toolCalls(data.toolCalls),
		toolCallId: optionalText(data.toolCallId, 1024),
		toolCwd: optionalText(data.toolCwd, 8192),
		isSynthetic: data.isSynthetic == null ? undefined : flag(data.isSynthetic),
		extra: data.extra == null ? undefined : list(data.extra, 128, item => attachment(item, catalog)),
		imageGeneration: options && {
			maxSide,
			strength: creativity(options.strength),
			aspect: options.aspect == null ? undefined : choice(options.aspect, IMAGE_ASPECTS),
			seed: options.seed == null ? undefined : count(options.seed, 2147483647)
		},
		imageRecipe: data.imageRecipe == null ? undefined : readRecipe(data.imageRecipe),
		imageEdit: data.imageEdit == null ? undefined :
			choice(data.imageEdit === 'awaiting-time' ? 'clarification' : data.imageEdit,
				['result', 'clarification', 'failed', 'cancelled'] as const),
		imageSource: data.imageSource == null ? undefined : count(data.imageSource, 1024),
		imageReview: data.imageReview == null ? undefined : flag(data.imageReview),
		timings: data.timings == null ? undefined : timings(data.timings),
		model: optionalText(data.model, 4096)
	};
}

export function readConversationHistory(
	text: string, budget: HistoryReadBudget, files?: ReadonlyMap<string, string>
): ExportedConversation[] {
	const sessions: ExportedConversation[] = [];
	let current: ExportedConversation | undefined;
	let catalog: ImageCatalog | undefined;
	let offset = 0;
	while (offset < text.length) {
		const newline = text.indexOf('\n', offset);
		const end = newline === -1 ? text.length : newline;
		if (end - offset > MAX_RECORD_CHARS) throw new Error('A history record is too large.');
		const line = text.slice(offset, end).trim();
		offset = end + 1;
		if (!line) continue;
		const entry = record(JSON.parse(line) as unknown);
		if (entry.type === SessionRecordType.SESSION) {
			const conv = readConversation(entry);
			if (budget.conversations.has(conv.id) || budget.conversations.size >= HISTORY_LIMITS.sessions) {
				throw new Error('The archive contains duplicate or too many conversations.');
			}
			budget.conversations.add(conv.id);
			catalog = entry.version === VERSION ? { inline: new Map(), files } : undefined;
			current = { conv, messages: [] };
			sessions.push(current);
		} else if (entry.type === SessionRecordType.MESSAGE && current) {
			if (++budget.messageCount > HISTORY_LIMITS.messages) throw new Error('The archive contains too many messages.');
			current.messages.push(readMessage(entry.message, catalog));
		} else {
			throw new Error('The archive does not contain a valid JSONL conversation.');
		}
	}
	if (!sessions.length) throw new Error('The archive contains no conversations.');
	return sessions;
}

export function writeConversationHistory(
	{ conv, messages }: ExportedConversation, storeImage?: (url: string) => string | undefined
): string {
	const header = JSON.stringify({ ...conv, type: SessionRecordType.SESSION, format: FORMAT, version: VERSION });
	const inline = new Map<string, string>();
	function writeAttachment(file: DatabaseMessageExtra) {
		if (file.type !== AttachmentType.IMAGE) return file;
		const { imageId: _localId, base64Url, ...fields } = file;
		const imageRef = storeImage?.(base64Url) ?? inline.get(base64Url);
		if (imageRef) return { ...fields, imageRef };
		if (inline.size >= HISTORY_LIMITS.images) throw new Error('Too many images in one history export.');
		const key = 'i' + inline.size;
		inline.set(base64Url, key);
		return { ...fields, base64Url, imageRef: key };
	}
	const records = messages.map(({ toolCalls, children: _children, completionId: _completionId, ...message }) =>
		JSON.stringify({
			type: SessionRecordType.MESSAGE,
			message: { ...message, extra: message.extra?.map(writeAttachment),
				toolCalls: toolCalls ? JSON.parse(toolCalls) as unknown : undefined }
		})
	);
	return [header, ...records].join('\n');
}
