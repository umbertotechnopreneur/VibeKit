import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AttachmentType, MessageRole, MessageType } from '$lib/enums';
import { requestsOnlyGrayscale } from '$lib/graphics/image-adjustment';
import { ImageQuestion, imageContext, planImageRequest } from '$lib/graphics/image-request';
import type { DatabaseMessage } from '$lib/types/database';

vi.mock('$lib/utils/api-headers', () => ({ getJsonHeaders: () => ({}) }));
vi.mock('$lib/graphics/image-edit-plan', () => ({ planEditSteps: vi.fn() }));

const fetchMock = vi.fn();
const subject = 'Crea una foto 16:9 di una teiera rossa.';
function user(content: string): DatabaseMessage {
	return { content, role: MessageRole.USER, children: [], convId: 'chat', id: 'turn',
		parent: 'previous', timestamp: 1, type: MessageType.TEXT };
}
const result: DatabaseMessage = {
	...user('Immagine generata con SDXL'), id: 'previous', parent: 'original',
	role: MessageRole.ASSISTANT, imageEdit: 'result',
	extra: [{ type: AttachmentType.IMAGE, name: 'image.png', base64Url: 'data:image/png;base64,iVBORw0KGgo=' }]
};

async function plan(messages: DatabaseMessage[], response: object) {
	fetchMock.mockResolvedValueOnce(Response.json({
		choices: [{ finish_reason: 'stop', message: { content: JSON.stringify({
			language: 'it', source: null, instruction: subject,
			useOlderSource: false, aspect: 'auto', ...response
		}) } }]
	}));
	return planImageRequest(imageContext(messages)!, 'local', new AbortController().signal, true);
}

beforeEach(() => { vi.stubGlobal('fetch', fetchMock.mockReset()); });
afterEach(() => { vi.unstubAllGlobals(); });

describe('Image Gen intent routing', () => {
	it.each([true, false])('accepts a creative plan without document steps, explicit=%s', async explicit => {
		const message = user(subject);
		if (explicit) message.imageGeneration = {};
		const decision = await plan([message], { mode: 'generate_image' });
		expect(decision).toMatchObject({ mode: 'generate_image', aspect: '16:9' });
		const request = JSON.parse(fetchMock.mock.calls[0][1].body);
		expect(request.response_format.type).toBe('json_schema');
		expect(request.response_format.json_schema.schema.required).not.toContain('steps');
		expect(request.response_format.json_schema.schema.required).not.toContain('prompt');
		expect(fetchMock).toHaveBeenCalledTimes(1);
	});

	it('resolves an elliptical follow-up using the current branch result', async () => {
		const followup = user('Mettila in bianco e nero.');
		const messages = [result, followup];
		const decision = await plan(messages, { mode: 'transform_image', source: 0 });
		expect(decision).toMatchObject({ mode: 'transform_image', source: 0 });
		expect(imageContext(messages)?.images[0]).toBe(result.extra![0]);
		await expect(plan(messages, { mode: 'chat' })).rejects.toBeInstanceOf(ImageQuestion);
	});

	it('keeps a new scene independent of the previous picture', async () => {
		const request = { ...user('Crea una foto di Venezia'), imageGeneration: {} };
		expect(await plan([result, request], { mode: 'generate_image' }))
			.toMatchObject({ mode: 'generate_image', instruction: request.content });
	});

	it('allows advice without authorizing a render and releases stale image context', async () => {
		const advice = user('Come scrivo un prompt per una foto?');
		expect(await plan([result, advice], { mode: 'chat' })).toBeNull();
		expect(imageContext([result, advice, { ...user('Advice'), role: MessageRole.ASSISTANT }, user('Grazie')])).toBeNull();
	});

	it('rejects two conflicting operations', async () => {
		await expect(plan([user(subject)], { mode: 'generate_image', source: 0 })).rejects.toThrow();
		await expect(plan([user(subject)], { mode: 'generate_image', steps: [{}] })).rejects.toThrow();
	});

	it('uses the local grayscale converter only for an isolated conversion', () => {
		expect(requestsOnlyGrayscale('Mettila in bianco e nero.')).toBe(true);
		expect(requestsOnlyGrayscale('Convert this to grayscale.')).toBe(true);
		expect(requestsOnlyGrayscale('Mettila in bianco e nero e aggiungi una cornice.')).toBe(false);
		expect(requestsOnlyGrayscale('Come metterla in bianco e nero?')).toBe(false);
	});
});
