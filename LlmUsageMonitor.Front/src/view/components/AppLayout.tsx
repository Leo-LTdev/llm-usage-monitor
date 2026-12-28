import DashboardOutlinedIcon from "@mui/icons-material/DashboardOutlined";
import HistoryOutlinedIcon from "@mui/icons-material/HistoryOutlined";
import InsightsOutlinedIcon from "@mui/icons-material/InsightsOutlined";
import TerminalOutlinedIcon from "@mui/icons-material/TerminalOutlined";
import TuneIcon from "@mui/icons-material/Tune";
import { Box, Button, Stack, Typography } from "@mui/material";
import { NavLink, Outlet } from "react-router";
import { routes } from "@/config/routes";
import { runtimeConfig } from "@/config/runtime.config";
import { AppLogo } from "@components/AppLogo";
import { SiteMenu } from "@components/SiteMenu";

export const AppLayout = () => {
	return (
		<Box sx={{ display: { md: "flex" }, minHeight: "100vh" }}>
			<Box
				component="a"
				href="#main"
				sx={{ position: "fixed", left: 16, top: -100, zIndex: 10, bgcolor: "primary.main", color: "primary.contrastText", p: 2, "&:focus": { top: 16 } }}
			>
				Skip to content
			</Box>
			<Box
				component="aside"
				sx={{
					width: { md: 264, xl: 300 },
					flexShrink: 0,
					borderRight: { md: 1 },
					borderBottom: { xs: 1, md: 0 },
					borderColor: "divider",
					bgcolor: "background.paper",
					p: { xs: 2, md: 3 },
					display: "flex",
					flexDirection: "column",
					position: { md: "sticky" },
					top: 0,
					height: { md: "100vh" },
				}}
			>
				<Stack direction="row" spacing={1.5} sx={{ alignItems: "center", mb: { xs: 2, md: 6 } }}>
					<AppLogo />
					<Box>
						<Typography sx={{ fontWeight: 700, letterSpacing: "-0.04em" }}>LLM Monitor</Typography>
						<Typography variant="overline" sx={{ color: "text.secondary" }}>
							Usage & automation
						</Typography>
					</Box>
					<SiteMenu />
				</Stack>
				<Typography variant="overline" sx={{ color: "text.secondary", mb: 1, display: { xs: "none", md: "block" } }}>
					Control space
				</Typography>
				<Stack
					component="nav"
					aria-label="Main navigation"
					direction={{ xs: "row", md: "column" }}
					spacing={{ xs: 0.5, sm: 1 }}
					sx={{
						"& .MuiButton-root": {
							// Five links do not fit side by side on a phone: the icon goes above its label.
							flexDirection: { xs: "column", sm: "row" },
							justifyContent: { xs: "center", sm: "flex-start" },
							color: "text.secondary",
							fontSize: { xs: "0.75rem", sm: "0.95rem" },
							py: { xs: 1, sm: 1.5 },
							px: { xs: 0.5, sm: 1, md: 2 },
							minWidth: 0,
							flex: { xs: 1, md: "initial" },
						},
						"& .MuiButton-startIcon": { ml: 0, mr: { xs: 0, sm: 0.75, md: 1 } },
						"& .active": { bgcolor: "surface.selected", color: "text.primary" },
					}}
				>
					<Button component={NavLink} to={routes.dashboard} end startIcon={<DashboardOutlinedIcon />}>
						<Box component="span" sx={{ display: { xs: "none", sm: "inline" } }}>
							Dashboard
						</Box>
						<Box component="span" sx={{ display: { xs: "inline", sm: "none" } }}>
							Home
						</Box>
					</Button>
					<Button component={NavLink} to={routes.history} startIcon={<HistoryOutlinedIcon />}>
						History
					</Button>
					<Button component={NavLink} to={routes.usage} startIcon={<InsightsOutlinedIcon />}>
						Usage
					</Button>
					<Button component={NavLink} to={routes.sessions} startIcon={<TerminalOutlinedIcon />}>
						Sessions
					</Button>
					<Button component={NavLink} to={routes.settings} startIcon={<TuneIcon />}>
						Settings
					</Button>
				</Stack>
				<Box sx={{ mt: "auto", pt: { xs: 2, md: 4 } }}>
					<Typography variant="caption" component="p" sx={{ color: "text.secondary", fontFamily: "IBM Plex Mono", borderTop: 1, borderColor: "divider", pt: 2 }}>
						v{runtimeConfig.version}
					</Typography>
				</Box>
			</Box>
			<Box component="main" id="main" tabIndex={-1} sx={{ p: { xs: 2, sm: 3, xl: 5 }, width: "100%", minWidth: 0, maxWidth: 1900, mx: "auto" }}>
				<Outlet />
			</Box>
		</Box>
	);
};
