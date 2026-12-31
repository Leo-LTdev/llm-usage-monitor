import { Box, Chip, Grid, Paper, Stack, Typography } from "@mui/material";
import { useQuery } from "@tanstack/react-query";
import { getTokenUsageOptions } from "@/core/apis/generated/@tanstack/react-query.gen";
import { providerColor, providerLabel } from "@/core/dashboard";
import { sessionState } from "@/core/sessions";
import { fmtTokens, fmtUsd, summarize } from "@/core/usage";
import { useAiSessions } from "@hooks/useAiSessions";
import { ProviderLogo } from "./ProviderLogo";

/** The last local model of each workstation and what they all used: no subscription, so no limit to show. Absent until one runs. */
export const LocalModels = ({ now }: { now: number }) => {
	const { data: report } = useAiSessions();
	const { data: usage } = useQuery({ ...getTokenUsageOptions({ query: { range: "24h" } }), refetchInterval: 60_000 });
	const sessions = report?.sessions.filter((session) => session.provider === "local") ?? [];
	if (!report || sessions.length === 0) return null;

	// The report lists the open sessions first, then the last ones.
	const last = report.machines.flatMap((machine) => sessions.find((session) => session.machineId === machine.id) ?? []);
	const used = usage && summarize(usage, "cost").providers.find((summary) => summary.provider === "local");

	return (
		<Grid size={{ xs: 12, md: 6, xl: 4 }}>
			<Paper component="section" aria-label={providerLabel.local} variant="outlined" sx={{ p: 2, height: "100%" }}>
				<Stack direction="row" spacing={1} sx={{ alignItems: "center", mb: 1.5 }}>
					<ProviderLogo provider="local" sx={{ color: providerColor.local, fontSize: 20, mr: 0.25 }} />
					<Typography variant="h6" component="h2" sx={{ fontWeight: 700 }}>
						{providerLabel.local}
					</Typography>
				</Stack>
				<Stack spacing={1}>
					{last.map((session) => {
						const state = sessionState(session, now);
						return (
							<Box key={session.machineId}>
								<Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: "center", flexWrap: "wrap" }}>
									<Typography sx={{ fontWeight: 600, overflowWrap: "anywhere" }}>{session.name}</Typography>
									<Chip size="small" variant="outlined" color={state.color} label={state.label} />
								</Stack>
								<Typography variant="body2" sx={{ color: "text.secondary" }}>
									{report.machines.find((machine) => machine.id === session.machineId)?.name} · {state.detail}
								</Typography>
							</Box>
						);
					})}
				</Stack>
				{used && (
					<Typography variant="body2" sx={{ color: "text.secondary", mt: 1.5 }}>
						{fmtTokens(used.tokens)} tokens over the last 24 h{used.priced && `, an API equivalent of ${fmtUsd(used.cost)}`}.
					</Typography>
				)}
			</Paper>
		</Grid>
	);
};
