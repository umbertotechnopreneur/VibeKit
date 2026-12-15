export const LOCAL_TABLE_MAX_BYTES = 16 * 1024 * 1024;
export const LOCAL_DOCUMENT_MAX_BYTES = 100 * 1024 * 1024;

export function localTableMimeType(name: string): string | undefined {
	if (/\.xlsx$/i.test(name)) return 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';
	if (/\.csv$/i.test(name)) return 'text/csv';
}

export function isLocalScanMimeType(mimeType: string): boolean {
	return /^image\/(?:png|jpe?g|webp|gif|bmp)$/i.test(mimeType);
}

export function getLocalDocumentMimeType(name: string, mimeType: string): string {
	if (mimeType && mimeType !== 'application/octet-stream') return mimeType;
	const extension = name.match(/\.(pdf|jpe?g|png|gif|webp|bmp)$/i)?.[1]?.toLowerCase();
	if (!extension) return mimeType;
	if (extension === 'pdf') return 'application/pdf';
	return `image/${extension === 'jpg' ? 'jpeg' : extension}`;
}
