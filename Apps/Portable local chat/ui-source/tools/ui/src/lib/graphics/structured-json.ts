import { API_CHAT } from '$lib/constants/api-endpoints.constants';
import { withChatRuntime } from '$lib/services/model-runtime';
import { getJsonHeaders } from '$lib/utils/api-headers';
import { report } from './progress';

export type ModelSchema = { name: string; schema: Record<string, unknown> };
type Request = {
	image?: string | string[] | null;
	system: string;
	instruction: string;
	model: string;
	maxTokens: number;
	italian: boolean;
	signal: AbortSignal;
	main?: AbortSignal;
	timeoutMs?: number;
	schema?: ModelSchema;
};

export function objectSchema(properties: Record<string, unknown>) {
	return { type: 'object', properties, required: Object.keys(properties), additionalProperties: false };
}

export class ModelJsonError extends Error {
	constructor(readonly code: 'short' | 'json', it: boolean) {
		super(code === 'short'
			? (it ? 'Il modello locale ha interrotto la risposta.' : 'The local model stopped before finishing its response.')
			: (it ? 'Risposta del modello locale non valida.' : 'Invalid response from the local model.'));
	}
}

// Constrain decoding at the server. Callers still validate the returned values
// against the user's request, attachments and the tools they can actually run.
export async function readStructuredJson({
	image, system, instruction, model, maxTokens, italian: it, signal, main = signal, schema, timeoutMs
}: Request): Promise<Record<string, unknown>> {
	signal.throwIfAborted();
	const { response, body } = await withChatRuntime(signal, async () => {
		const deadline = timeoutMs ? AbortSignal.any([signal, AbortSignal.timeout(timeoutMs)]) : signal;
		const response = await fetch(API_CHAT.COMPLETIONS, {
			method: 'POST', mode: 'same-origin', redirect: 'error', cache: 'no-store',
			headers: getJsonHeaders(), signal: deadline,
			body: JSON.stringify({
				model, stream: false, temperature: 0, max_tokens: maxTokens,
				chat_template_kwargs: { enable_thinking: false },
				response_format: schema
					? { type: 'json_schema', json_schema: { ...schema, strict: true } }
					: { type: 'json_object' },
				messages: [
					{ role: 'system', content: system },
					{ role: 'user', content: image ? [
						...[image].flat().map(url => ({ type: 'image_url', image_url: { url } })),
						{ type: 'text', text: instruction }
					] : instruction }
				]
			})
		});
		const body = await response.json().catch(() => null);
		deadline.throwIfAborted();
		return { response, body };
	});
	signal.throwIfAborted();
	if (!response.ok) {
		if (/context size|context length/i.test(body?.error?.message ?? ''))
			throw new Error(it
				? 'Contesto del modello insufficiente. Riduci la richiesta o aumenta il contesto dal launcher.'
				: 'Model context is too small. Shorten the request or increase context in the launcher.');
		throw new Error((it ? 'Controlla il modello locale. HTTP ' : 'Check the local model. HTTP ') + response.status);
	}
	report(main, it ? 'Controllo risposta del modello' : 'Checking the model response', 'JSON');
	const choice = body?.choices?.[0];
	const content = choice?.message?.content;
	if (choice?.finish_reason === 'length') throw new ModelJsonError('short', it);
	if (typeof content !== 'string' || content.length > 32000) throw new ModelJsonError('json', it);
	let result: unknown;
	try {
		result = JSON.parse(content.trim().replace(/^\x60{3}(?:json)?\s*|\s*\x60{3}$/gi, ''));
	} catch {
		throw new ModelJsonError('json', it);
	}
	if (!result || typeof result !== 'object' || Array.isArray(result)) throw new ModelJsonError('json', it);
	return result as Record<string, unknown>;
}
