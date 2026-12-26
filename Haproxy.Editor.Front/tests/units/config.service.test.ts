import { describe, expect, it, vi } from "vite-plus/test";
import type { Api } from "@apis/api";
import type { HaproxyResourceSnapshot } from "@modules/config/config.types";
import { ConfigService } from "@services/config.service";

const snapshot: HaproxyResourceSnapshot = {
	version: 1,
	global: { daemon: false },
	defaults: [],
	frontends: [],
	backends: [],
	summary: { frontendCount: 0, backendCount: 0, serverCount: 0 },
};

describe("ConfigService", () => {
	it("explains a conflict found by the save itself instead of showing the raw HTTP error", async () => {
		const detail = "The HAProxy configuration changed since it was loaded. Reload it, then apply the change again.";
		const conflict = Object.assign(new Error("Request failed with status code 409"), { response: { status: 409, data: { title: "Conflict", detail } } });
		const service = new ConfigService({ baseUrl: "/api", axios: { put: vi.fn().mockRejectedValue(conflict) } } as unknown as Api);

		await expect(service.updateConfig(null, snapshot)).rejects.toThrow(detail);
	});
});
