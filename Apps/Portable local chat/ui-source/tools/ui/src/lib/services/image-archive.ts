import { AttachmentType } from '$lib/enums';
import type { DatabaseMessage, DatabaseMessageExtra } from '$lib/types/database';
import type { Table } from 'dexie';

/** Only IndexedDB rows contain this multi-entry index. The UI receives ordinary attachments. */
export type StoredMessage = DatabaseMessage & { imageIds?: string[] };
export type ArchivedImage = { id: string; blob: Blob };
type ImageTables = { images: Table<ArchivedImage, string>; messages: Table<StoredMessage, string> };
type Attachments = { extra?: DatabaseMessageExtra[] };
type StoredAttachments = Attachments & Pick<StoredMessage, 'imageIds'>;

export function decodeInlineImage(url: string) {
	const header = /^data:(image\/[\w.+-]+);base64,/i.exec(url);
	if (!header) throw new Error('Only inline image attachments can be archived.');
	const chars = url.length - header[0].length - (url.endsWith('==') ? 2 : url.endsWith('=') ? 1 : 0);
	if (chars < 2 || chars % 4 === 1) throw new Error('Cannot archive an invalid image.');
	const bytes = new Uint8Array(Math.floor(chars * 3 / 4));
	let offset = 0;
	// Limit temporary strings even when a large, high-resolution photo is attached.
	for (let start = header[0].length; start < url.length; start += 65536) {
		const chunk = atob(url.slice(start, start + 65536));
		for (let i = 0; i < chunk.length; i++) bytes[offset++] = chunk.charCodeAt(i);
	}
	if (offset !== bytes.length) throw new Error('Cannot archive an invalid image.');
	return { bytes, mime: header[1].toLowerCase() };
}

/** Decode and hash before opening the write transaction. An imported ID is never trusted. */
export class ImageBatch {
	private readonly byUrl = new Map<string, ArchivedImage>();

	async stage(extra: DatabaseMessageExtra[] | undefined): Promise<StoredAttachments> {
		if (!extra?.some(file => file.type === AttachmentType.IMAGE)) return { extra };
		const refs: DatabaseMessageExtra[] = [];
		const ids = new Set<string>();
		for (const file of extra) {
			if (file.type !== AttachmentType.IMAGE) {
				refs.push(file);
				continue;
			}
			let entry = this.byUrl.get(file.base64Url);
			if (!entry) {
				const { bytes, mime } = decodeInlineImage(file.base64Url);
				const hash = await crypto.subtle.digest('SHA-256', bytes);
				const id = Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, '0')).join('');
				entry = { id, blob: new Blob([bytes], { type: mime }) };
				this.byUrl.set(file.base64Url, entry);
			}
			ids.add(entry.id);
			refs.push({ ...file, imageId: entry.id, base64Url: '', size: entry.blob.size });
		}
		return { extra: refs, imageIds: [...ids] };
	}

	/** Publish IDs only after the storage transaction commits. */
	identified(extra: DatabaseMessageExtra[] | undefined) {
		return extra?.map(file => file.type === AttachmentType.IMAGE
			? { ...file, imageId: this.byUrl.get(file.base64Url)!.id }
			: file);
	}

	/** Insert only missing blobs for the rows actually imported, excluding skipped conversations. */
	async persist(db: ImageTables, used?: ReadonlySet<string>): Promise<void> {
		if (!this.byUrl.size) return;
		const missing = new Map<string, ArchivedImage>();
		for (const image of this.byUrl.values()) {
			if (!used || used.has(image.id)) missing.set(image.id, image);
		}
		if (!missing.size) return;
		const existing = await db.images.where('id').anyOf([...missing.keys()]).primaryKeys();
		for (const id of existing) missing.delete(id);
		if (missing.size) await db.images.bulkAdd([...missing.values()]);
	}
}

/** Removing a branch must never drop an image still used by a different fork. */
export async function releaseImages(db: ImageTables, ids: Iterable<string>) {
	const unused = new Set(ids);
	if (!unused.size) return;
	const retained = await db.messages.where('imageIds').anyOf([...unused]).uniqueKeys();
	for (const id of retained) if (typeof id === 'string') unused.delete(id);
	if (unused.size) await db.images.bulkDelete([...unused]);
}

/** Snapshot the small message rows and their Blob handles in the same read transaction. */
export async function readImages(db: ImageTables, messages: StoredMessage[]) {
	const ids = new Set<string>();
	for (const message of messages) {
		for (const id of message.imageIds ?? []) ids.add(id);
		delete message.imageIds;
	}
	const images: ArchivedImage[] = [];
	if (ids.size) {
		for (const image of await db.images.bulkGet([...ids])) {
			if (!image) throw new Error('An image is missing from the local conversation archive.');
			images.push(image);
		}
	}
	return { messages, images };
}

/** Restore the existing display/LLM contract after the transaction, once per unique image. */
export async function displayMessages({ messages, images }: Awaited<ReturnType<typeof readImages>>) {
	if (!images.length) return messages;
	const urls = new Map<string, string>();
	for (const { id, blob } of images) {
		const url = await new Promise<string>((resolve, reject) => {
			const reader = new FileReader();
			reader.onload = () => resolve(reader.result as string);
			reader.onerror = () => reject(reader.error);
			reader.onabort = () => reject(new Error('Reading the archived image was interrupted.'));
			reader.readAsDataURL(blob);
		});
		urls.set(id, url);
	}
	for (const message of messages) {
		for (const file of message.extra ?? []) {
			if (file.type === AttachmentType.IMAGE && file.imageId && !file.base64Url) {
				const url = urls.get(file.imageId);
				if (!url) throw new Error('An attachment refers to a missing archived image.');
				file.base64Url = url;
			}
		}
	}
	return messages;
}
