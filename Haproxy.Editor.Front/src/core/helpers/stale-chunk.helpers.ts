const LAST_RELOAD_KEY = "haproxy-editor:stale-chunk-reload";
const RETRY_DELAY_MS = 5_000;

/**
 * During a deployment, a page served by one version can ask an instance of the other version for a chunk it does not
 * have. Reloading fetches matching files; a second failure in a row waits, so the reloads stay slow until the
 * deployment is over.
 */
export function reloadOnStaleChunk(reload: () => void = () => window.location.reload()) {
	const onPreloadError = () => {
		const elapsed = Date.now() - Number(sessionStorage.getItem(LAST_RELOAD_KEY) ?? 0);
		window.setTimeout(
			() => {
				sessionStorage.setItem(LAST_RELOAD_KEY, String(Date.now()));
				reload();
			},
			elapsed < 2 * RETRY_DELAY_MS ? RETRY_DELAY_MS : 0
		);
	};

	window.addEventListener("vite:preloadError", onPreloadError);
	return () => window.removeEventListener("vite:preloadError", onPreloadError);
}
