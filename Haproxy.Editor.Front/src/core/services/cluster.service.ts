import { inject, injectable } from "inversify";
import type { AxiosRequestConfig } from "axios";
import { Api } from "@apis/api";
import { CLUSTER_HEADER, type ClusterStatus, type ClusterSummary } from "@modules/cluster/cluster.types";

/**
 * Request options targeting one cluster. A null cluster leaves the header out, so the API uses its default cluster.
 */
export function clusterRequest(cluster: string | null, config: AxiosRequestConfig = {}): AxiosRequestConfig {
	if (!cluster) return config;
	const headers: Record<string, string> = {};
	Object.assign(headers, config.headers, { [CLUSTER_HEADER]: cluster });
	return { ...config, headers };
}

@injectable()
export class ClusterService {
	constructor(@inject(Api) private readonly api: Api) {}

	async listClusters(): Promise<ClusterSummary[]> {
		const { data } = await this.api.axios.get<ClusterSummary[]>(`${this.api.baseUrl}/clusters`);
		return data;
	}

	async getStatus(clusterId: string): Promise<ClusterStatus> {
		const { data } = await this.api.axios.get<ClusterStatus>(`${this.api.baseUrl}/clusters/${encodeURIComponent(clusterId)}/status`);
		return data;
	}
}
