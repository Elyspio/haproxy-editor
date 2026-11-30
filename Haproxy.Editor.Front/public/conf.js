window["haproxy-editor"] ??= {};

const origin = window.location.origin;

window["haproxy-editor"].config = {
	endpoints: {
		apiUrl: `${origin}/api`,
		// Base URL of the Grafana carrying the "HAProxy — Audience" dashboard.
		// Leave empty to hide the statistics links.
		grafanaUrl: "https://grafana.telemetry.elylan",
	},
	oauth: {
		authority: "https://auth.elyspio.fr/realms/apps-dev/",
		clientId: "a-haproxy-editor",
		callbackUrl: `${origin}/oauth/callback`,
	},
};
