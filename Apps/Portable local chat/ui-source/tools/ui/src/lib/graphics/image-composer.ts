import type { DatabaseMessageExtraImageFile } from '$lib/types';
import type { ImageRecipe } from '$lib/types/chat';

export const imageComposerKey = Symbol('image-composer');
export interface ImageComposer {
	attach: (image: DatabaseMessageExtraImageFile) => Promise<void>;
	reuse: (recipe: ImageRecipe) => Promise<void>;
}
