import { useMemo, useRef, useState, type SubmitEvent } from "react";
import { Close, DeleteOutlined, EditOutlined, LanOutlined } from "@mui/icons-material";
import { Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle, IconButton, Stack, TextField, Tooltip, Typography, useMediaQuery } from "@mui/material";
import { alpha, keyframes, useTheme } from "@mui/material/styles";
import {
	bitWidth,
	describeAddressCount,
	getAddressRange,
	inspectSourceEntries,
	parseSourceAddress,
	parseSourceValue,
	serializeSourceValue,
	splitAddressInput,
	type InspectedSourceEntry,
	type ParsedSourceAddress,
} from "./cidr.utils";

const MONO_FONT = "'IBM Plex Mono', 'Cascadia Code', 'Fira Code', Consolas, monospace";

const fillIn = keyframes`
	from { transform: scaleY(0.2); opacity: 0; }
	to { transform: scaleY(1); opacity: 1; }
`;

type SourceAddressFieldProps = {
	aclName: string;
	value: string | null | undefined;
	onChange: (nextValue: string | null) => void;
};

/** Read-only summary of a `src` ACL with a dialog to manage its addresses. */
export function SourceAddressField({ aclName, value, onChange }: Readonly<SourceAddressFieldProps>) {
	const theme = useTheme();
	const [open, setOpen] = useState(false);
	const [openCount, setOpenCount] = useState(0);
	const inspected = useMemo(() => inspectSourceEntries(parseSourceValue(value).entries), [value]);
	const invalidCount = inspected.filter((entry) => entry.issue?.kind === "invalid").length;

	const openDialog = () => {
		setOpenCount((count) => count + 1);
		setOpen(true);
	};

	return (
		<Box
			component="fieldset"
			sx={{
				m: 0,
				px: 1.5,
				pt: 0.5,
				pb: 1.25,
				minWidth: 0,
				border: `1px solid ${alpha(theme.palette.text.primary, 0.23)}`,
				borderRadius: `${theme.shape.borderRadius}px`,
				backgroundColor: theme.palette.mode === "light" ? alpha("#ffffff", 0.78) : alpha("#09111f", 0.58),
			}}
		>
			<Typography component="legend" variant="caption" sx={{ px: 0.5, color: "text.secondary" }}>
				Source addresses
			</Typography>
			<Stack direction={{ xs: "column", sm: "row" }} spacing={1.5} sx={{ alignItems: { xs: "stretch", sm: "center" } }}>
				<Box sx={{ flex: 1, minWidth: 0, display: "flex", flexWrap: "wrap", gap: 0.75 }}>
					{inspected.length > 0 ? (
						inspected.map((entry, index) => (
							<Chip
								key={`${entry.text}-${index}`}
								size="small"
								label={entry.text}
								color={entry.issue?.kind === "invalid" ? "error" : "default"}
								variant={entry.issue?.kind === "invalid" ? "outlined" : "filled"}
								onClick={openDialog}
								sx={{ fontFamily: MONO_FONT, fontSize: 12.5 }}
							/>
						))
					) : (
						<Typography variant="body2" sx={{ color: "text.secondary", py: 0.25 }}>
							No address yet. This ACL matches no request until you add one.
						</Typography>
					)}
				</Box>
				<Button size="small" variant="outlined" startIcon={<LanOutlined fontSize="small" />} onClick={openDialog} sx={{ flexShrink: 0 }}>
					{inspected.length > 0 ? "Manage addresses" : "Add addresses"}
				</Button>
			</Stack>
			{invalidCount > 0 ? (
				<Typography variant="caption" sx={{ display: "block", mt: 1, color: "error.main" }}>
					{invalidCount === 1 ? "1 entry is not a valid IP address or range." : `${invalidCount} entries are not valid IP addresses or ranges.`} Open the editor to fix
					it.
				</Typography>
			) : null}
			<SourceAddressDialog
				key={openCount}
				open={open}
				aclName={aclName}
				value={value}
				onClose={() => setOpen(false)}
				onApply={(nextValue) => {
					onChange(nextValue);
					setOpen(false);
				}}
			/>
		</Box>
	);
}

type SourceAddressDialogProps = {
	open: boolean;
	aclName: string;
	value: string | null | undefined;
	onClose: () => void;
	onApply: (nextValue: string | null) => void;
};

export function SourceAddressDialog({ open, aclName, value, onClose, onApply }: Readonly<SourceAddressDialogProps>) {
	const theme = useTheme();
	const fullScreen = useMediaQuery(theme.breakpoints.down("sm"));
	const initial = useMemo(() => parseSourceValue(value), [value]);
	const [entries, setEntries] = useState<string[]>(initial.entries);
	const [draft, setDraft] = useState("");
	const [draftError, setDraftError] = useState<string | null>(null);
	const [freshEntries, setFreshEntries] = useState<Set<string>>(new Set());
	const inputRef = useRef<HTMLInputElement>(null);

	const inspected = useMemo(() => inspectSourceEntries(entries), [entries]);
	const draftTokens = splitAddressInput(draft);
	const nextValue = serializeSourceValue({ flags: initial.flags, entries });
	const hasChanges = nextValue !== serializeSourceValue(initial);

	/** Moves the typed tokens into the list. Returns the resulting list, or null when a token is invalid. */
	const commitDraft = (): string[] | null => {
		if (draftTokens.length === 0) {
			setDraftError(null);
			return entries;
		}

		const invalid = draftTokens.filter((token) => parseSourceAddress(token) === null);
		if (invalid.length > 0) {
			setDraftError(
				invalid.length === 1
					? `“${invalid[0]}” is not an IP address or range. Use a form like 10.0.0.5, 10.0.1.0/24 or 2001:db8::/32.`
					: `${invalid.map((token) => `“${token}”`).join(", ")} are not IP addresses or ranges.`
			);
			return null;
		}

		const known = new Set(entries.map((entry) => parseSourceAddress(entry)?.canonical ?? entry));
		const added: string[] = [];
		for (const token of draftTokens) {
			const canonical = parseSourceAddress(token)!.canonical;
			if (!known.has(canonical)) {
				known.add(canonical);
				added.push(canonical);
			}
		}

		const next = [...entries, ...added];
		setEntries(next);
		setFreshEntries(new Set(added));
		setDraft("");
		setDraftError(added.length === 0 ? "Already in the list." : null);
		return next;
	};

	const handleAdd = (event: SubmitEvent) => {
		event.preventDefault();
		commitDraft();
		inputRef.current?.focus();
	};

	const handleApply = () => {
		const next = commitDraft();
		if (next === null) {
			return;
		}
		onApply(serializeSourceValue({ flags: initial.flags, entries: next }));
	};

	const replaceEntry = (index: number, nextText: string) => {
		setEntries((current) => current.map((entry, position) => (position === index ? nextText : entry)));
	};

	const removeEntry = (index: number) => {
		setEntries((current) => current.filter((_, position) => position !== index));
	};

	const editEntry = (index: number) => {
		setDraft((current) => [current.trim(), entries[index]].filter(Boolean).join(" "));
		setDraftError(null);
		removeEntry(index);
		inputRef.current?.focus();
	};

	const draftHelper = draftError ?? (draftTokens.length > 1 ? `Adds ${draftTokens.length} entries.` : "Paste several at once, separated by spaces, commas or new lines.");

	return (
		<Dialog
			open={open}
			onClose={onClose}
			fullWidth
			maxWidth="md"
			fullScreen={fullScreen}
			aria-labelledby="source-address-dialog-title"
			slotProps={{ paper: { sx: { backgroundColor: theme.palette.background.paper } } }}
		>
			<DialogTitle id="source-address-dialog-title" sx={{ pr: 7, pb: 1, textTransform: "none", letterSpacing: "normal" }}>
				<Typography component="span" variant="h5" sx={{ display: "block", fontWeight: 700, letterSpacing: "0.01em" }}>
					Addresses for{" "}
					<Box component="span" sx={{ fontFamily: MONO_FONT, fontWeight: 600 }}>
						{aclName || "this ACL"}
					</Box>
				</Typography>
				<Typography component="span" variant="body2" sx={{ display: "block", color: "text.secondary", mt: 0.5 }}>
					A request matches when its client IP falls inside any of these.
				</Typography>
				<IconButton aria-label="Close" onClick={onClose} sx={{ position: "absolute", right: 12, top: 12 }}>
					<Close />
				</IconButton>
			</DialogTitle>

			<DialogContent sx={{ pt: 1 }}>
				<Box component="form" onSubmit={handleAdd} noValidate sx={{ display: "flex", gap: 1, alignItems: "flex-start", pt: 1 }}>
					<TextField
						inputRef={inputRef}
						autoFocus
						fullWidth
						size="small"
						label="IP address or range"
						placeholder="10.0.20.0/24"
						value={draft}
						error={Boolean(draftError) && draftError !== "Already in the list."}
						helperText={draftHelper}
						onChange={(event) => {
							setDraft(event.target.value);
							setDraftError(null);
						}}
						slotProps={{ htmlInput: { spellCheck: false, autoComplete: "off", style: { fontFamily: MONO_FONT } } }}
					/>
					<Button type="submit" variant="contained" disabled={draftTokens.length === 0} sx={{ flexShrink: 0, minHeight: 40 }}>
						Add
					</Button>
				</Box>

				{initial.flags.length > 0 ? (
					<Typography variant="body2" sx={{ mt: 2, color: "text.secondary" }}>
						Match options kept as written:{" "}
						<Box component="code" sx={{ fontFamily: MONO_FONT, color: "text.primary" }}>
							{initial.flags.join(" ")}
						</Box>
					</Typography>
				) : null}

				<Stack direction="row" sx={{ mt: 3, mb: 1, alignItems: "baseline", justifyContent: "space-between" }}>
					<Typography variant="subtitle1">{entries.length === 1 ? "1 entry" : `${entries.length} entries`}</Typography>
					<Typography variant="caption" sx={{ color: "text.secondary" }}>
						Filled bits are fixed by the prefix
					</Typography>
				</Stack>

				{entries.length > 0 ? (
					<Box
						component="ul"
						sx={{
							listStyle: "none",
							m: 0,
							p: 0,
							border: `1px solid ${theme.palette.divider}`,
							borderRadius: "12px",
							overflow: "hidden",
						}}
					>
						{inspected.map((entry, index) => (
							<SourceEntryRow
								key={`${entry.text}-${index}`}
								entry={entry}
								fresh={freshEntries.has(entry.text)}
								onEdit={() => editEntry(index)}
								onRemove={() => removeEntry(index)}
								onReplace={(nextText) => replaceEntry(index, nextText)}
							/>
						))}
					</Box>
				) : (
					<Box sx={{ border: `1px dashed ${alpha(theme.palette.text.primary, 0.2)}`, borderRadius: "12px", px: 2, py: 3 }}>
						<Typography variant="body2" sx={{ color: "text.secondary" }}>
							No address yet. Add a single IP like 10.0.0.5 or a range like 10.0.1.0/24; until then this ACL matches no request.
						</Typography>
					</Box>
				)}
			</DialogContent>

			<DialogActions sx={{ px: 3, py: 2, gap: 1.5, flexWrap: { xs: "wrap", sm: "nowrap" } }}>
				<Box
					component="code"
					title={`acl ${aclName} src ${nextValue ?? ""}`}
					sx={{
						flex: 1,
						minWidth: 0,
						fontFamily: MONO_FONT,
						fontSize: 12,
						color: "text.secondary",
						whiteSpace: "nowrap",
						overflow: "hidden",
						textOverflow: "ellipsis",
						order: { xs: 1, sm: 0 },
						flexBasis: { xs: "100%", sm: "auto" },
					}}
				>
					<Box component="span" sx={{ color: "primary.main" }}>
						acl
					</Box>{" "}
					{aclName} src {nextValue ?? ""}
				</Box>
				<Button onClick={onClose}>Cancel</Button>
				<Button variant="contained" onClick={handleApply} disabled={!hasChanges && draftTokens.length === 0}>
					Apply changes
				</Button>
			</DialogActions>
		</Dialog>
	);
}

type SourceEntryRowProps = {
	entry: InspectedSourceEntry;
	fresh: boolean;
	onEdit: () => void;
	onRemove: () => void;
	onReplace: (nextText: string) => void;
};

function SourceEntryRow({ entry, fresh, onEdit, onRemove, onReplace }: Readonly<SourceEntryRowProps>) {
	const theme = useTheme();
	const { parsed, issue } = entry;
	const range = parsed ? getAddressRange(parsed) : null;
	const isInvalid = issue?.kind === "invalid";

	return (
		<Box
			component="li"
			sx={{
				px: 2,
				py: 1.5,
				display: "grid",
				gridTemplateColumns: "minmax(0, 1fr) auto",
				columnGap: 2,
				rowGap: 0.75,
				"& + &": { borderTop: `1px solid ${theme.palette.divider}` },
				backgroundColor: isInvalid ? alpha(theme.palette.error.main, 0.06) : undefined,
			}}
		>
			<Stack direction="row" spacing={1.5} sx={{ gridColumn: 1, gridRow: 1, alignItems: "baseline", minWidth: 0, flexWrap: "wrap" }}>
				<Typography sx={{ fontFamily: MONO_FONT, fontSize: 15, fontWeight: 600, color: isInvalid ? "error.main" : "text.primary", wordBreak: "break-all" }}>
					{entry.text}
				</Typography>
				{parsed ? (
					<Typography variant="body2" sx={{ color: "text.secondary" }}>
						{describeAddressCount(parsed)}
					</Typography>
				) : null}
			</Stack>

			<Stack direction="row" spacing={0.25} sx={{ gridRow: { xs: "1", sm: "1 / span 3" }, gridColumn: 2, alignSelf: "center" }}>
				<Tooltip title="Edit">
					<IconButton size="small" aria-label={`Edit ${entry.text}`} onClick={onEdit}>
						<EditOutlined fontSize="small" />
					</IconButton>
				</Tooltip>
				<Tooltip title="Remove">
					<IconButton size="small" aria-label={`Remove ${entry.text}`} onClick={onRemove}>
						<DeleteOutlined fontSize="small" />
					</IconButton>
				</Tooltip>
			</Stack>

			{parsed ? <PrefixRuler parsed={parsed} animate={fresh} /> : null}

			<Box sx={{ gridColumn: { xs: "1 / span 2", sm: 1 }, minWidth: 0 }}>
				{range && parsed?.hasPrefix ? (
					<Typography variant="body2" sx={{ fontFamily: MONO_FONT, fontSize: 12.5, color: "text.secondary" }}>
						{range.first} – {range.last}
					</Typography>
				) : null}
				<EntryIssue text={entry.text} issue={issue} onRemove={onRemove} onReplace={onReplace} />
			</Box>
		</Box>
	);
}

function EntryIssue({
	text,
	issue,
	onRemove,
	onReplace,
}: Readonly<{ text: string; issue: InspectedSourceEntry["issue"]; onRemove: () => void; onReplace: (nextText: string) => void }>) {
	if (!issue) {
		return null;
	}

	const content = describeIssue(text, issue, onRemove, onReplace);

	return (
		<Stack direction="row" spacing={1} sx={{ alignItems: "center", mt: 0.25, flexWrap: "wrap" }}>
			<Typography variant="body2" sx={{ color: content.color }}>
				{content.text}
			</Typography>
			{content.action ? (
				<Button size="small" color="warning" onClick={content.action.run} sx={{ minWidth: 0, px: 1, py: 0 }}>
					{content.action.label}
				</Button>
			) : null}
		</Stack>
	);
}

function describeIssue(text: string, issue: NonNullable<InspectedSourceEntry["issue"]>, onRemove: () => void, onReplace: (nextText: string) => void) {
	switch (issue.kind) {
		case "invalid":
			return { color: "error.main", text: "Not an IP address or range. HAProxy will refuse this configuration.", action: null };
		case "duplicate":
			return { color: "warning.main", text: text === issue.of ? "Listed twice." : `Same range as ${issue.of}.`, action: { label: "Remove", run: onRemove } };
		case "covered":
			return { color: "warning.main", text: `Already inside ${issue.by}.`, action: { label: "Remove", run: onRemove } };
		case "host-bits":
			return {
				color: "warning.main",
				text: `Host bits are set, so HAProxy matches ${issue.network}.`,
				action: { label: `Use ${issue.network}`, run: () => onReplace(issue.network) },
			};
	}
}

/** One cell per address bit, grouped by octet (IPv4) or hextet (IPv6). */
function PrefixRuler({ parsed, animate }: Readonly<{ parsed: ParsedSourceAddress; animate: boolean }>) {
	const theme = useTheme();
	const width = bitWidth(parsed.family);
	const groupSize = parsed.family === 4 ? 8 : 16;
	const cellGap = parsed.family === 4 ? "2px" : "0px";

	const groups = Array.from({ length: width / groupSize }, (_, groupIndex) =>
		Array.from({ length: groupSize }, (_, offset) => {
			const bit = groupIndex * groupSize + offset;
			const isNetwork = bit < parsed.prefix;
			const isSet = ((parsed.address >> BigInt(width - 1 - bit)) & BigInt(1)) === BigInt(1);
			return { bit, isNetwork, strayHostBit: !isNetwork && isSet };
		})
	);

	return (
		<Box aria-hidden="true" sx={{ gridColumn: { xs: "1 / span 2", sm: 1 }, display: "flex", gap: "5px", height: 10, mt: 0.25 }}>
			{groups.map((cells, groupIndex) => (
				<Box key={groupIndex} sx={{ flex: 1, display: "flex", gap: cellGap }}>
					{cells.map((cell) => (
						<Box
							key={cell.bit}
							sx={{
								flex: 1,
								borderRadius: parsed.family === 4 ? "2px" : 0,
								backgroundColor: cell.isNetwork
									? theme.palette.primary.main
									: cell.strayHostBit
										? theme.palette.warning.main
										: alpha(theme.palette.text.primary, theme.palette.mode === "dark" ? 0.09 : 0.08),
								transformOrigin: "bottom",
								...(animate && cell.isNetwork
									? {
											animation: `${fillIn} 280ms ${theme.transitions.easing.easeOut} both`,
											animationDelay: `${Math.round((cell.bit / width) * 360)}ms`,
											"@media (prefers-reduced-motion: reduce)": { animation: "none" },
										}
									: null),
							}}
						/>
					))}
				</Box>
			))}
		</Box>
	);
}
