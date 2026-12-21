import type { ReactNode } from "react";
import { ClusterProvider, useCluster } from "@/view/context/cluster.context";
import { ConfigurationDraftProvider } from "@/view/context/configuration-draft.context";
import { ThemeModeProvider } from "@/view/context/theme-mode.context";
import { WorkspaceNavigationProvider } from "@/view/context/workspace-navigation.context";

/** Composes the independent application contexts without coupling their values or consumers. */
export function ApplicationProvider({ children }: Readonly<{ children: ReactNode }>) {
	return (
		<ThemeModeProvider>
			<ClusterProvider>
				<ClusterScopedProviders>{children}</ClusterScopedProviders>
			</ClusterProvider>
		</ThemeModeProvider>
	);
}

/**
 * Remounted per cluster: the draft, its saved baseline and the workspace selection all describe one cluster, and
 * carrying them over would let a save write one cluster's configuration onto another.
 */
function ClusterScopedProviders({ children }: Readonly<{ children: ReactNode }>) {
	const { selected } = useCluster();

	return (
		<ConfigurationDraftProvider key={selected ?? ""}>
			<WorkspaceNavigationProvider>{children}</WorkspaceNavigationProvider>
		</ConfigurationDraftProvider>
	);
}
