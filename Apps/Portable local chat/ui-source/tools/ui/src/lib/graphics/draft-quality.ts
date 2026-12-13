export const levels = [
	{ name: 'Light', loops: 1, seconds: 60 },
	{ name: 'High', loops: 4, seconds: 60 },
	{ name: 'Extra', loops: 8, seconds: 120 },
	{ name: 'Insane', loops: 16, seconds: 240 }
] as const;

export type Quality = typeof levels[number];
export const defaultQuality = levels[1];
const key = 'portable.drafts.quality';

export function loadQuality(): Quality {
	try {
		const saved = localStorage.getItem(key);
		return levels.find(level => level.name === saved) ?? defaultQuality;
	} catch { return defaultQuality; }
}

export function saveQuality(level: Quality) {
	try {
		localStorage.setItem(key, level.name);
		return true;
	} catch { return false; }
}
