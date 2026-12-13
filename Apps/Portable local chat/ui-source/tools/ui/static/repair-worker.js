// The optional runtime lives beside the built UI, outside the source bundle.
// The host submits one tile at a time and terminates the worker at the end
// of the chat turn, including on cancellation. All tiles share the weights.
let engine;
async function loadEngine() {
	self.postMessage({ stage: 'Loading ONNX runtime' });
	const ort = await import('./repair/ort.js');
	ort.env.wasm.numThreads = 1;
	ort.env.wasm.wasmPaths = { wasm: new URL('./repair/ort-wasm-simd-threaded.wasm', self.location.href).href };
	self.postMessage({ stage: 'Loading background model' });
	const session = await ort.InferenceSession.create(new URL('./repair/lama.onnx', self.location.href).href, {
		executionProviders: ['wasm']
	});
	return { ort, session };
}

self.onmessage = async ({ data: { image, mask } }) => {
	try {
		const { ort, session } = await (engine ??= loadEngine());
		self.postMessage({stage:'Reconstructing texture'});const output = await session.run({
			image: new ort.Tensor('float32', image, [1, 3, 512, 512]),
			mask: new ort.Tensor('float32', mask, [1, 1, 512, 512])
		});
		const values = output[session.outputNames[0]].data;
		if (values.length !== 3 * 512 * 512) throw new Error('Unexpected repair output.');
		const pixels = Uint8ClampedArray.from(values);
		self.postMessage({pixels}, [pixels.buffer]);
	} catch (error) {
		self.postMessage({error: String(error).slice(0, 300)});
	}
};
