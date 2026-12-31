import { Box, Chip, CircularProgress, Paper, Stack, Typography } from "@mui/material";
import type { ReactNode } from "react";
import type { AiSession } from "@/core/apis/generated/types.gen";
import { providerColor, providerLabel } from "@/core/dashboard";
import { fmtAgo, fmtWhen } from "@/core/format";
import { sessionState } from "@/core/sessions";
import { fmtTokens, fmtUsd } from "@/core/usage";
import { useAiSessions } from "@hooks/useAiSessions";
import { useNow } from "@hooks/useNow";
import { ProviderLogo } from "@components/dashboard/ProviderLogo";
import { PageHeader } from "@components/PageHeader";
import { QueryError } from "@components/QueryError";

const tokenCount = ({ tokens }: AiSession) => tokens.input + tokens.cacheRead + tokens.cacheWrite + tokens.output;

const Fact = ({ label, value, detail }: { label: string; value: ReactNode; detail?: string }) => (
	<Box sx={{ minWidth: 0 }}>
		<Typography variant="caption" sx={{ color: "text.secondary" }}>
			{label}
		</Typography>
		<Typography sx={{ fontSize: "0.9rem", fontWeight: 600, fontVariantNumeric: "tabular-nums" }}>{value}</Typography>
		{detail && (
			<Typography variant="caption" component="p" sx={{ color: "text.secondary" }}>
				{detail}
			</Typography>
		)}
	</Box>
);

const SessionRow = ({ session, machine, now }: { session: AiSession; machine?: string; now: number }) => {
	const state = sessionState(session, now);
	const name = session.name ?? "Untitled session";
	return (
		<Box
			component="li"
			aria-label={name}
			sx={{
				display: "grid",
				gridTemplateColumns: { xs: "repeat(3, minmax(0, 1fr))", md: "minmax(0, 2.2fr) minmax(0, 1.6fr) repeat(3, minmax(0, 1fr))" },
				gap: 2,
				alignItems: "start",
				p: 2,
				"& + &": { borderTop: 1, borderColor: "divider" },
			}}
		>
			<Stack direction="row" spacing={1.25} sx={{ gridColumn: { xs: "1 / -1", md: "auto" }, minWidth: 0 }}>
				<ProviderLogo provider={session.provider} titleAccess={providerLabel[session.provider]} sx={{ fontSize: 18, mt: 0.25, color: providerColor[session.provider] }} />
				<Box sx={{ minWidth: 0 }}>
					<Typography sx={{ fontWeight: 700, overflowWrap: "anywhere" }}>{name}</Typography>
					{machine && (
						<Typography variant="caption" sx={{ color: "text.secondary" }}>
							{machine}
						</Typography>
					)}
				</Box>
			</Stack>
			<Stack direction="row" spacing={1} useFlexGap sx={{ gridColumn: { xs: "1 / -1", md: "auto" }, flexWrap: "wrap", alignItems: "center" }}>
				<Chip size="small" variant="outlined" color={state.color} label={state.label} />
				<Typography variant="body2" sx={{ color: "text.secondary" }}>
					{state.detail}
				</Typography>
			</Stack>
			<Fact label="Opened" value={session.openedAt ? fmtAgo(session.openedAt, now) : "—"} detail={session.openedAt ? fmtWhen(session.openedAt, now) : undefined} />
			<Fact label="Last answer" value={session.lastActivityAt ? fmtAgo(session.lastActivityAt, now) : "—"} />
			<Fact
				label="Used"
				value={tokenCount(session) === 0 ? "—" : session.costUsd === null ? "Unpriced" : fmtUsd(session.costUsd)}
				detail={`${fmtTokens(tokenCount(session))} tokens`}
			/>
		</Box>
	);
};

export const SessionsPage = () => {
	const query = useAiSessions();
	const now = useNow(10_000);
	const { data } = query;
	const machines = new Map(data?.machines.map((machine) => [machine.id, machine.name]));
	const groups = [
		{ title: "Open", sessions: data?.sessions.filter((session) => session.status !== "closed") ?? [], empty: "No open session." },
		{ title: "Closed", sessions: data?.sessions.filter((session) => session.status === "closed") ?? [], empty: "No closed session." },
	];

	return (
		<Stack spacing={2}>
			<PageHeader overline="04 / Sessions" title="Sessions">
				<Typography variant="body2" sx={{ color: "text.secondary" }}>
					The Claude Code sessions of your workstations, live on Linux and every minute elsewhere, and every minute the local models loaded by Ollama. Gemini does not
					publish the state of its own. The cost is the API equivalent; for a local model, what a host would charge for it.
				</Typography>
			</PageHeader>
			<QueryError query={query} subject="the sessions" />
			{query.isPending && <CircularProgress aria-label="Loading the sessions" />}
			{data &&
				groups.map(({ title, sessions, empty }) => (
					<Paper key={title} component="section" aria-label={title} variant="outlined">
						<Typography variant="h6" component="h2" sx={{ p: 2, pb: sessions.length > 0 ? 0 : 2 }}>
							{title}
						</Typography>
						{sessions.length > 0 ? (
							<Box component="ul" sx={{ listStyle: "none", m: 0, p: 0 }}>
								{sessions.map((session) => (
									<SessionRow
										key={`${session.machineId}:${session.provider}:${session.id}`}
										session={session}
										machine={machines.get(session.machineId)}
										now={now}
									/>
								))}
							</Box>
						) : (
							<Typography variant="body2" sx={{ px: 2, pb: 2, color: "text.secondary" }}>
								{empty}
							</Typography>
						)}
					</Paper>
				))}
		</Stack>
	);
};
