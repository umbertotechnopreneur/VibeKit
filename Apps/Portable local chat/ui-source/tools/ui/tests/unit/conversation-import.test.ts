import { NEWLINE } from '$lib/constants';
import { AttachmentType, MessageRole, MessageType } from '$lib/enums';
import { writeConversationHistory } from '$lib/services/conversation-history-format';
import { ConversationTransferService } from '$lib/services/conversation-transfer.service';
import type { ExportedConversation } from '$lib/types/database';
import { strToU8, zipSync } from 'fflate';
import { describe, expect, it } from 'vitest';

function makeSession(id: string): ExportedConversation {
	return {
		conv: { currNode: `${id}-msg`, id, lastModified: 0, name: `Chat ${id}` },
		messages: [
			{
				children: [],
				content: `hello from ${id}`,
				convId: id,
				id: `${id}-msg`,
				parent: null,
				role: MessageRole.USER,
				timestamp: 0,
				type: MessageType.TEXT
			}
		]
	} as unknown as ExportedConversation;
}

/**
 * `parseImportFile` detects the format from the file contents. iOS has no UTI
 * for `.jsonl`, so the picker cannot filter on it and the filename carries no
 * guarantee: a JSONL export must import under any name.
 */
describe('ConversationTransferService.parseImportFile', () => {
	it('imports a JSONL export whose name has no meaningful extension', async () => {
		const jsonl = ConversationTransferService.serializeSessionToJsonl(makeSession('a'));
		const sessions = await ConversationTransferService.parseImportFile(new File([jsonl], 'export'));

		expect(sessions).toHaveLength(1);
		expect(sessions[0].conv.id).toBe('a');
		expect(sessions[0].messages[0].content).toBe('hello from a');
	});

	it('imports several sessions from one JSONL file', async () => {
		const jsonl = [makeSession('a'), makeSession('b')]
			.map((session) => ConversationTransferService.serializeSessionToJsonl(session))
			.join(NEWLINE);
		const sessions = await ConversationTransferService.parseImportFile(
			new File([jsonl], 'export.txt')
		);

		expect(sessions.map((session) => session.conv.id)).toEqual(['a', 'b']);
	});

	it('imports a ZIP archive whose name has no meaningful extension', async () => {
		const zipped = zipSync({
			'a.jsonl': strToU8(ConversationTransferService.serializeSessionToJsonl(makeSession('a'))),
			'b.jsonl': strToU8(ConversationTransferService.serializeSessionToJsonl(makeSession('b')))
		});
		const sessions = await ConversationTransferService.parseImportFile(
			new File([zipped], 'archive')
		);

		expect(sessions.map((session) => session.conv.id).sort()).toEqual(['a', 'b']);
	});

	it('recovers a binary PNG shared across conversations in an app ZIP', async () => {
		const bytes = new Uint8Array(Buffer.from(
			'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aVmwAAAAASUVORK5CYII=',
			'base64'
		));
		const base64Url = 'data:image/png;base64,' + Buffer.from(bytes).toString('base64');
		const name = 'images/i0.png';
		const first = makeSession('a');
		const second = makeSession('b');
		for (const data of [first, second]) {
			const message = data.messages[0];
			message.extra = [{ type: AttachmentType.IMAGE, name: 'photo.png', base64Url }];
			message.imageGeneration = { maxSide: 768, seed: 21, strength: 0.57, aspect: '16:9' };
		}
		const zip = zipSync({
			'a.jsonl': strToU8(writeConversationHistory(first, () => name)),
			'b.jsonl': strToU8(writeConversationHistory(second, () => name)),
			[name]: [bytes, { level: 0 }]
		});

		const sessions = await ConversationTransferService.parseImportFile(new File([zip], 'archive.zip'));
		expect(sessions.map(session => session.conv.id).sort()).toEqual(['a', 'b']);
		for (const session of sessions) {
			expect(session.messages[0].extra?.[0]).toMatchObject({ base64Url });
			expect(session.messages[0].imageGeneration).toEqual(first.messages[0].imageGeneration);
		}
	});

	it('rejects extra files outside the history archive format', async () => {
		const zip = zipSync({
			'a.jsonl': strToU8(ConversationTransferService.serializeSessionToJsonl(makeSession('a'))),
			'notes.txt': strToU8('not a history entry')
		});
		await expect(ConversationTransferService.parseImportFile(new File([zip], 'archive.zip')))
			.rejects.toThrow('invalid, duplicate or oversized history entry');
	});

	it('accepts version 1 JSONL history', async () => {
		const [header, ...messages] = ConversationTransferService.serializeSessionToJsonl(makeSession('a')).split('\n');
		const jsonl = [JSON.stringify({ ...JSON.parse(header), version: 1 }), ...messages].join('\n');
		const sessions = await ConversationTransferService.parseImportFile(new File([jsonl], 'export.jsonl'));
		expect(sessions).toHaveLength(1);
		expect(sessions[0].conv.id).toBe('a');
	});

	it.each([
		{ shape: 'object', history: makeSession('a') },
		{ shape: 'array', history: [makeSession('a')] }
	])('rejects an unversioned upstream JSON $shape', async ({ history }) => {
		await expect(ConversationTransferService.parseImportFile(new File([JSON.stringify(history)], 'export.json')))
			.rejects.toThrow();
	});

	it('rejects a file that holds neither format', async () => {
		await expect(
			ConversationTransferService.parseImportFile(new File(['not an export'], 'export.jsonl'))
		).rejects.toThrow();
	});
});
