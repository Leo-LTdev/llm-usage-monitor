import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
import { IconButton, Menu, MenuItem } from "@mui/material";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

type Site = { name: string; url: string };

/** Published by the home page of the server, next to the monitor. Any other answer (none, or the monitor itself) is an error: no menu. */
async function getSites(): Promise<Site[]> {
	const response = await fetch(new URL("/sites.json", window.location.origin), { cache: "no-cache" });
	if (!response.ok) throw new Error(`/sites.json: ${response.status}`);
	return ((await response.json()) as Site[]).filter((site) => site.url.startsWith("https://"));
}

/** The arrow next to the title: every site of the server, read again each time it opens. */
export const SiteMenu = () => {
	const [anchor, setAnchor] = useState<HTMLElement | null>(null);
	const { data: sites = [], refetch } = useQuery({ queryKey: ["sites"], queryFn: getSites, retry: false });
	if (sites.length === 0) return null;

	return (
		<>
			<IconButton
				size="small"
				aria-label="Sites of the server"
				aria-haspopup="menu"
				aria-expanded={Boolean(anchor)}
				onClick={(event) => {
					setAnchor(event.currentTarget);
					void refetch();
				}}
			>
				<ExpandMoreIcon sx={{ transform: anchor ? "rotate(180deg)" : undefined }} />
			</IconButton>
			<Menu anchorEl={anchor} open={Boolean(anchor)} onClose={() => setAnchor(null)}>
				{sites.map(({ name, url }) => {
					const current = window.location.href.startsWith(url) && new URL(url).pathname !== "/";
					return (
						<MenuItem key={url} component="a" href={url} selected={current} aria-current={current ? "page" : undefined}>
							{name}
						</MenuItem>
					);
				})}
			</Menu>
		</>
	);
};
