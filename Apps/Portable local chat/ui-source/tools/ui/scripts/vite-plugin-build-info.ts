import { BUILD_CONFIG } from '../src/lib/constants/pwa.constants';
import { existsSync, writeFileSync } from 'node:fs';
import { resolve } from 'path';
import type { Plugin } from 'vite';

let processed = false;

const OUTPUT_DIR = process.env.LLAMA_UI_OUT_DIR ?? BUILD_CONFIG.OUTPUT_DIR;

/**
 * Write a UI build identifier independent of the bundled llama.cpp version.
 */
export function buildInfoPlugin(): Plugin {
	return {
		apply: 'build',
		closeBundle() {
			setTimeout(() => {
				try {
					if (processed) return;

					processed = true;

					const buildId = process.env.PORTABLE_CHAT_UI_BUILD ||
						new Date().toISOString().replace(/[-:.TZ]/g, '');
					const outDir = resolve(OUTPUT_DIR);
					const indexPath = resolve(outDir, 'index.html');

					if (!existsSync(indexPath)) return;

					const buildJsonPath = resolve(outDir, 'build.json');

					writeFileSync(buildJsonPath, JSON.stringify({ version: buildId }), 'utf-8');
					console.log(`Created build.json (UI build: ${buildId})`);
				} catch (error) {
					console.error('Failed to write build.json:', error);
				}
			}, 100);
		},
		name: 'llamacpp:build-info'
	};
}
