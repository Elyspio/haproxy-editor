import { useQuery } from "@tanstack/react-query";
import { container } from "@/core/di/di";
import { ClusterService } from "@services/cluster.service";
import { ConfigService } from "@services/config.service";
import { DashboardService } from "@services/dashboard.service";
import { SchemaService } from "@services/schema.service";
import { useCluster } from "@/view/context/cluster.context";

/**
 * Configuration and dashboard keys carry the cluster: a response for one cluster can never land in another's cache,
 * even when it completes after the user switched.
 */
export const qk = {
	clusters: ["clusters"] as const,
	clusterStatus: (cluster: string) => ["clusters", cluster, "status"] as const,
	config: (cluster: string | null) => ["config", cluster ?? ""] as const,
	dashboard: (cluster: string | null) => ["dashboard", cluster ?? ""] as const,
	schema: ["schema"] as const,
};

/** How often the instance panel re-probes replicas: sync-proxy pulls every minute. */
const CLUSTER_STATUS_INTERVAL_MS = 20_000;

export function useClustersQuery(enabled = true) {
	return useQuery({
		queryKey: qk.clusters,
		queryFn: () => container.get(ClusterService).listClusters(),
		staleTime: Infinity,
		enabled,
	});
}

export function useClusterStatusQuery(cluster: string | undefined, enabled = true) {
	return useQuery({
		queryKey: qk.clusterStatus(cluster ?? ""),
		queryFn: () => container.get(ClusterService).getStatus(cluster!),
		refetchInterval: CLUSTER_STATUS_INTERVAL_MS,
		enabled: enabled && Boolean(cluster),
	});
}

export function useConfigQuery(enabled = true) {
	const { selected } = useCluster();
	return useQuery({
		queryKey: qk.config(selected),
		queryFn: () => container.get(ConfigService).getConfig(selected),
		enabled,
	});
}

export function useDashboardQuery(enabled = true) {
	const { selected } = useCluster();
	return useQuery({
		queryKey: qk.dashboard(selected),
		queryFn: () => container.get(DashboardService).getDashboardSnapshot(selected),
		staleTime: Infinity,
		gcTime: Infinity,
		enabled,
	});
}

/**
 * The advanced-field catalogue. It only changes when the API is redeployed, so it is fetched once and kept.
 */
export function useSchemaQuery(enabled = true) {
	return useQuery({
		queryKey: qk.schema,
		queryFn: () => container.get(SchemaService).getSchema(),
		staleTime: Infinity,
		enabled,
	});
}
