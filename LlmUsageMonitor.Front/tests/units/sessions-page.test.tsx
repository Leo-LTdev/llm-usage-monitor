import { screen, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { describe, expect, it } from "vite-plus/test";
import type { AiSession, AiSessionReport } from "@/core/apis/generated/types.gen";
import { SessionsPage } from "@pages/SessionsPage";
import { apiUrl, hour, iso } from "./fixtures";
import { mockApi, renderPage } from "./render";

const minute = 60_000;
const session = (fields: Partial<AiSession>): AiSession => ({
	machineId: "pc-1",
	provider: "claude",
	id: fields.name ?? "s",
	name: null,
	status: "idle",
	waitingFor: null,
	statusSince: iso(-12 * minute),
	openedAt: iso(-3 * hour),
	lastActivityAt: iso(-12 * minute),
	seenAt: iso(-minute),
	tokens: { input: 1_000, cacheRead: 2_000_000, cacheWrite: 0, output: 5_000 },
	costUsd: 12.5,
	...fields,
});

const report: AiSessionReport = {
	machines: [{ id: "pc-1", name: "Laptop", lastUploadAt: iso(0) }],
	sessions: [
		session({ name: "Working one", status: "busy" }),
		session({ name: "Blocked one", status: "waiting", waitingFor: "permission prompt" }),
		session({ name: "Asking one", status: "waiting", waitingFor: "input needed", tokens: { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 }, costUsd: null }),
		session({ name: "Idle one" }),
		session({ name: "Asleep one", status: "busy", seenAt: iso(-2 * hour) }),
		session({ id: "closed", status: "closed", statusSince: iso(-5 * hour), openedAt: null, costUsd: null }),
	],
};

const server = mockApi(http.get(`${apiUrl}/api/sessions`, () => HttpResponse.json(report)));
const row = (name: string) => within(screen.getByRole("listitem", { name }));

describe("SessionsPage", () => {
	it("tells what each open session does, for how long, and what it used", async () => {
		renderPage(<SessionsPage />);

		const open = await screen.findByRole("region", { name: "Open" });
		expect(within(open).getAllByRole("listitem")).toHaveLength(5);
		expect(row("Working one").getByText("Working")).toBeTruthy();
		expect(row("Working one").getByText("for 12 min")).toBeTruthy();
		expect(row("Working one").getByText("3 h 00 min ago")).toBeTruthy();
		expect(row("Working one").getByText(/12\.50/)).toBeTruthy();
		expect(row("Working one").getByText("Laptop")).toBeTruthy();
		expect(row("Idle one").getByText("Idle")).toBeTruthy();
	});

	it("tells an approval from a question", async () => {
		renderPage(<SessionsPage />);
		await screen.findByRole("region", { name: "Open" });

		expect(row("Blocked one").getByText("Needs your approval")).toBeTruthy();
		expect(row("Asking one").getByText("Waiting for you")).toBeTruthy();
		expect(row("Asking one").queryByText("Unpriced")).toBeNull();
	});

	it("does not pretend that a session works when its workstation is silent", async () => {
		renderPage(<SessionsPage />);
		await screen.findByRole("region", { name: "Open" });

		expect(row("Asleep one").queryByText("Working")).toBeNull();
		expect(row("Asleep one").getByText("workstation silent for 2 h 00 min")).toBeTruthy();
	});

	it("lists the closed sessions apart, even without title, opening nor price", async () => {
		renderPage(<SessionsPage />);

		const closed = await screen.findByRole("region", { name: "Closed" });
		expect(within(closed).getByRole("listitem", { name: "Untitled session" })).toBeTruthy();
		expect(within(closed).getByText("5 h 00 min ago")).toBeTruthy();
		expect(within(closed).getByText("Unpriced")).toBeTruthy();
	});

	it("shows a local model by its name, with its price", async () => {
		const local = session({ provider: "local", name: "gemma4:12b", status: "busy", costUsd: 0.0034 });
		server.use(http.get(`${apiUrl}/api/sessions`, () => HttpResponse.json({ ...report, sessions: [local] })));
		renderPage(<SessionsPage />);
		await screen.findByRole("listitem", { name: "gemma4:12b" });

		expect(row("gemma4:12b").getByTitle("Local")).toBeTruthy();
		expect(row("gemma4:12b").getByText("Working")).toBeTruthy();
		expect(row("gemma4:12b").getByText("$0.0034")).toBeTruthy();
	});

	it("says so without any session, and when they cannot be loaded", async () => {
		server.use(http.get(`${apiUrl}/api/sessions`, () => HttpResponse.json({ sessions: [], machines: [] })));
		const page = renderPage(<SessionsPage />);
		expect(await screen.findByText("No open session.")).toBeTruthy();
		page.unmount();

		server.use(http.get(`${apiUrl}/api/sessions`, () => HttpResponse.json({}, { status: 500 })));
		renderPage(<SessionsPage />);
		expect(await screen.findByText("Could not load the sessions.")).toBeTruthy();
	});
});
