import { Button, Stack, Typography } from "@mui/material";
import { type ReactNode, useEffect, useState } from "react";
import { type AuthFailure, onAuthFailure } from "@/core/apis/api-error";
import { AppLogo } from "@components/AppLogo";

const explanations: Record<AuthFailure, string> = {
	401: "The request carries no Tailscale account. Open the monitor by its Tailscale address, from a device signed in to your account and without a tag.",
	403: "This device is signed in to Tailscale with an account that is not the one of the monitor.",
};

/** Tailscale signs the user in: the only screen left is the refusal of the API, whichever call received it. */
export const ProtectedRoute = ({ children }: { children: ReactNode }) => {
	const [failure, setFailure] = useState<AuthFailure | null>(null);

	useEffect(() => onAuthFailure(setFailure), []);

	if (failure === null) return children;

	return (
		<Stack component="main" sx={{ minHeight: "100vh", alignItems: "center", justifyContent: "center", p: 3 }}>
			<Stack spacing={3} sx={{ width: "100%", maxWidth: 540, p: { xs: 3, sm: 6 }, border: 1, borderColor: "divider", borderRadius: 2, bgcolor: "background.paper" }}>
				<AppLogo size={56} filled />
				<Typography variant="overline" color="primary">
					LLM Usage Monitor
				</Typography>
				<Typography variant="h1" sx={{ fontSize: { xs: "2rem", sm: "2.75rem" } }}>
					Access denied
				</Typography>
				<Typography sx={{ color: "text.secondary" }}>{explanations[failure]}</Typography>
				<Button variant="contained" onClick={() => window.location.reload()} size="large">
					Try again
				</Button>
			</Stack>
		</Stack>
	);
};
