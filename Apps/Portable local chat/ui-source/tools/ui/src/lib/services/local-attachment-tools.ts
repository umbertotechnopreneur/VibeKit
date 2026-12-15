import {
	LOCAL_DOCUMENT_MAX_BYTES,
	LOCAL_TABLE_MAX_BYTES,
	isLocalScanMimeType,
	localTableMimeType
} from '$lib/constants/local-attachment-formats';
import { AttachmentType, BuiltInTool, MessageRole } from '$lib/enums';
import { executeLocalTable, localTableProperties } from './local-tables';
import type { AgenticFlowParams } from '$lib/types/agentic';
import type { DatabaseMessageExtra } from '$lib/types/database';
import type { OpenAIToolDefinition, ToolExecutionResult } from '$lib/types/mcp';

const maxAdvertisedFiles = 24;
const documentTool = BuiltInTool.BROWSER_READ_DOCUMENT;
const tableTool = BuiltInTool.BROWSER_ANALYZE_TABLE;
type AttachmentTool = typeof documentTool | typeof tableTool;

const fileProperty = { type: 'string', description: 'The attachment ID listed by this tool.' };

export const localAttachmentToolDefinitions: OpenAIToolDefinition[] = [
	{
		type: 'function',
		function: {
			name: documentTool,
			description: 'Read or search a PDF or scan attached to this chat. Uses offline OCR for scans and returns page numbers. Continue from nextPage when present. Cite the filename and page when using an excerpt.',
			parameters: {
				type: 'object',
				properties: {
					file: fileProperty,
					query: { type: 'string', maxLength: 200, description: 'Optional exact phrase, matched case-insensitively with normalized whitespace. Omit to read text.' },
					start_page: { type: 'integer', minimum: 1, description: 'First page, starting at 1.' },
					end_page: { type: 'integer', minimum: 1, description: 'Last page, inclusive.' },
					force_ocr: { type: 'boolean', description: 'Use OCR even if the PDF has a text layer.' }
				},
				required: ['file'],
				additionalProperties: false
			}
		}
	},
	{
		type: 'function',
		function: {
			name: tableTool,
			description: 'Inspect, filter, count or sum rows in an attached Excel workbook (.xlsx) or CSV. Start with inspect to find exact sheet and column names. Compare periods by grouping rows.',
			parameters: {
				type: 'object',
				properties: { file: fileProperty, ...localTableProperties },
				required: ['file', 'operation'],
				additionalProperties: false
			}
		}
	}
];

interface AttachmentInput {
	tool: AttachmentTool;
	name: string;
	mimeType: string;
	base64?: string;
	text?: string;
}

function getAttachmentInput(extra: DatabaseMessageExtra): AttachmentInput | undefined {
	const { name } = extra;
	switch (extra.type) {
		case AttachmentType.PDF:
			if (extra.base64Data) return { tool: documentTool, name, mimeType: 'application/pdf', base64: extra.base64Data };
			break;
		case AttachmentType.IMAGE: {
			const header = /^data:(image\/[\w.+-]+);base64,/i.exec(extra.base64Url);
			if (header && isLocalScanMimeType(header[1])) {
				return { tool: documentTool, name, mimeType: header[1], base64: extra.base64Url.slice(header[0].length) };
			}
			break;
		}
		case AttachmentType.TABLE: {
			const mimeType = localTableMimeType(name);
			if (mimeType) return { tool: tableTool, name, mimeType, base64: extra.base64Data };
			break;
		}
		case AttachmentType.TEXT:
		case AttachmentType.LEGACY_CONTEXT:
			if (/\.csv$/i.test(name)) return { tool: tableTool, name, mimeType: 'text/csv', text: extra.content };
			break;
	}
}

function decodeAttachment(input: AttachmentInput, signal?: AbortSignal): Blob {
	const { base64, mimeType, text } = input;
	if (!base64) return new Blob([text ?? ''], { type: mimeType });
	const limit = input.tool === tableTool ? LOCAL_TABLE_MAX_BYTES : LOCAL_DOCUMENT_MAX_BYTES;
	const padding = base64.endsWith('==') ? 2 : base64.endsWith('=') ? 1 : 0;
	const length = Math.floor(base64.length * 3 / 4) - padding;
	if (length <= 0 || length > limit) throw new Error('The attachment exceeds the file size limit for this tool.');
	const bytes = new Uint8Array(length);
	let position = 0;
	for (let start = 0; start < base64.length; start += 65536) {
		signal?.throwIfAborted();
		const chunk = atob(base64.slice(start, start + 65536));
		for (let i = 0; i < chunk.length; i++) bytes[position++] = chunk.charCodeAt(i);
	}
	if (position !== length) throw new Error('The attachment contains invalid binary data.');
	return new Blob([bytes], { type: mimeType });
}

export function isLocalAttachmentTool(name: string): name is AttachmentTool {
	return name === documentTool || name === tableTool;
}

/** Bind tool calls to user files on the branch used for this completion. */
export function bindLocalAttachmentTools(
	tools: OpenAIToolDefinition[],
	messages: AgenticFlowParams['messages']
) {
	const files = new Map<string, AttachmentInput>();
	const scopedTools = tools.flatMap((tool) => {
		const name = tool.function.name;
		if (!isLocalAttachmentTool(name)) return [tool];
		const candidates: AttachmentInput[] = [];
		for (let i = messages.length - 1; i >= 0 && candidates.length < maxAdvertisedFiles; i--) {
			const message = messages[i];
			if (!('extra' in message) || message.role !== MessageRole.USER) continue;
			for (const extra of message.extra ?? []) {
				const input = getAttachmentInput(extra);
				if (input?.tool === name) candidates.push(input);
				if (candidates.length >= maxAdvertisedFiles) break;
			}
		}
		if (!candidates.length) return [];
		const available = candidates.map((input, index) => {
			const id = `${name === documentTool ? 'document' : 'table'}-${index + 1}`;
			files.set(id, input);
			return { id, name: input.name.slice(0, 180) };
		});
		const parameters = tool.function.parameters;
		return [{
			...tool,
			function: {
				...tool.function,
				parameters: {
					...parameters,
					properties: {
						...parameters.properties as Record<string, unknown>,
						file: { ...fileProperty, enum: available.map(({ id }) => id), description: `Available attachments: ${JSON.stringify(available)}` }
					}
				}
			}
		}];
	});

	async function execute(name: AttachmentTool, params: Record<string, unknown>, signal?: AbortSignal): Promise<ToolExecutionResult> {
		const input = typeof params.file === 'string' ? files.get(params.file) : undefined;
		if (!input || input.tool !== name) {
			return { content: 'Choose an attachment ID from the available files for this tool.', isError: true };
		}
		signal?.throwIfAborted();
		const file = decodeAttachment(input, signal);
		if (name === tableTool) {
			return { content: JSON.stringify(await executeLocalTable(file, input.name, params, signal)), isError: false };
		}
		const { readLocalDocument } = await import('$lib/tools/local-pdf');
		const result = await readLocalDocument(file, input.name, {
			query: typeof params.query === 'string' ? params.query : undefined,
			startPage: typeof params.start_page === 'number' ? params.start_page : undefined,
			endPage: typeof params.end_page === 'number' ? params.end_page : undefined,
			forceOcr: params.force_ocr === true,
			signal
		});
		return { content: JSON.stringify(result), isError: false };
	}

	return { execute, tools: scopedTools };
}
