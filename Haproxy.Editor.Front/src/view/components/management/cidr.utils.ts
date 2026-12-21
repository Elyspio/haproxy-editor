export type AddressFamily = 4 | 6;

export type ParsedSourceAddress = {
	family: AddressFamily;
	/** Address as typed, before masking. */
	address: bigint;
	/** Address with host bits cleared. */
	network: bigint;
	prefix: number;
	/** Whether the input carried an explicit prefix or mask. */
	hasPrefix: boolean;
	/** The address carries bits beyond the prefix; HAProxy masks them away. */
	hasHostBits: boolean;
	/** Normalised spelling of the input, keeping the user's address. */
	canonical: string;
	/** Spelling with host bits cleared. */
	networkCanonical: string;
};

export type SourceAddressValue = {
	/** HAProxy match flags such as `-f /path` or `-n`, kept verbatim. */
	flags: string[];
	entries: string[];
};

const FLAGS_WITH_ARGUMENT = new Set(["-f", "-m", "-M"]);

export function bitWidth(family: AddressFamily) {
	return family === 4 ? 32 : 128;
}

function maskFor(family: AddressFamily, prefix: number) {
	const width = BigInt(bitWidth(family));
	const all = (BigInt(1) << width) - BigInt(1);
	const hostBits = width - BigInt(prefix);
	return all ^ ((BigInt(1) << hostBits) - BigInt(1));
}

function parseIpv4(text: string): bigint | null {
	const parts = text.split(".");
	if (parts.length !== 4) {
		return null;
	}

	let value = BigInt(0);
	for (const part of parts) {
		// Leading zeros are read as octal by some resolvers: refuse them rather than guess.
		if (!/^(0|[1-9]\d{0,2})$/.test(part)) {
			return null;
		}
		const octet = Number(part);
		if (octet > 255) {
			return null;
		}
		value = (value << BigInt(8)) | BigInt(octet);
	}

	return value;
}

function parseIpv6(text: string): bigint | null {
	if (!/^[0-9a-fA-F:.]+$/.test(text)) {
		return null;
	}

	const halves = text.split("::");
	if (halves.length > 2) {
		return null;
	}

	const toGroups = (part: string) => (part === "" ? [] : part.split(":"));
	const head = toGroups(halves[0]);
	const tail = halves.length === 2 ? toGroups(halves[1]) : [];
	const lastSide = halves.length === 2 ? tail : head;
	const last = lastSide[lastSide.length - 1];

	if (last?.includes(".")) {
		const embedded = parseIpv4(last);
		if (embedded === null) {
			return null;
		}
		lastSide.splice(lastSide.length - 1, 1, ((embedded >> BigInt(16)) & BigInt(0xffff)).toString(16), (embedded & BigInt(0xffff)).toString(16));
	}

	const total = head.length + tail.length;
	if ((halves.length === 1 && total !== 8) || (halves.length === 2 && total > 7)) {
		return null;
	}

	const groups = [...head, ...Array.from({ length: 8 - total }, () => "0"), ...tail];
	let value = BigInt(0);
	for (const group of groups) {
		if (!/^[0-9a-fA-F]{1,4}$/.test(group)) {
			return null;
		}
		value = (value << BigInt(16)) | BigInt(Number.parseInt(group, 16));
	}

	return value;
}

function prefixFromDottedMask(text: string): number | null {
	const mask = parseIpv4(text);
	if (mask === null) {
		return null;
	}

	for (let prefix = 0; prefix <= 32; prefix += 1) {
		if (maskFor(4, prefix) === mask) {
			return prefix;
		}
	}

	return null;
}

export function formatAddress(family: AddressFamily, value: bigint): string {
	if (family === 4) {
		return [24, 16, 8, 0].map((shift) => ((value >> BigInt(shift)) & BigInt(0xff)).toString()).join(".");
	}

	const groups = Array.from({ length: 8 }, (_, index) => Number((value >> BigInt((7 - index) * 16)) & BigInt(0xffff)));

	// RFC 5952: collapse the longest run of two or more zero groups, the first one on a tie.
	let bestStart = -1;
	let bestLength = 0;
	for (let index = 0; index < 8;) {
		if (groups[index] !== 0) {
			index += 1;
			continue;
		}
		let end = index;
		while (end < 8 && groups[end] === 0) {
			end += 1;
		}
		if (end - index > bestLength) {
			bestStart = index;
			bestLength = end - index;
		}
		index = end;
	}

	const hex = groups.map((group) => group.toString(16));
	if (bestLength < 2) {
		return hex.join(":");
	}

	return `${hex.slice(0, bestStart).join(":")}::${hex.slice(bestStart + bestLength).join(":")}`;
}

export function parseSourceAddress(input: string): ParsedSourceAddress | null {
	const text = input.trim();
	if (!text) {
		return null;
	}

	const slashIndex = text.indexOf("/");
	const addressText = slashIndex >= 0 ? text.slice(0, slashIndex) : text;
	const prefixText = slashIndex >= 0 ? text.slice(slashIndex + 1) : null;

	const family: AddressFamily = addressText.includes(":") ? 6 : 4;
	const address = family === 4 ? parseIpv4(addressText) : parseIpv6(addressText);
	if (address === null) {
		return null;
	}

	const width = bitWidth(family);
	let prefix = width;
	if (prefixText !== null) {
		if (/^\d{1,3}$/.test(prefixText)) {
			prefix = Number(prefixText);
		} else if (family === 4) {
			const fromMask = prefixFromDottedMask(prefixText);
			if (fromMask === null) {
				return null;
			}
			prefix = fromMask;
		} else {
			return null;
		}
		if (prefix > width) {
			return null;
		}
	}

	const network = address & maskFor(family, prefix);
	const hasPrefix = prefixText !== null && prefix !== width;
	const suffix = hasPrefix ? `/${prefix}` : "";

	return {
		family,
		address,
		network,
		prefix,
		hasPrefix,
		hasHostBits: network !== address,
		canonical: `${formatAddress(family, address)}${suffix}`,
		networkCanonical: `${formatAddress(family, network)}${suffix}`,
	};
}

export function getAddressRange(parsed: ParsedSourceAddress) {
	const hostMask = ((BigInt(1) << BigInt(bitWidth(parsed.family))) - BigInt(1)) ^ maskFor(parsed.family, parsed.prefix);
	return {
		first: formatAddress(parsed.family, parsed.network),
		last: formatAddress(parsed.family, parsed.network | hostMask),
	};
}

const SUPERSCRIPT_DIGITS = ["⁰", "¹", "²", "³", "⁴", "⁵", "⁶", "⁷", "⁸", "⁹"];

export function describeAddressCount(parsed: ParsedSourceAddress) {
	const hostBits = bitWidth(parsed.family) - parsed.prefix;
	if (hostBits === 0) {
		return "1 address";
	}
	if (hostBits > 32) {
		const exponent = String(hostBits)
			.split("")
			.map((digit) => SUPERSCRIPT_DIGITS[Number(digit)])
			.join("");
		return `2${exponent} addresses`;
	}

	return `${(2 ** hostBits).toLocaleString("en-US")} addresses`;
}

/** Whether `outer` matches every address `inner` matches. */
export function coversAddress(outer: ParsedSourceAddress, inner: ParsedSourceAddress) {
	if (outer.family !== inner.family || outer.prefix > inner.prefix) {
		return false;
	}

	return (inner.network & maskFor(outer.family, outer.prefix)) === outer.network;
}

export function splitAddressInput(text: string) {
	return text
		.split(/[\s,;]+/)
		.map((token) => token.trim())
		.filter(Boolean);
}

export function parseSourceValue(value: string | null | undefined): SourceAddressValue {
	const tokens = (value ?? "").split(/\s+/).filter(Boolean);
	const flags: string[] = [];
	const entries: string[] = [];

	for (let index = 0; index < tokens.length; index += 1) {
		const token = tokens[index];
		if (token.startsWith("-")) {
			flags.push(token);
			if (FLAGS_WITH_ARGUMENT.has(token) && index + 1 < tokens.length) {
				flags.push(tokens[index + 1]);
				index += 1;
			}
			continue;
		}
		entries.push(token);
	}

	return { flags, entries };
}

export function serializeSourceValue({ flags, entries }: SourceAddressValue) {
	const text = [...flags, ...entries].join(" ").trim();
	return text || null;
}

export type SourceEntryIssue = { kind: "invalid" } | { kind: "duplicate"; of: string } | { kind: "covered"; by: string } | { kind: "host-bits"; network: string };

export type InspectedSourceEntry = {
	text: string;
	parsed: ParsedSourceAddress | null;
	issue: SourceEntryIssue | null;
};

/** Parses each entry and flags the ones that are invalid, repeated, already covered by a wider range or carry host bits. */
export function inspectSourceEntries(entries: string[]): InspectedSourceEntry[] {
	const parsedEntries = entries.map((text) => ({ text, parsed: parseSourceAddress(text) }));

	return parsedEntries.map(({ text, parsed }, index) => {
		if (!parsed) {
			return { text, parsed, issue: { kind: "invalid" } };
		}

		const earlierTwin = parsedEntries
			.slice(0, index)
			.find((other) => other.parsed && other.parsed.family === parsed.family && other.parsed.prefix === parsed.prefix && other.parsed.network === parsed.network);
		if (earlierTwin) {
			return { text, parsed, issue: { kind: "duplicate", of: earlierTwin.text } };
		}

		const wider = parsedEntries.find((other) => other.parsed && other.parsed.prefix < parsed.prefix && coversAddress(other.parsed, parsed));
		if (wider) {
			return { text, parsed, issue: { kind: "covered", by: wider.text } };
		}

		if (parsed.hasHostBits) {
			return { text, parsed, issue: { kind: "host-bits", network: parsed.networkCanonical } };
		}

		return { text, parsed, issue: null };
	});
}
