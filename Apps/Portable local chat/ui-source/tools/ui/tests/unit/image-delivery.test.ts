import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ImageJobRecord } from '$lib/types/chat';
import { recoverImageTurn, stopImageTurn } from '$lib/graphics/image-orchestrator';
import { ImageCancellationUnconfirmed, ImageRecoveryPending } from '$lib/graphics/image-jobs';

const mocks = vi.hoisted(() => ({
	jobs: vi.fn(), commit: vi.fn(), requestCancellation: vi.fn(), receive: vi.fn(), submit: vi.fn(),
	cancel: vi.fn(), ack: vi.fn()
}));
vi.mock('$lib/services/database.service', () => ({
	DatabaseService: {
		getImageJobs: mocks.jobs, commitImageJob: mocks.commit, requestImageCancellation: mocks.requestCancellation
	}
}));
vi.mock('$lib/graphics/image-edit', () => ({ editImage: vi.fn() }));
vi.mock('$lib/graphics/image-request', () => ({
	imageContext: vi.fn(), planImageRequest: vi.fn(), ImageQuestion: class extends Error {}
}));
vi.mock('$lib/graphics/engines', () => ({ sdxlSelected: vi.fn() }));
vi.mock('$lib/graphics/image-generation', () => ({
	prepareGeneration: vi.fn(), startGeneration: mocks.submit, receiveGeneration: mocks.receive
}));
vi.mock('$lib/graphics/image-jobs', () => {
	class ImageJobCleanupError extends Error {}
	return {
		ImageJobCleanupError, ImageCancellationUnconfirmed: class extends ImageJobCleanupError {},
		ImageRecoveryPending: class extends Error {}, cancelImage: mocks.cancel, acknowledgeImage: mocks.ack
	};
});

const job: ImageJobRecord = {
	id: '0123456789abcdef0123456789abcdef', convId: 'original', messageId: 'answer',
	createdAt: Date.now(), model: 'local', kind: 'generate_image',
	italian: true, instruction: 'Crea una foto', prompt: 'Tea', aspect: 'auto'
};
const reply = { content: 'PNG', imageEdit: 'result', extra: [{ type: 'image', base64Url: 'data:image/png;base64,iVBORw0KGgo=' }] };
const recover = (signal = new AbortController().signal) => recoverImageTurn(job, true, signal);
const stop = () => stopImageTurn(job.convId, job.messageId);
const cancellingJob = { ...job, cancelRequested: true };

beforeEach(() => {
	vi.resetAllMocks();
	vi.stubGlobal('navigator', {});
	mocks.jobs.mockResolvedValue([job]);
	mocks.receive.mockResolvedValue(reply);
	mocks.commit.mockResolvedValue(true);
	mocks.requestCancellation.mockResolvedValue(cancellingJob);
});
afterEach(() => { vi.unstubAllGlobals(); });

describe('Recovering a pending image', () => {
	it('uses the original ID and releases after the storage transaction resolves', async () => {
		let finish!: (value: boolean) => void;
		mocks.commit.mockReturnValue(new Promise<boolean>(resolve => { finish = resolve; }));
		const pending = recover();
		await vi.waitFor(() => expect(mocks.commit).toHaveBeenCalledWith(job.id, reply));
		expect(mocks.ack).not.toHaveBeenCalled();
		finish(true);
		expect(await pending).toEqual({ reply });
		expect(mocks.ack).toHaveBeenCalledWith(job.id);
		expect(mocks.submit).not.toHaveBeenCalled();
		expect(mocks.cancel).not.toHaveBeenCalled();
	});

	it('keeps the PNG available if storage is full', async () => {
		mocks.commit.mockRejectedValue(new Error('No storage'));
		await expect(recover()).rejects.toThrow('No storage');
		expect(mocks.ack).not.toHaveBeenCalled();
		expect(mocks.cancel).not.toHaveBeenCalled();
	});

	it('preserves a receipt across a temporary outage', async () => {
		mocks.receive.mockRejectedValue(new ImageRecoveryPending('offline'));
		expect(await recover()).toMatchObject({ reply: { imageEdit: 'failed' } });
		expect(mocks.commit).not.toHaveBeenCalled();
		expect(mocks.ack).not.toHaveBeenCalled();
		expect(mocks.cancel).not.toHaveBeenCalled();
	});

	it('cancels only on explicit stop', async () => {
		const controller = new AbortController();
		controller.abort();
		expect(await recover(controller.signal)).toMatchObject({ reply: { imageEdit: 'cancelled' } });
		expect(mocks.cancel).toHaveBeenCalledWith(job.id);
		expect(mocks.ack).not.toHaveBeenCalled();
	});

	it('sends Stop immediately even while another tab holds the recovery lock', async () => {
		let openLock!: () => void;
		const unavailable = new Promise<void>(resolve => { openLock = resolve; });
		const request = vi.fn(async (_name: string, recoverWithLock: () => Promise<unknown>) => {
			await unavailable;
			return recoverWithLock();
		});
		vi.stubGlobal('navigator', { locks: { request } });
		const recovering = recover();
		const stopped = stop();
		try {
			expect(request).toHaveBeenCalledWith('image:' + job.messageId, expect.any(Function));
			await vi.waitFor(() => expect(mocks.cancel).toHaveBeenCalledWith(job.id));
			expect(mocks.receive).not.toHaveBeenCalled();
			expect(await stopped).toMatchObject({ reply: { imageEdit: 'cancelled' } });
			expect(mocks.requestCancellation).toHaveBeenCalledWith(job.convId, job.messageId);
			expect(mocks.commit).toHaveBeenCalledWith(job.id, expect.objectContaining({ imageEdit: 'cancelled' }), true);
			expect(mocks.ack).not.toHaveBeenCalled();
			mocks.jobs.mockResolvedValue([]);
		} finally {
			openLock();
			await recovering;
		}
	});

	it('preserves the cancellation receipt when the worker reply is lost and retries after reload', async () => {
		mocks.cancel.mockRejectedValueOnce(new ImageCancellationUnconfirmed('Request interrupted'));
		expect(await stop()).toMatchObject({ reply: { imageEdit: 'failed' } });
		expect(mocks.commit).not.toHaveBeenCalled();
		expect(mocks.ack).not.toHaveBeenCalled();

		expect(await recoverImageTurn(cancellingJob, true, new AbortController().signal))
			.toMatchObject({ reply: { imageEdit: 'cancelled' } });
		expect(mocks.cancel).toHaveBeenCalledTimes(2);
		expect(mocks.receive).not.toHaveBeenCalled();
		expect(mocks.commit).toHaveBeenCalledExactlyOnceWith(
			job.id, expect.objectContaining({ imageEdit: 'cancelled' }), true
		);
	});

	it('cannot deliver a finished PNG after Stop has claimed the receipt', async () => {
		mocks.jobs.mockResolvedValueOnce([job]).mockResolvedValueOnce([cancellingJob]);
		mocks.commit.mockResolvedValueOnce(false);
		expect(await recover()).toMatchObject({ reply: { imageEdit: 'cancelled' } });
		expect(mocks.receive).toHaveBeenCalledTimes(1);
		expect(mocks.cancel).toHaveBeenCalledWith(job.id);
		expect(mocks.ack).not.toHaveBeenCalled();
		expect(mocks.commit).toHaveBeenLastCalledWith(
			job.id, expect.objectContaining({ imageEdit: 'cancelled' }), true
		);
	});

	it('leaves a completed or removed message alone', async () => {
		mocks.jobs.mockResolvedValue([]);
		expect(await recover()).toEqual({});
		expect(mocks.receive).not.toHaveBeenCalled();
		expect(mocks.commit).not.toHaveBeenCalled();
	});
});
