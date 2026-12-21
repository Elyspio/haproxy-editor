import { type ReactElement, useState } from "react";
import { Box, Chip, Divider, MenuItem, Popover, Select, Stack, Tooltip, Typography } from "@mui/material";
import { alpha, useTheme } from "@mui/material/styles";
import { CheckCircleOutlined, ErrorOutlined, HubOutlined, SyncProblemOutlined } from "@mui/icons-material";
import type { ClusterInstanceStatus, ClusterStatus } from "@modules/cluster/cluster.types";
import { useClusterStatusQuery } from "@/core/api/queries";
import { useCluster } from "@/view/context/cluster.context";
import { useConfigurationDraft } from "@/view/context/configuration-draft.context";

/**
 * Picks the HAProxy cluster every page works on, and summarizes its instances. Only the primary is ever written;
 * replicas are shown so a stalled synchronization or a VIP on the wrong node is visible before saving.
 */
export function ClusterSelector() {
	const { clusters, current, select } = useCluster();
	const { hasUnsavedChanges } = useConfigurationDraft();
	const status = useClusterStatusQuery(current?.id);
	const [anchor, setAnchor] = useState<HTMLElement | null>(null);

	if (clusters.length === 0 || !current) return null;

	const change = (clusterId: string) => {
		if (clusterId === current.id) return;
		if (hasUnsavedChanges && !window.confirm(`Discard the unsaved changes on ${current.name}?`)) return;
		select(clusterId);
	};

	return (
		<Stack direction="row" spacing={1} sx={{ alignItems: "center" }}>
			{clusters.length > 1 ? (
				<Select size="small" value={current.id} onChange={(event) => change(event.target.value)} inputProps={{ "aria-label": "HAProxy cluster" }} sx={{ minWidth: 150 }}>
					{clusters.map((cluster) => (
						<MenuItem key={cluster.id} value={cluster.id}>
							{cluster.name}
						</MenuItem>
					))}
				</Select>
			) : null}
			<ClusterHealthChip status={status.data} loading={status.isPending} failed={status.isError} onOpen={setAnchor} />
			<Popover
				open={Boolean(anchor)}
				anchorEl={anchor}
				onClose={() => setAnchor(null)}
				anchorOrigin={{ vertical: "bottom", horizontal: "left" }}
				transformOrigin={{ vertical: "top", horizontal: "left" }}
			>
				{status.data ? <ClusterStatusPanel status={status.data} /> : <Typography sx={{ p: 2 }}>Instance status unavailable.</Typography>}
			</Popover>
		</Stack>
	);
}

function ClusterHealthChip({
	status,
	loading,
	failed,
	onOpen,
}: Readonly<{ status: ClusterStatus | undefined; loading: boolean; failed: boolean; onOpen: (anchor: HTMLElement) => void }>) {
	const health = summarize(status, failed);
	const reachable = status?.instances.filter((instance) => instance.reachable).length ?? 0;
	const label = loading ? "Checking…" : status ? `${reachable}/${status.instances.length} up` : "Unknown";

	return (
		<Tooltip title={health.message}>
			<Chip
				size="small"
				variant="outlined"
				color={health.color}
				icon={health.icon}
				label={label}
				onClick={(event) => onOpen(event.currentTarget)}
				data-testid="cluster-health"
			/>
		</Tooltip>
	);
}

function ClusterStatusPanel({ status }: Readonly<{ status: ClusterStatus }>) {
	const theme = useTheme();

	return (
		<Box sx={{ p: 2, minWidth: 320, maxWidth: 420 }} data-testid="cluster-status-panel">
			<Typography variant="subtitle2">{status.name}</Typography>
			<Typography variant="caption" sx={{ color: "text.secondary" }}>
				{status.vipHolder ? `VIP on ${status.vipHolder}` : (status.vipError ?? "VIP owner not probed")} · checked {new Date(status.checkedAt).toLocaleTimeString()}
			</Typography>
			<Divider sx={{ my: 1.5 }} />
			<Stack spacing={1}>
				{status.instances.map((instance) => (
					<Box
						key={instance.name}
						sx={{
							p: 1,
							borderRadius: 1,
							border: `1px solid ${theme.palette.divider}`,
							backgroundColor: instance.holdsVip ? alpha(theme.palette.primary.main, 0.08) : "transparent",
						}}
					>
						<Stack direction="row" spacing={1} sx={{ alignItems: "center" }}>
							<Typography variant="body2" sx={{ fontWeight: 600, flex: 1 }}>
								{instance.name}
							</Typography>
							<Chip size="small" label={instance.role === "Primary" ? "Primary · writes" : "Replica · read-only"} />
							{instance.holdsVip ? <Chip size="small" color="primary" label="VIP" /> : null}
						</Stack>
						<Typography variant="caption" sx={{ color: instance.reachable ? "text.secondary" : "error.main", display: "block", mt: 0.5 }}>
							{describe(instance)}
						</Typography>
					</Box>
				))}
			</Stack>
		</Box>
	);
}

export function describe(instance: ClusterInstanceStatus): string {
	if (!instance.reachable) return `Unreachable: ${instance.error ?? "no answer"}`;
	const sync =
		instance.role === "Primary"
			? "source of truth"
			: instance.inSync === true
				? "in sync"
				: instance.inSync === false
					? "configuration differs from the primary"
					: "sync unknown";
	const version = instance.configVersion == null ? "" : ` · v${instance.configVersion}`;
	const uptime = instance.uptimeSeconds == null ? "" : ` · up ${formatUptime(instance.uptimeSeconds)}`;
	return `${sync}${version}${uptime}`;
}

export function formatUptime(seconds: number): string {
	const days = Math.floor(seconds / 86_400);
	if (days > 0) return `${days}d`;
	const hours = Math.floor(seconds / 3_600);
	if (hours > 0) return `${hours}h`;
	return `${Math.max(1, Math.floor(seconds / 60))}m`;
}

type Health = { color: "success" | "warning" | "error" | "default"; icon: ReactElement; message: string };

export function summarize(status: ClusterStatus | undefined, failed = false): Health {
	if (failed) return { color: "error", icon: <ErrorOutlined />, message: "Unable to read the instance status." };
	if (!status) return { color: "default", icon: <HubOutlined />, message: "Instance status not loaded yet." };

	const primary = status.instances.find((instance) => instance.role === "Primary");
	if (!primary?.reachable) return { color: "error", icon: <ErrorOutlined />, message: "The primary is unreachable: saving will fail." };
	if (status.instances.some((instance) => !instance.reachable)) return { color: "warning", icon: <SyncProblemOutlined />, message: "A replica is unreachable." };
	if (!status.inSync) return { color: "warning", icon: <SyncProblemOutlined />, message: "A replica does not serve the primary's configuration yet." };
	return { color: "success", icon: <CheckCircleOutlined />, message: "Every instance serves the primary's configuration." };
}
