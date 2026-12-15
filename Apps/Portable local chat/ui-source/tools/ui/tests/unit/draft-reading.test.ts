import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createDraft, planTable, type DraftRequest } from '$lib/graphics/draft-engine';
import { mergeLines, printBounds } from '$lib/graphics/draft-focus';
import { track } from '$lib/graphics/progress';
import { loadGraphic } from '$lib/graphics/files';

vi.mock('$lib/utils/api-headers', () => ({getJsonHeaders: () => ({})}));
vi.mock('$lib/graphics/files', () => ({loadGraphic: vi.fn()}));
// Grid detection reads canvas pixels. The unit suite exercises model retries and OCR alignment.
vi.mock('$lib/graphics/blank-grid', () => ({ locateBlankGrid: vi.fn() }));
vi.mock('$lib/graphics/document-reader', () => ({
	documentPreview: (_: unknown, crop: unknown) => crop ? 'detail' : 'overview'
}));
vi.mock('$lib/graphics/draft-focus', async importOriginal => ({
	...await importOriginal<typeof import('$lib/graphics/draft-focus')>(),
	printBounds: vi.fn(() => ({x: 2000, y: 3000, width: 1100, height: 1020}))
}));
vi.mock('$lib/graphics/ocr-lines', () => ({
	recognizeLines: (_: unknown, crop: unknown) => crop ? lines : []
}));

const request: DraftRequest = {
	kind: 'table',
	italian: true,
	needsPoint: false,
	expectedRows: 1,
	instruction: 'Aggiungi alla tabella una riga con articolo Matite, codice MT123, quantità 15, scaffale B07.'
};
const answer = {
	columns: ['Articolo', 'Codice', 'Quantita', 'Scaffale'],
	rows: [['Carta', 'CA104', '12', 'A12'], ['Nastro', 'NA208', '6', 'B07']],
	additions: [['Matite', 'MT123', 15, 'B07']]
};
const lines = [answer.columns, ...answer.rows].flatMap((row, i) => row.map((text, j) => ({
	id: 4 * i + j, text, confidence: 0.95,
	box: {x: 2200 + 150 * j, y: 3450 + 80 * i - 3 * j, width: 85, height: 25}
})));
const fetchMock = vi.fn();
const respond = (obj: unknown, finish_reason = 'stop') => Response.json({
	choices: [{finish_reason, message: {content: JSON.stringify(obj)}}]
});
const file = new File([], 'sample.png');
const options = () => ({limit: 4, timeout: new AbortController().signal, enabled: () => true, onRead: vi.fn()});

beforeEach(() => {
	vi.stubGlobal('fetch', fetchMock.mockReset());
	vi.mocked(loadGraphic).mockResolvedValue({
		canvas: {width: 5100, height: 7020} as HTMLCanvasElement
	});
});
afterEach(() => { vi.unstubAllGlobals(); });

describe('local table drafts', () => {
	it('accepts an exact integer and a missing default append index', () => {
		const plan = planTable(answer, request);
		expect(plan.additions[0]).toEqual(['Matite', 'MT123', '15', 'B07']);
		expect(plan.insertAt).toBe(2);
	});

	it.each([
		[['Matite', 'MT123', '', 'B07'], 'Quantita'],
		[['Matite', 'B07', '15', 'MT123'], 'Codice'],
		[['Matite', 'MT123', '150', 'B07'], 'Quantita'],
		[['Matite', 'MT123', '15'], '3/4']
	])('rejects changed or dropped values and identifies the field', (row, detail) => {
		expect(() => planTable({...answer, additions: [row]}, request)).toThrow(detail);
	});

	it('handles blank margins in Light and maps the point to the correct row', async () => {
		fetchMock.mockResolvedValueOnce(respond(answer));
		const main = new AbortController();
		const phases: string[] = [];
		const opts = {...options(), limit: 1};
		track(main.signal, (label, detail) => phases.push(label + detail));
		const point = {x: 2550 / 5100, y: 3540 / 7020};
		const {draft} = await createDraft(file, request, point, 'local', main.signal, opts);
		expect(draft).toMatchObject({kind: 'table', insertAt: 1, placement: {slope: -0.02}});
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(fetchMock.mock.calls[0][1].body).toContain('x=500, y=529');
		expect(fetchMock.mock.calls[0][1].body).toContain('detail');
		expect(phases.join(' ')).not.toMatch(/Matite|MT123|Nastro/);
	});

	it('increases the response budget when the first answer is truncated', async () => {
		vi.mocked(printBounds).mockReturnValueOnce({x: 0, y: 0, width: 4900, height: 6100});
		fetchMock.mockResolvedValueOnce(respond({}, 'length')).mockResolvedValueOnce(respond(answer));
		await createDraft(file, request, null, 'local', new AbortController().signal, options());
		const budgets = fetchMock.mock.calls.map(([, init]) => JSON.parse(init.body).max_tokens);
		expect(budgets[1]).toBeGreaterThan(budgets[0]);
		expect(fetchMock.mock.calls[0][1].body).toContain('overview');
		expect(fetchMock.mock.calls[1][1].body).toContain('detail');
	});

	it('reports a missing heading instead of silently losing the shelf', () => {
		expect(() => planTable({...answer, columns: ['Articolo','Codice','Quantità','Note']}, request))
			.toThrow('scaffale');
	});

	it('recovers an invalid first response and preserves the heading values before here', async () => {
		const req: DraftRequest = { ...request, needsPoint: true, instruction: request.instruction.slice(0, -1) + ' qui.' };
		fetchMock.mockResolvedValueOnce(respond({unclear:true})).mockResolvedValueOnce(respond({unclear:true})).mockResolvedValueOnce(respond(answer));
		const opts = options();
		const {draft} = await createDraft(file, req, {x:2550 / 5100, y:3540 / 7020}, 'local', new AbortController().signal, opts);
		expect(draft).toMatchObject({kind:'table', insertAt:1});
		expect(opts.onRead).toHaveBeenLastCalledWith(3, 4);
	});

	it('keeps the most specific error after exhausting the four different reading strategies', async () => {
		fetchMock.mockResolvedValueOnce(respond({...answer, additions:[['Matite','MT123','','B07']]}))
			.mockImplementation(() => respond({unclear:true}));
		await expect(createDraft(file, request, null, 'local', new AbortController().signal, {...options(),limit:16}))
			.rejects.toThrow('Quantita');
		expect(fetchMock).toHaveBeenCalledTimes(4);
	});

	it.each([{limit: 1, enabled: true}, {limit: 16, enabled: false}])('respects limits and the refinement switch', async ({limit, enabled}) => {
		fetchMock.mockResolvedValueOnce(respond({unclear: true}));
		await expect(createDraft(file, request, null, 'local', new AbortController().signal,
			{...options(), limit, enabled: () => enabled})).rejects.toThrow();
		expect(fetchMock).toHaveBeenCalledTimes(1);
	});

	it('stops immediately if the operator cancels or the time limit expires', async () => {
		for (const user of [true, false]) {
			const main = new AbortController(), timer = new AbortController();
			fetchMock.mockImplementationOnce(() => {
				(user ? main : timer).abort();
				return respond(answer);
			});
			await expect(createDraft(file, request, null, 'local', main.signal, {...options(), timeout: timer.signal}))
				.rejects.toThrow(user ? /abort/i : /Tempo di lettura/);
		}
		expect(fetchMock).toHaveBeenCalledTimes(2);
	});

	it('never retries HTTP or context failures as if they were visual errors', async () => {
		fetchMock.mockResolvedValueOnce(Response.json({error: {message: 'context size'}}, {status: 400}));
		await expect(createDraft(file, request, null, 'local', new AbortController().signal, options()))
			.rejects.toThrow('Contesto');
		expect(fetchMock).toHaveBeenCalledTimes(1);
	});

	it('preserves original page coordinates without duplicating OCR detections', () => {
		const merged = mergeLines(lines, [lines[3], lines[1]]);
		expect(merged).toHaveLength(lines.length);
		expect(new Set(merged.map(l => l.id)).size).toBe(lines.length);
		expect(merged.map(l => l.box)).toContainEqual(lines[1].box);
	});
});
