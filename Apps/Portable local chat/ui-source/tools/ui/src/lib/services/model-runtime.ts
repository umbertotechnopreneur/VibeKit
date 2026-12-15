import { creativeStatus, imageActivity } from '$lib/graphics/image-jobs';
import { report } from '$lib/graphics/progress';

const runtimeLock = 'portable-local-chat:model-memory';
const maxImageWait = 32 * 60_000;

function delay(signal?: AbortSignal, ms = 650) {
	signal?.throwIfAborted();
	return new Promise<void>((resolve, reject) => {
		const timer = setTimeout(() => {
			signal?.removeEventListener('abort', cancel);
			resolve();
		}, ms);
		function cancel() {
			clearTimeout(timer);
			reject(signal?.reason);
		}
		signal?.addEventListener('abort', cancel, { once: true });
	});
}

async function waitForImageWorker(signal?: AbortSignal, onWait?: () => void) {
	const deadline = Date.now() + maxImageWait;
	let active = false;
	let missed = 0;
	while (true) {
		signal?.throwIfAborted();
		const probe = AbortSignal.timeout(1300);
		const running = await imageActivity(signal ? AbortSignal.any([signal, probe]) : probe)
			.catch(() => undefined);
		signal?.throwIfAborted();
		if (running === false || (running === undefined && !active)) return;
		if (running === true) {
			if (!active) onWait?.();
			active = true;
			missed = 0;
		} else if (++missed >= 4) {
			throw new Error('The image worker stopped responding. Check the launcher before retrying.');
		}
		if (Date.now() >= deadline) throw new Error('An image is still being rendered. Stop it or try again later.');
		await delay(signal);
	}
}

function locks() {
	return globalThis.location?.hostname === '127.0.0.1' ? globalThis.navigator?.locks : undefined;
}

/** Share GPU time across chat tabs. Recoverable image jobs also survive a tab reload. */
export function withChatRuntime<T>(signal: AbortSignal | null | undefined, task: () => Promise<T>): Promise<T> {
	const run = async () => {
		if (globalThis.location?.hostname === '127.0.0.1') await waitForImageWorker(signal ?? undefined);
		signal?.throwIfAborted();
		return task();
	};
	const coordinator = locks();
	return coordinator ? coordinator.request(runtimeLock, { mode: 'shared', signal: signal ?? undefined }, run) : run();
}

async function waitForCapacity(signal: AbortSignal, requestedSide?: number) {
	const initial = await creativeStatus(signal);
	if (!initial.chatIdleSeconds || initial.chatIdleSeconds > 120) return;
	const requested = initial.backend === 'cuda' && initial.budget?.source !== 'fallback' &&
		initial.budget?.ramFreeMiB !== undefined ? requestedSide : undefined;
	const needsRoom = (status: typeof initial) => !!status.budget?.blockReason ||
		!!requested && (status.budget?.autoMaxSide ?? 1024) < requested;
	if (!needsRoom(initial)) return;
	const deadline = Date.now() + (initial.chatIdleSeconds + 4) * 1000;
	while (Date.now() < deadline) {
		const probe = AbortSignal.any([signal, AbortSignal.timeout(1200)]);
		try {
			const response = await fetch('./props', { cache: 'no-store', signal: probe });
			const props = await response.json();
			if (!response.ok || typeof props?.is_sleeping !== 'boolean') return;
			if (props.is_sleeping) {
				// Refresh the short-lived worker sample after llama has freed the GPU.
				await delay(signal, 3200);
				return;
			}
		} catch {
			signal.throwIfAborted();
			return;
		}
		report(signal, 'Waiting for the chat model to release memory');
		await delay(signal, 1900);
		if (!needsRoom(await creativeStatus(signal))) return;
	}
}

export function withImageRuntime<T>(signal: AbortSignal, task: () => Promise<T>, requestedSide?: number): Promise<T> {
	const waiting = () => report(signal, 'Waiting for the local models');
	const run = async () => {
		await waitForImageWorker(signal, waiting);
		await waitForCapacity(signal, requestedSide);
		signal.throwIfAborted();
		return task();
	};
	const coordinator = locks();
	if (!coordinator) return run();
	waiting();
	return coordinator.request(runtimeLock, { mode: 'exclusive', signal }, run);
}

/** Warming a cache is optional. Skip it when another model is using the GPU. */
export async function prewarmIdleChat(signal: AbortSignal | undefined, warm: () => Promise<void>) {
	const run = async () => {
		if (globalThis.location?.hostname === '127.0.0.1') {
			const probe = AbortSignal.timeout(450);
			const combined = signal ? AbortSignal.any([signal, probe]) : probe;
			if (await imageActivity(combined).catch(() => undefined)) return;
		}
		signal?.throwIfAborted();
		await warm();
	};
	const coordinator = locks();
	if (coordinator) await coordinator.request(runtimeLock, { mode: 'shared', ifAvailable: true }, async granted => {
		if (granted && !signal?.aborted) await run();
	});
	else await run();
}
