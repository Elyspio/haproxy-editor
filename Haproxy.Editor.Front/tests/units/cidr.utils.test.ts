import { describe, expect, it } from "vite-plus/test";
import {
	describeAddressCount,
	getAddressRange,
	inspectSourceEntries,
	parseSourceAddress,
	parseSourceValue,
	serializeSourceValue,
	splitAddressInput,
} from "@components/management/cidr.utils";

describe("parseSourceAddress", () => {
	it("parses IPv4 addresses and ranges", () => {
		expect(parseSourceAddress("10.0.0.5")?.canonical).toBe("10.0.0.5");
		expect(parseSourceAddress("10.0.1.0/24")?.prefix).toBe(24);
		expect(parseSourceAddress("10.0.0.5/32")?.canonical).toBe("10.0.0.5");
		expect(parseSourceAddress("10.0.0.0/255.255.0.0")?.canonical).toBe("10.0.0.0/16");
	});

	it("rejects malformed IPv4 input", () => {
		for (const input of ["10.0.300.1", "10.0.1", "10.0.1.0/33", "010.0.0.1", "10.0.0.0/255.0.255.0", "host.local", ""]) {
			expect(parseSourceAddress(input)).toBeNull();
		}
	});

	it("parses and normalises IPv6 addresses", () => {
		expect(parseSourceAddress("2001:DB8:0:0:0:0:0:1")?.canonical).toBe("2001:db8::1");
		expect(parseSourceAddress("2001:db8::/32")?.canonical).toBe("2001:db8::/32");
		expect(parseSourceAddress("::ffff:10.0.0.1")?.canonical).toBe("::ffff:a00:1");
		expect(parseSourceAddress("::")?.canonical).toBe("::");
		expect(parseSourceAddress("2001:db8::1::2")).toBeNull();
		expect(parseSourceAddress("2001:db8::/129")).toBeNull();
	});

	it("flags host bits beyond the prefix", () => {
		const parsed = parseSourceAddress("10.0.1.5/24");
		expect(parsed?.hasHostBits).toBe(true);
		expect(parsed?.networkCanonical).toBe("10.0.1.0/24");
	});
});

describe("address ranges", () => {
	it("describes the first and last address and the size", () => {
		const parsed = parseSourceAddress("10.0.1.0/24")!;
		expect(getAddressRange(parsed)).toEqual({ first: "10.0.1.0", last: "10.0.1.255" });
		expect(describeAddressCount(parsed)).toBe("256 addresses");
		expect(describeAddressCount(parseSourceAddress("10.0.0.5")!)).toBe("1 address");
		expect(describeAddressCount(parseSourceAddress("2001:db8::/64")!)).toBe("2⁶⁴ addresses");
	});
});

describe("source values", () => {
	it("splits pasted lists on spaces, commas and new lines", () => {
		expect(splitAddressInput("10.0.1.0/24, 10.0.10.0/24\n192.168.0.1;")).toEqual(["10.0.1.0/24", "10.0.10.0/24", "192.168.0.1"]);
	});

	it("keeps match flags apart from the addresses", () => {
		const value = parseSourceValue("-n -f /etc/haproxy/allow.lst 10.0.0.0/8");
		expect(value).toEqual({ flags: ["-n", "-f", "/etc/haproxy/allow.lst"], entries: ["10.0.0.0/8"] });
		expect(serializeSourceValue(value)).toBe("-n -f /etc/haproxy/allow.lst 10.0.0.0/8");
		expect(serializeSourceValue({ flags: [], entries: [] })).toBeNull();
	});

	it("reports invalid, repeated and redundant entries", () => {
		const issues = inspectSourceEntries(["10.0.0.0/16", "10.0.1.0/24", "nope", "10.0.0.0/16", "192.168.1.9/24", "192.168.2.0/24"]).map((entry) => entry.issue);
		expect(issues).toEqual([
			null,
			{ kind: "covered", by: "10.0.0.0/16" },
			{ kind: "invalid" },
			{ kind: "duplicate", of: "10.0.0.0/16" },
			{ kind: "host-bits", network: "192.168.1.0/24" },
			null,
		]);
	});
});
