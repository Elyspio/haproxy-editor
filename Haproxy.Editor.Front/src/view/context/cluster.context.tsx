import { createContext, type ReactNode, useCallback, useContext, useMemo, useState } from "react";
import type { ClusterSummary } from "@modules/cluster/cluster.types";
import { useClustersQuery } from "@/core/api/queries";
import { useAuth } from "@/view/context/auth.context";
import { readInitialCluster, reconcileCluster, storeCluster } from "@services/cluster.selection";

type ClusterContextValue = {
	/** Clusters the API manages; empty until loaded. */
	clusters: ClusterSummary[];
	/**
	 * The cluster every request targets. Null sends no header: the API's default cluster. Kept distinct from the
	 * default id so that the first load issues one configuration request, not one per resolution step.
	 */
	selected: string | null;
	/** The cluster shown as active: the selection, or the default one. */
	current: ClusterSummary | undefined;
	select: (clusterId: string) => void;
};

const ClusterContext = createContext<ClusterContextValue | undefined>(undefined);

export function ClusterProvider({ children }: Readonly<{ children: ReactNode }>) {
	const { user } = useAuth();
	const clustersQuery = useClustersQuery(Boolean(user && !user.expired));
	const clusters = useMemo(() => clustersQuery.data ?? [], [clustersQuery.data]);
	const [requested, setRequested] = useState(() => readInitialCluster());

	// A stored or linked cluster the API no longer declares falls back to the default instead of failing every call.
	const selected = clustersQuery.data ? reconcileCluster(requested, clusters) : requested;
	const current = clusters.find((cluster) => cluster.id === selected) ?? clusters.find((cluster) => cluster.isDefault);

	const select = useCallback((clusterId: string) => {
		storeCluster(clusterId);
		setRequested(clusterId);
	}, []);

	const value = useMemo<ClusterContextValue>(() => ({ clusters, selected, current, select }), [clusters, current, select, selected]);

	return <ClusterContext.Provider value={value}>{children}</ClusterContext.Provider>;
}

/** Outside a provider (isolated widgets, unit tests) every request targets the API's default cluster. */
const DEFAULT_CLUSTER: ClusterContextValue = { clusters: [], selected: null, current: undefined, select: () => {} };

export function useCluster() {
	return useContext(ClusterContext) ?? DEFAULT_CLUSTER;
}
