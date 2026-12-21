/** Mirrors the backend HaproxyInstanceRole enum, serialized as a string. */
export type HaproxyInstanceRole = "Primary" | "Replica";

export type ClusterInstanceSummary = {
	name: string;
	role: HaproxyInstanceRole;
};

export type ClusterSummary = {
	id: string;
	name: string;
	isDefault: boolean;
	instances: ClusterInstanceSummary[];
};

export type ClusterInstanceStatus = {
	name: string;
	role: HaproxyInstanceRole;
	reachable: boolean;
	error?: string | null;
	hostname?: string | null;
	apiVersion?: string | null;
	uptimeSeconds?: number | null;
	configVersion?: number | null;
	configHash?: string | null;
	/** Null for the primary, and when either side could not be read. */
	inSync?: boolean | null;
	holdsVip: boolean;
};

export type ClusterStatus = {
	id: string;
	name: string;
	vipHolder?: string | null;
	vipError?: string | null;
	inSync: boolean;
	instances: ClusterInstanceStatus[];
	checkedAt: string;
};

/** Header the API reads to select the cluster of a request. Absent, the default cluster is used. */
export const CLUSTER_HEADER = "X-Haproxy-Cluster";
