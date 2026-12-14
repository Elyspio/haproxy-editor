import { afterEach, describe, expect, it } from "vite-plus/test";
import { getAudienceOverviewUrl, getAudienceUrlForHost, getTrafficOverviewUrl, isGrafanaConfigured } from "@services/grafana.utils";

function setGrafanaUrl(grafanaUrl: string | undefined) {
	window["haproxy-editor"] = { ...window["haproxy-editor"], config: { endpoints: { apiUrl: "/api", grafanaUrl } } } as (typeof window)["haproxy-editor"];
}

describe("grafana.utils", () => {
	afterEach(() => setGrafanaUrl(undefined));

	it("links the traffic dashboard and trims trailing slashes from the base URL", () => {
		setGrafanaUrl("https://grafana.example.test/");

		expect(getTrafficOverviewUrl()).toBe("https://grafana.example.test/d/haproxy-traffic/haproxy-traffic");
		expect(getAudienceOverviewUrl()).toBe("https://grafana.example.test/d/haproxy-audience/haproxy-audience");
		expect(getAudienceUrlForHost("app.example.test")).toBe("https://grafana.example.test/d/haproxy-audience/haproxy-audience?var-host=app.example.test");
	});

	it("hides every link when no Grafana URL is configured", () => {
		setGrafanaUrl("  ");

		expect(isGrafanaConfigured()).toBe(false);
		expect(getTrafficOverviewUrl()).toBeUndefined();
	});
});
