import RocketLaunchOutlinedIcon from "@mui/icons-material/RocketLaunchOutlined";
import { Alert, Autocomplete, MenuItem, Stack, TextField, Typography } from "@mui/material";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { type FormEvent, useState } from "react";
import { getSessionSetupsQueryKey, proposeSessionSetupMutation } from "@/core/apis/generated/@tanstack/react-query.gen";
import type { AssistantSetup, ReasoningEffort, SessionSetup, WorkstationSetup } from "@/core/apis/generated/types.gen";
import { providerLabel, type SubscriptionProvider, subscriptionProviders as assistants } from "@/core/dashboard";
import { type FieldErrors, serverFieldErrors } from "@/core/settings.validation";
import { SaveBar, SettingsSection, useDraft } from "./SettingsSection";

const models: Record<SubscriptionProvider, string[]> = {
	claude: ["claude-fable-5-2", "claude-opus-5-6", "claude-sonnet-5-6", "claude-haiku-5-5"],
	codex: ["gpt-6-luna"],
	copilot: ["auto"],
	gemini: [],
};

/** What each assistant accepts as a default in its settings file, same lists as the API. */
const efforts: Record<SubscriptionProvider, ReasoningEffort[]> = {
	claude: ["low", "medium", "high", "xhigh"],
	codex: ["low", "medium", "high", "xhigh", "max", "ultra"],
	copilot: ["none", "low", "medium", "high", "xhigh", "max"],
	gemini: [],
};

const notes: Record<SubscriptionProvider, string> = {
	claude: "Claude Code in a terminal. The Claude app keeps the model and the effort last picked in it; the prompt applies to both.",
	codex: "Every Codex session.",
	copilot: "Copilot CLI only.",
	gemini: "Antigravity CLI: the effort is part of the name of the model. The prompt also applies to the Antigravity app.",
};

/** What the new AI sessions of a workstation start with. A change is only applied once accepted there. */
export function SessionSetupSection({ workstation }: { workstation: WorkstationSetup }) {
	const { machineId, machineName, current, proposed } = workstation;
	const queryClient = useQueryClient();
	const { values, edit, settle } = useDraft<SessionSetup>(proposed ?? current);
	const [assistant, setAssistant] = useState<SubscriptionProvider>(assistants.find((name) => current[name]) ?? "claude");
	const [errors, setErrors] = useState<FieldErrors>({});
	const save = useMutation({
		...proposeSessionSetupMutation(),
		onSuccess: (saved, { body }) => {
			queryClient.setQueryData<WorkstationSetup[]>(getSessionSetupsQueryKey(), (list) => list?.map((item) => (item.machineId === machineId ? saved : item)));
			settle(body);
		},
		onError: (error) => {
			const fields = serverFieldErrors(error);
			setErrors(fields);
			const refused = assistants.find((name) => fields[`${name}.model`] || fields[`${name}.effort`]);
			if (refused) setAssistant(refused);
		},
	});

	const setValues = (next: Partial<SessionSetup>) => {
		edit({ ...values, ...next });
		if (save.isSuccess) save.reset();
	};
	const chosen: AssistantSetup = values[assistant] ?? { model: null, effort: null };
	const setChosen = (next: Partial<AssistantSetup>) => setValues({ [assistant]: { ...chosen, ...next } });

	const submit = (event: FormEvent) => {
		event.preventDefault();
		setErrors({});
		save.mutate({ path: { machineId }, body: values });
	};

	return (
		<SettingsSection
			title={`New sessions · ${machineName}`}
			subtitle="The prompt every new AI session reads first, and its default model and effort."
			icon={<RocketLaunchOutlinedIcon fontSize="small" />}
			onSubmit={submit}
			actions={
				<SaveBar pending={save.isPending} saved={save.isSuccess} savedText={proposed ? "Sent to the workstation." : "In use on the workstation."} error={save.error} />
			}
		>
			{proposed && (
				<Alert severity="info">
					Waiting for your agreement on {machineName}: run <code>llm-usage review</code> there. Until then, nothing changes.
				</Alert>
			)}
			<TextField
				label="Prompt"
				multiline
				minRows={6}
				maxRows={24}
				value={values.guide}
				onChange={(event) => setValues({ guide: event.target.value })}
				error={Boolean(errors.guide)}
				helperText={errors.guide}
			/>
			<Stack direction={{ xs: "column", sm: "row" }} spacing={1.5} sx={{ alignItems: { sm: "flex-start" } }}>
				<TextField select label="AI" value={assistant} onChange={(event) => setAssistant(event.target.value as SubscriptionProvider)} sx={{ minWidth: 200 }}>
					{assistants.map((name) => (
						<MenuItem key={name} value={name} disabled={!current[name]}>
							{current[name] ? providerLabel[name] : `${providerLabel[name]} (not installed)`}
						</MenuItem>
					))}
				</TextField>
				<Autocomplete
					key={assistant}
					freeSolo
					autoSelect
					disabled={!current[assistant]}
					sx={{ flex: 1, minWidth: 0, maxWidth: { sm: 320 } }}
					options={models[assistant]}
					inputValue={chosen.model ?? ""}
					onInputChange={(_, model) => setChosen({ model: model || null })}
					renderInput={(params) => (
						<TextField {...params} label="Model" placeholder="Default" error={Boolean(errors[`${assistant}.model`])} helperText={errors[`${assistant}.model`]} />
					)}
				/>
				{efforts[assistant].length > 0 && (
					<TextField
						select
						label="Thinking"
						disabled={!current[assistant]}
						sx={{ minWidth: 130 }}
						value={chosen.effort ?? "default"}
						onChange={(event) => setChosen({ effort: event.target.value === "default" ? null : (event.target.value as ReasoningEffort) })}
						error={Boolean(errors[`${assistant}.effort`])}
						helperText={errors[`${assistant}.effort`]}
					>
						<MenuItem value="default">default</MenuItem>
						{efforts[assistant].map((effort) => (
							<MenuItem key={effort} value={effort}>
								{effort}
							</MenuItem>
						))}
					</TextField>
				)}
			</Stack>
			<Typography variant="caption" sx={{ color: "text.secondary" }}>
				{notes[assistant]}
			</Typography>
		</SettingsSection>
	);
}
