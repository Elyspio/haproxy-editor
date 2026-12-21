import { describe, expect, it } from "vite-plus/test";
import { clusterRequest } from "@services/cluster.service";
import { readInitialCluster, reconcileCluster, storeCluster } from "@services/cluster.selection";
import { describe as describeInstance, formatUptime, summarize } from "@components/dashboard/ClusterSelector";
import type { ClusterInstanceStatus, ClusterStatus } from "@modules/cluster/cluster.types";

function memoryStorage(initial: Record<string, string> = {}) {
	const values = new Map(Object.entries(initial));
	return {
		getItem: (key: string) => values.get(key) ?? null,
		setItem: (key: string, value: string) => void values.set(key, value),
		removeItem: (key: string) => void values.delete(key),
		values,
	};
}

const instance = (overrides: Partial<ClusterInstanceStatus>): ClusterInstanceStatus => ({
	name: "ely-proxy-02",
	role: "Replica",
	reachable: true,
	holdsVip: false,
	inSync: true,
	...overrides,
});

const status = (instances: ClusterInstanceStatus[], inSync = true): ClusterStatus => ({
	id: "spu",
	name: "Internal",
	inSync,
	instances,
	checkedAt: "2026-12-20T22:00:00Z",
});

describe("cluster selection", () => {
	it("prefers a ?cluster= link over the stored choice, and null means the API default", () => {
		const storage = memoryStorage({ "haproxy-editor.cluster": "spu" });

		expect(readInitialCluster({ search: "?cluster=pub" }, storage)).toBe("pub");
		expect(readInitialCluster({ search: "" }, storage)).toBe("spu");
		expect(readInitialCluster({ search: "" }, memoryStorage())).toBeNull();
	});

	it("stores and clears the choice", () => {
		const storage = memoryStorage();
		storeCluster("pub", storage);
		expect(storage.values.get("haproxy-editor.cluster")).toBe("pub");
		storeCluster(null, storage);
		expect(storage.values.has("haproxy-editor.cluster")).toBe(false);
	});

	it("drops a selection the API no longer declares", () => {
		expect(reconcileCluster("pub", [{ id: "spu" }, { id: "pub" }])).toBe("pub");
		expect(reconcileCluster("gone", [{ id: "spu" }])).toBeNull();
		expect(reconcileCluster(null, [{ id: "spu" }])).toBeNull();
	});

	it("sends the cluster header only when a cluster is selected, keeping other headers", () => {
		expect(clusterRequest(null)).toEqual({});
		expect(clusterRequest("pub", { headers: { "Cache-Control": "no-cache" } })).toEqual({
			headers: { "Cache-Control": "no-cache", "X-Haproxy-Cluster": "pub" },
		});
	});
});

describe("cluster health", () => {
	it("is an error when the primary is down, since saving would fail", () => {
		expect(summarize(status([instance({ name: "ely-proxy-01", role: "Primary", reachable: false })], false)).color).toBe("error");
	});

	it("warns on an unreachable or drifted replica", () => {
		const primary = instance({ name: "ely-proxy-01", role: "Primary", inSync: null });
		expect(summarize(status([primary, instance({ reachable: false })], false)).color).toBe("warning");
		expect(summarize(status([primary, instance({ inSync: false })], false)).color).toBe("warning");
		expect(summarize(status([primary, instance({})])).color).toBe("success");
	});

	it("describes each instance in operator terms", () => {
		expect(describeInstance(instance({ reachable: false, error: "Connection refused" }))).toBe("Unreachable: Connection refused");
		expect(describeInstance(instance({ role: "Primary", configVersion: 85, uptimeSeconds: 3 * 86_400 }))).toBe("source of truth · v85 · up 3d");
		expect(describeInstance(instance({ inSync: false }))).toBe("configuration differs from the primary");
		expect(formatUptime(30)).toBe("1m");
	});
});
