import { ThemeProvider } from "@mui/material";
import { QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";
import { describe, expect, it } from "vite-plus/test";
import { appRoutes, publicPath } from "@/view/router";
import { theme } from "@/view/theme";
import { mockApi, testQueryClient } from "./render";

mockApi();

const renderApp = (path: string) =>
	render(
		<ThemeProvider theme={theme}>
			<QueryClientProvider client={testQueryClient()}>
				<RouterProvider router={createMemoryRouter(appRoutes, { initialEntries: [path] })} />
			</QueryClientProvider>
		</ThemeProvider>
	);

describe("publicPath", () => {
	it("follows the path of the API, the root without one or without configuration", () => {
		expect(publicPath("https://machine.test/llm-monitor-usage")).toBe("/llm-monitor-usage");
		expect(publicPath("https://machine.test")).toBe("/");
		expect(publicPath("")).toBe("/");
	});
});

describe("router and layout", () => {
	it("loads the requested page lazily inside the layout", async () => {
		renderApp("/settings");

		expect(await screen.findByRole("heading", { level: 1, name: "Settings" })).toBeTruthy();
		const navigation = screen.getByRole("navigation", { name: "Main navigation" });
		expect(within(navigation).getByRole("link", { name: "Settings" }).getAttribute("aria-current")).toBe("page");
		expect(within(navigation).getByRole("link", { name: "History" }).getAttribute("aria-current")).toBeNull();
	});

	it("navigates between the pages from the sidebar", async () => {
		renderApp("/");
		expect(await screen.findByRole("heading", { level: 1, name: "Dashboard" })).toBeTruthy();

		fireEvent.click(screen.getByRole("link", { name: "History" }));

		expect(await screen.findByRole("heading", { level: 1, name: "History" })).toBeTruthy();
	});

	it("opens the sessions from the sidebar", async () => {
		renderApp("/");
		fireEvent.click(await screen.findByRole("link", { name: "Sessions" }));

		expect(await screen.findByRole("heading", { level: 1, name: "Sessions" })).toBeTruthy();
	});

	it("offers a skip link to the content", async () => {
		renderApp("/usage");
		await screen.findByRole("heading", { level: 1, name: "Usage" });

		expect(screen.getByRole("link", { name: "Skip to content" }).getAttribute("href")).toBe("#main");
	});
});
