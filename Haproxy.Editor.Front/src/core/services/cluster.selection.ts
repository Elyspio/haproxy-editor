const STORAGE_KEY = "haproxy-editor.cluster";
const QUERY_PARAMETER = "cluster";

/**
 * The cluster to open first: a `?cluster=` link wins over the last choice stored on this browser.
 * Null means "the API's default cluster".
 */
export function readInitialCluster(location: Pick<Location, "search"> = window.location, storage: Pick<Storage, "getItem"> = window.localStorage): string | null {
	const fromUrl = new URLSearchParams(location.search).get(QUERY_PARAMETER)?.trim();
	if (fromUrl) return fromUrl;
	return storage.getItem(STORAGE_KEY)?.trim() || null;
}

export function storeCluster(cluster: string | null, storage: Pick<Storage, "setItem" | "removeItem"> = window.localStorage) {
	if (cluster) storage.setItem(STORAGE_KEY, cluster);
	else storage.removeItem(STORAGE_KEY);
}

/**
 * Keeps a selection only when the API still declares that cluster: a removed cluster would otherwise fail every
 * request with 400.
 */
export function reconcileCluster(selected: string | null, available: readonly { id: string }[]): string | null {
	if (!selected) return null;
	return available.some((cluster) => cluster.id === selected) ? selected : null;
}
