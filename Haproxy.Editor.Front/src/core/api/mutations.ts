import { useMutation, useQueryClient } from "@tanstack/react-query";
import { container } from "@/core/di/di";
import { ConfigService } from "@services/config.service";
import { DashboardService } from "@services/dashboard.service";
import type { HaproxyResourceSnapshot } from "@modules/config/config.types";
import { useCluster } from "@/view/context/cluster.context";
import { qk } from "./queries";

/** Saves to the cluster the draft was loaded from: the selection is captured when the hook renders with that draft. */
export function useSaveConfig() {
	const queryClient = useQueryClient();
	const { selected } = useCluster();
	return useMutation({
		mutationFn: async (snapshot: HaproxyResourceSnapshot) => {
			const service = container.get(ConfigService);
			const validation = await service.validateConfig(selected, snapshot);
			if (!validation.success) throw new Error(validation.error);
			return service.updateConfig(selected, snapshot);
		},
		onSuccess: (snapshot) => {
			queryClient.setQueryData(qk.config(selected), snapshot);
			void queryClient.invalidateQueries({ queryKey: qk.dashboard(selected) });
			void queryClient.invalidateQueries({ queryKey: qk.clusters });
		},
	});
}

export function useValidateConfig() {
	const { selected } = useCluster();
	return useMutation({
		mutationFn: (snapshot: HaproxyResourceSnapshot) => container.get(ConfigService).validateConfig(selected, snapshot),
	});
}

export function useRefreshDashboard() {
	const queryClient = useQueryClient();
	const { selected } = useCluster();
	return useMutation({
		mutationFn: () => container.get(DashboardService).getDashboardSnapshot(selected, true),
		onSuccess: (snapshot) => queryClient.setQueryData(qk.dashboard(selected), snapshot),
	});
}
