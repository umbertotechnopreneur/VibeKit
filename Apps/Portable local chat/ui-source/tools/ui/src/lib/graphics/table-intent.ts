const it = {
	preface: /^(?:per favore,? )?(?:mi )?(?:(?:puoi|potresti|vorrei) )?/i,
	action: /^(?:aggiungi|aggiungere|inserisci|inserire|accoda|accodare)(?:mi)? /i,
	location: /^(?:(?:(?:alla|nella|sulla|in|a|su) (?:questa )?tabella|qui|qua|in questo punto)[ ,]+)+/i,
	row: /^(?:(?:una|un['’]altra|delle|due|tre|più|\d+) )?(?:nuov[ae] |altr[ae] )?rig(?:a|he)\b/i,
	content: /^(?:di|con|per|contenent[ei]|vuot[ae]|qui|qua|prima|dopo|sopra|sotto|in|tra|fra)\b/i
};

const en = {
	preface: /^(?:(?:can|could|would) you )?(?:please )?/i,
	action: /^(?:add|insert|append) /i,
	location: /^(?:(?:(?:to|in|on) (?:the |this )?table|here|at this (?:spot|point))[ ,]+)+/i,
	row: /^(?:(?:a|another|one|two|three|some|several|\d+) )?(?:new |more )?(?:table )?(?:rows?|lines?)\b/i,
	content: /^(?:of|with|for|containing|before|after|above|below)\b/i
};

/** Route an explicit table request without interpreting the proposed cell values. */
export function parseTableIntent(prompt: string): { italian: boolean; needsPoint: boolean } | null {
	const request = prompt.trim().replace(/\s+/g, ' ');
	const needsPoint = /\b(?:qui|qua|in questo punto|here|at this (?:spot|point))\b/i.test(request);
	const command = request.match(/^\/(table|tabella)(?:\s|:|$)/i);
	if (command) return { italian: command[1].toLowerCase() === 'tabella', needsPoint };

	const language = [it, en].find(({ preface, action }) => action.test(request.replace(preface, '')));
	if (!language) return null;
	const italian = language === it;
	const instruction = request.replace(language.preface, '').replace(language.action, '');

	// A location can precede the row, e.g. "aggiungi qui nella tabella una riga".
	const body = instruction.replace(language.location, '');
	const row = body.match(language.row);
	if (!row) return null;

	// "Riga" and "line" can also refer to drawn strokes.
	const tail = body.slice(row[0].length).trimStart();
	const explicit = /\b(?:tabella|table|rows?)\b/i.test(instruction) || (italian && /^[.?!]*$/.test(tail));
	if (!explicit && !language.content.test(tail) && !/^[:"'«“]/.test(tail)) return null;
	return { italian, needsPoint };
}
