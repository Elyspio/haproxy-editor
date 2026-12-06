/**
 * Deep links into the HAProxy Grafana dashboards.
 *
 * "HAProxy — Traffic" charts requests per second for each frontend → backend route from Prometheus.
 * "HAProxy — Audience" analyses access logs; its analysis dimension is the HTTP Host, because the production HAProxy
 * routes every exposed service through a single frontend. An exposure whose matcher is
 * not host-based therefore has no host to filter on, and only the frontend filter applies.
 */

const AUDIENCE_DASHBOARD_PATH = "/d/haproxy-audience/haproxy-audience";
const TRAFFIC_DASHBOARD_PATH = "/d/haproxy-traffic/haproxy-traffic";

function getGrafanaBaseUrl(): string | undefined {
	const url = window["haproxy-editor"]?.config?.endpoints?.grafanaUrl?.trim();
	return url ? url.replace(/\/+$/, "") : undefined;
}

/** Whether the statistics links should be rendered at all. */
export function isGrafanaConfigured(): boolean {
	return getGrafanaBaseUrl() !== undefined;
}

function buildUrl(path: string, params: Record<string, string | undefined>): string | undefined {
	const base = getGrafanaBaseUrl();
	if (!base) return undefined;

	const search = new URLSearchParams();
	for (const [key, value] of Object.entries(params)) {
		if (value) search.set(key, value);
	}

	const query = search.toString();
	return query ? `${base}${path}?${query}` : `${base}${path}`;
}

/** Statistics for every exposition, unfiltered. */
export function getAudienceOverviewUrl(): string | undefined {
	return buildUrl(AUDIENCE_DASHBOARD_PATH, {});
}

/** Statistics for a single exposed service, filtered on its Host. */
export function getAudienceUrlForHost(host: string): string | undefined {
	return buildUrl(AUDIENCE_DASHBOARD_PATH, { "var-host": host });
}

/** Statistics for one HAProxy frontend — the only view available for TCP frontends. */
export function getAudienceUrlForFrontend(frontend: string): string | undefined {
	return buildUrl(AUDIENCE_DASHBOARD_PATH, { "var-frontend": frontend });
}

/** Requests per second for every frontend → backend route. */
export function getTrafficOverviewUrl(): string | undefined {
	return buildUrl(TRAFFIC_DASHBOARD_PATH, {});
}
