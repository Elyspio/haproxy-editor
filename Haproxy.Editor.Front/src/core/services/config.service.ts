import { inject, injectable } from "inversify";
import { Api } from "@apis/api";
import type { HaproxyResourceSnapshot } from "@modules/config/config.types";
import { normalizeSnapshot } from "@modules/config/config.utils";
import { clusterRequest } from "@services/cluster.service";

type ValidateConfigResult = { success: true } | { success: false; error: string };

/** The explanation sent by the API, such as "reload the configuration" on a conflict, rather than the HTTP client's message. */
function errorMessage(e: any): string {
	return String(e.response?.data?.detail ?? e.response?.data?.title ?? e.message ?? "Unknown error");
}

/** Every call names its cluster explicitly, so a request always targets the cluster of the data it carries. */
@injectable()
export class ConfigService {
	constructor(@inject(Api) private readonly api: Api) {}

	async getConfig(cluster: string | null): Promise<HaproxyResourceSnapshot> {
		const { data } = await this.api.axios.get(`${this.api.baseUrl}/config`, clusterRequest(cluster));
		return normalizeSnapshot(data);
	}

	async updateConfig(cluster: string | null, config: HaproxyResourceSnapshot): Promise<HaproxyResourceSnapshot> {
		try {
			const { data } = await this.api.axios.put(`${this.api.baseUrl}/config`, config, clusterRequest(cluster));
			return normalizeSnapshot(data);
		} catch (e: any) {
			throw new Error(errorMessage(e), { cause: e });
		}
	}

	async validateConfig(cluster: string | null, config: HaproxyResourceSnapshot): Promise<ValidateConfigResult> {
		try {
			await this.api.axios.post(`${this.api.baseUrl}/config/validate`, config, clusterRequest(cluster));
			return { success: true };
		} catch (e: any) {
			return { success: false, error: errorMessage(e) };
		}
	}
}
