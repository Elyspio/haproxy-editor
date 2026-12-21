import { inject, injectable } from "inversify";
import { Api } from "@apis/api";
import type { DashboardSnapshot } from "@modules/dashboard/dashboard.types";
import { normalizeDashboardSnapshot } from "@modules/dashboard/dashboard.utils";
import { clusterRequest } from "@services/cluster.service";

@injectable()
export class DashboardService {
	constructor(@inject(Api) private readonly api: Api) {}

	async getDashboardSnapshot(cluster: string | null, bypassCache = false): Promise<DashboardSnapshot> {
		const requestConfig = clusterRequest(cluster, bypassCache ? { headers: { "Cache-Control": "no-cache" } } : {});
		const { data } = await this.api.axios.get(`${this.api.baseUrl}/dashboard`, requestConfig);
		return normalizeDashboardSnapshot(data);
	}
}
