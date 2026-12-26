const RELOADS_KEY = "haproxy-editor:stale-chunk-reloads";
const RETRY_DELAY_MS = 5_000;
const MAX_RELOADS = 10;
const QUIET_PERIOD_MS = 60_000;

type Reloads = { count: number; last: number };

function readReloads(): Reloads {
	const stored = JSON.parse(sessionStorage.getItem(RELOADS_KEY) ?? "null") as Reloads | null;
	return stored && Date.now() - stored.last < QUIET_PERIOD_MS ? stored : { count: 0, last: 0 };
}

/**
 * During a deployment, a page served by one version can ask an instance of the other version for a chunk it does not
 * have. Reloading fetches matching files. The next reloads in a row are spaced out, and stop after about 45 seconds: a
 * chunk that is still missing then is not a deployment in progress.
 */
export function reloadOnStaleChunk(reload: () => void = () => window.location.reload()) {
	let scheduled = false;

	const onPreloadError = () => {
		const { count } = readReloads();
		if (scheduled || count >= MAX_RELOADS) return;

		scheduled = true;
		window.setTimeout(
			() => {
				scheduled = false;
				sessionStorage.setItem(RELOADS_KEY, JSON.stringify({ count: count + 1, last: Date.now() }));
				reload();
			},
			count > 0 ? RETRY_DELAY_MS : 0
		);
	};

	window.addEventListener("vite:preloadError", onPreloadError);
	return () => window.removeEventListener("vite:preloadError", onPreloadError);
}
