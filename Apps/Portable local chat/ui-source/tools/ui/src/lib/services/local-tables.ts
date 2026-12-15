import { readLocalTable, type LocalTableData } from './local-table-files';

export const localTableProperties = {
	operation: { type: 'string', enum: ['inspect', 'rows', 'sum', 'count'],
		description: 'Inspect sheet names, headers and a preview. Return rows, sum a numeric column, or count matching rows.' },
	sheet: { type: 'string', description: 'Exact worksheet name in an XLSX workbook. Uses the first worksheet by default.' },
	column: { type: 'string', description: 'Header of the numeric column to sum. Required for sum.' },
	columns: { type: 'array', items: { type: 'string' }, description: 'Optional headers to return, in order, for rows.' },
	group_by: { type: 'string', description: 'Optional header to group a sum or count by.' },
	group_period: { type: 'string', enum: ['month', 'year'], description: 'Group a date column by month or year. Requires group_by.' },
	filter_column: { type: 'string', description: 'Header for filtering rows. Requires filter_operator and filter_value.' },
	filter_operator: { type: 'string', enum: ['equals', 'contains', 'gte', 'lte'],
		description: 'Case-insensitive text comparison, or a numeric or ISO-date range comparison.' },
	filter_value: { type: 'string', description: 'Text, plain decimal number or ISO date such as 2026-12-14.' },
	limit: { type: 'integer', minimum: 1, maximum: 50, description: 'Maximum rows in an inspect preview or rows result. Defaults to 12.' }
} as const;

type FilterOperator = (typeof localTableProperties.filter_operator.enum)[number];
type TableOptions = {
	operation: (typeof localTableProperties.operation.enum)[number];
	sheet?: string;
	column?: string;
	columns?: string[];
	groupBy?: string;
	groupPeriod?: 'month' | 'year';
	filter?: { column: string; operator: FilterOperator; value: string };
	limit: number;
};

function parseOptions(params: Record<string, unknown>): TableOptions {
	function optionalText(key: string, allowEmpty = false) {
		const value = params[key];
		if (value === undefined) return undefined;
		if (typeof value !== 'string' || (!allowEmpty && !value.trim()) || value.length > 512) {
			throw new Error(`Invalid ${key}.`);
		}
		return value;
	}

	const operation = params.operation;
	if (operation !== 'inspect' && operation !== 'rows' && operation !== 'sum' && operation !== 'count') {
		throw new Error('Set operation to inspect, rows, sum or count.');
	}
	const sheet = optionalText('sheet');
	const column = optionalText('column');
	const groupBy = optionalText('group_by');
	const groupPeriod = optionalText('group_period');
	const filterColumn = optionalText('filter_column');
	const filterOperator = optionalText('filter_operator');
	const filterValue = optionalText('filter_value', true);
	const limit = params.limit ?? 12;
	const columns = params.columns;
	const aggregate = operation === 'sum' || operation === 'count';

	if ((operation === 'sum') !== (column !== undefined)) throw new Error('Provide column only for a sum.');
	if (groupBy && !aggregate) throw new Error('Only a sum or count accepts group_by.');
	if (groupPeriod !== undefined && (!groupBy || (groupPeriod !== 'month' && groupPeriod !== 'year'))) {
		throw new Error('Use group_period month or year with group_by.');
	}
	if (typeof limit !== 'number' || !Number.isInteger(limit) || limit < 1 || limit > 50 ||
		(aggregate && params.limit !== undefined)) {
		throw new Error('Use a limit from 1 to 50 only for inspect or rows.');
	}
	if (columns !== undefined && (operation !== 'rows' || !Array.isArray(columns) || !columns.length ||
		columns.length > 128 || columns.some((name: unknown) => typeof name !== 'string' || !name.trim() || name.length > 512))) {
		throw new Error('Provide a non-empty list of column names only for rows.');
	}
	let filter: TableOptions['filter'];
	if (filterColumn !== undefined || filterOperator !== undefined || filterValue !== undefined) {
		if (operation === 'inspect' || !filterColumn || filterValue === undefined ||
			(filterOperator !== 'equals' && filterOperator !== 'contains' && filterOperator !== 'gte' && filterOperator !== 'lte') ||
			(!filterValue.trim() && filterOperator !== 'equals')) {
			throw new Error('Supply filter_column, filter_operator and filter_value together for rows, sum or count.');
		}
		filter = { column: filterColumn, operator: filterOperator, value: filterValue };
	}
	return { operation, sheet, column, columns, groupBy, groupPeriod, filter, limit };
}

function columnIndex(table: LocalTableData, name: string) {
	const index = table.columns.findIndex((header) => header.toLowerCase() === name.trim().toLowerCase());
	if (index < 0) throw new Error(`Column not found: ${name}. Inspect the table for its headers.`);
	return index;
}

type Decimal = { digits: bigint; scale: number };

function decimal(value: string | null | undefined, decimalComma: boolean): Decimal | null {
	if (!value || value.length > 512) return null;
	const text = value.trim();
	const normalized = decimalComma && !text.includes('.') ? text.replace(',', '.') : text;
	const match = /^([+-]?)(\d*)(?:\.(\d*))?(?:e([+-]?\d+))?$/i.exec(normalized);
	if (!match) return null;
	const fraction = match[3] ?? '';
	const number = match[2] + fraction;
	const exponent = Number(match[4] ?? 0);
	if (!number || number.length > 100 || !Number.isFinite(exponent) || Math.abs(exponent) > 350) return null;
	return { digits: BigInt(match[1] + number), scale: fraction.length - exponent };
}

function digitsAtScale(value: Decimal, scale: number) {
	return value.digits * 10n ** BigInt(scale - value.scale);
}

function add(left: Decimal, right: Decimal) {
	const scale = Math.max(left.scale, right.scale);
	return { digits: digitsAtScale(left, scale) + digitsAtScale(right, scale), scale };
}

function decimalText(value: Decimal) {
	if (value.digits === 0n) return '0';
	const sign = value.digits < 0n ? '-' : '';
	const digits = (value.digits < 0n ? -value.digits : value.digits).toString();
	if (value.scale <= 0) return sign + digits + '0'.repeat(-value.scale);
	const padded = digits.padStart(value.scale + 1, '0');
	const fraction = padded.slice(-value.scale).replace(/0+$/, '');
	return sign + padded.slice(0, -value.scale) + (fraction ? `.${fraction}` : '');
}

function isoDate(value: string, endOfMonth = false) {
	const date = /^(\d{4})-(\d{2})(?:-(\d{2}))?(?:[T ]\d{2}:\d{2}.*)?$/i.exec(value.trim());
	if (!date) return null;
	const [, year, month, day = '01'] = date;
	const normalized = `${year}-${month}-${day}`;
	const parsed = new Date(`${normalized}T00:00:00Z`);
	if (!Number.isFinite(parsed.valueOf()) || parsed.toISOString().slice(0, 10) !== normalized) return null;
	if (!endOfMonth || date[3]) return normalized;
	parsed.setUTCMonth(parsed.getUTCMonth() + 1, 0);
	return parsed.toISOString().slice(0, 10);
}

function rowPredicate(table: LocalTableData, filter: TableOptions['filter']) {
	if (!filter) return () => true;
	const index = columnIndex(table, filter.column);
	const expected = filter.value.trim().toLowerCase();
	const number = decimal(expected, table.decimalComma);
	const date = isoDate(expected, filter.operator === 'lte');
	if ((filter.operator === 'gte' || filter.operator === 'lte') && !number && !date) {
		throw new Error('Range filters require a plain decimal number or an ISO date.');
	}
	return (row: LocalTableData['rows'][number]) => {
		const value = row.values[index]?.trim().toLowerCase() ?? '';
		if (filter.operator === 'equals') return value === expected;
		if (filter.operator === 'contains') return value.includes(expected);
		if (number) {
			const input = decimal(value, table.decimalComma);
			if (!input) return false;
			const scale = Math.max(input.scale, number.scale);
			const left = digitsAtScale(input, scale);
			const right = digitsAtScale(number, scale);
			return filter.operator === 'gte' ? left >= right : left <= right;
		}
		const input = isoDate(value);
		if (!input || !date) return false;
		return filter.operator === 'gte' ? input >= date : input <= date;
	};
}

function showRows(table: LocalTableData, rows: LocalTableData['rows'], options: TableOptions) {
	const selected = options.columns ? [...new Set(options.columns.map((column) => columnIndex(table, column)))] :
		table.columns.map((_, index) => index);
	const maxCell = Math.min(320, Math.max(20, Math.floor(4600 / selected.length)));
	const result = [];
	let characters = 0;
	let truncatedCells = false;
	for (const { row, values } of rows.slice(0, options.limit)) {
		const cells = selected.map((index) => {
			const cell = values[index] ?? null;
			if (!cell || cell.length <= maxCell) return cell;
			truncatedCells = true;
			return cell.slice(0, maxCell - 1) + '…';
		});
		const displayed = { row, values: cells };
		characters += JSON.stringify(displayed).length;
		if (result.length && characters > 12_000) break;
		result.push(displayed);
	}
	return {
		columns: selected.map((index) => table.columns[index]), rows: result,
		rows_truncated: rows.length > result.length, cells_truncated: truncatedCells
	};
}

function aggregateRows(table: LocalTableData, rows: LocalTableData['rows'], options: TableOptions, signal?: AbortSignal) {
	const valueIndex = options.column ? columnIndex(table, options.column) : null;
	const groupIndex = options.groupBy ? columnIndex(table, options.groupBy) : null;
	type Summary = { count: number; numeric_rows: number; total: Decimal };
	const emptySummary = (): Summary => ({ count: 0, numeric_rows: 0, total: { digits: 0n, scale: 0 } });
	const overall = emptySummary();
	const groups = new Map<string, Summary>();
	let ungrouped = 0;
	function accumulate(summary: Summary, value: Decimal | null) {
		summary.count++;
		if (value) {
			summary.numeric_rows++;
			summary.total = add(summary.total, value);
		}
	}
	function describe(summary: Summary) {
		return valueIndex === null ? { count: summary.count } : {
			count: summary.count, sum: summary.numeric_rows ? decimalText(summary.total) : null,
			numeric_rows: summary.numeric_rows, non_numeric_rows: summary.count - summary.numeric_rows
		};
	}

	for (let index = 0; index < rows.length; index++) {
		if (index % 256 === 0) signal?.throwIfAborted();
		const values = rows[index].values;
		const value = valueIndex !== null ? decimal(values[valueIndex], table.decimalComma) : null;
		accumulate(overall, value);
		if (groupIndex === null) continue;
		let key = values[groupIndex]?.trim() || '';
		if (options.groupPeriod) {
			const date = isoDate(key);
			key = date?.slice(0, options.groupPeriod === 'year' ? 4 : 7) ?? '';
		}
		if (!key) {
			ungrouped++;
			continue;
		}
		let summary = groups.get(key);
		if (!summary) {
			if (groups.size >= 100) throw new Error('The result has more than 100 groups. Narrow the filter or group by a date period.');
			groups.set(key, summary = emptySummary());
		}
		accumulate(summary, value);
	}
	if (groupIndex === null) return describe(overall);
	return {
		...describe(overall), group_by: table.columns[groupIndex], group_period: options.groupPeriod,
		ungrouped_rows: ungrouped,
		groups: [...groups.entries()].sort(([left], [right]) => left.localeCompare(right)).map(([key, summary]) => ({
			key: key.length > 128 ? key.slice(0, 127) + '…' : key,
			label_truncated: key.length > 128, ...describe(summary)
		}))
	};
}

/** Analyze one attached file using its stored values. Formula results come from the workbook cache. */
export async function executeLocalTable(
	file: Blob,
	fileName: string,
	params: Record<string, unknown>,
	signal?: AbortSignal
): Promise<Record<string, unknown>> {
	const options = parseOptions(params);
	const table = await readLocalTable(file, fileName, options.sheet, signal);
	const predicate = rowPredicate(table, options.filter);
	const rows = options.filter ? table.rows.filter(predicate) : table.rows;
	const result = options.operation === 'inspect' || options.operation === 'rows' ? showRows(table, rows, options) :
		aggregateRows(table, rows, options, signal);
	return {
		file_name: fileName, format: table.format, sheet: table.sheet, sheets: table.sheets,
		header: 'First non-empty row', total_data_rows: table.rows.length, matched_rows: rows.length,
		...(table.format === 'xlsx' ? { formulas: 'Cached values only' } : {}), ...result
	};
}
