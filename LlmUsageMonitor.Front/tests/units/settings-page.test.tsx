import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { describe, expect, it } from "vite-plus/test";
import { SettingsPage } from "@pages/SettingsPage";
import { apiUrl, notificationSettings } from "./fixtures";
import { mockApi, renderPage as render, testQueryClient } from "./render";

let lastNotificationBody: unknown = null;
let polling = { claudeIntervalMinutes: 3, codexIntervalMinutes: 3 };

const server = mockApi(
	http.get(`${apiUrl}/api/settings/polling`, () => HttpResponse.json(polling)),
	http.put(`${apiUrl}/api/settings/polling`, async ({ request }) => {
		polling = (await request.json()) as typeof polling;
		return HttpResponse.json(polling);
	}),
	http.put(`${apiUrl}/api/settings/notifications`, async ({ request }) => {
		lastNotificationBody = await request.json();
		return HttpResponse.json(notificationSettings);
	}),
	http.put(`${apiUrl}/api/settings/triggers`, () =>
		HttpResponse.json({ title: "invalid", status: 400, errors: { "codex.model": ["Model unknown to the server."] } }, { status: 400 })
	)
);

const renderPage = (queryClient = testQueryClient()) => render(<SettingsPage />, { queryClient });

async function selectInterval(form: HTMLElement, minutes: number) {
	const input = within(form).getByLabelText("Claude interval (minutes)");
	act(() => input.focus());
	fireEvent.change(input, { target: { value: String(minutes) } });
	const option = await screen.findByRole("option", { name: `${minutes} min` });
	fireEvent.click(option);
}

describe("SettingsPage", () => {
	it("offers only divisors of 60 and does not save custom input", async () => {
		polling = { claudeIntervalMinutes: 3, codexIntervalMinutes: 3 };
		renderPage();
		const form = await screen.findByRole("form", { name: "Usage reading" });
		const input = within(form).getByRole("combobox", { name: "Claude interval (minutes)" });
		fireEvent.focus(input);
		fireEvent.keyDown(input, { key: "ArrowDown" });
		expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
			"1 min",
			"2 min",
			"3 min",
			"4 min",
			"5 min",
			"6 min",
			"10 min",
			"12 min",
			"15 min",
			"20 min",
			"30 min",
			"60 min",
		]);
		fireEvent.change(input, { target: { value: "7" } });
		expect(screen.queryByRole("option")).toBeNull();
		fireEvent.blur(input);
		expect((input as HTMLInputElement).value).toBe("3 min");
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));
		expect(within(await within(form).findByRole("status")).getByText("Saved, applied immediately.")).toBeTruthy();
		expect(polling.claudeIntervalMinutes).toBe(3);
	});

	it("shows the field errors returned by the API", async () => {
		renderPage();
		const form = await screen.findByRole("form", { name: "Trigger" });
		const table = within(form).getByRole("table", { name: "Trigger per provider" });

		expect(
			within(table)
				.getAllByRole("columnheader")
				.map((header) => header.textContent)
		).toEqual(["Provider", "Automatic after reset", "Model", "Effort"]);

		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		expect(await within(form).findByText("Model unknown to the server.")).toBeTruthy();
	});

	it("suggests the documented models and keeps the field free", async () => {
		let body: unknown = null;
		server.use(
			http.put(`${apiUrl}/api/settings/triggers`, async ({ request }) => {
				const saved = (await request.json()) as Record<string, unknown>;
				body = saved;
				return HttpResponse.json(saved);
			})
		);
		renderPage();
		const form = await screen.findByRole("form", { name: "Trigger" });
		const model = within(form).getByLabelText("Claude model");

		fireEvent.change(model, { target: { value: "haiku" } });
		fireEvent.keyDown(model, { key: "ArrowDown" });
		fireEvent.click(await screen.findByRole("option", { name: "claude-haiku-5-5" }));
		const codexModel = within(form).getByLabelText("Codex model");
		fireEvent.change(codexModel, { target: { value: "luna" } });
		fireEvent.keyDown(codexModel, { key: "ArrowDown" });
		fireEvent.click(await screen.findByRole("option", { name: "gpt-6-luna" }));
		expect((codexModel as HTMLInputElement).value).toBe("gpt-6-luna");
		fireEvent.change(codexModel, { target: { value: "custom-codex-model" } });
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => body).toMatchObject({ claude: { model: "claude-haiku-5-5" }, codex: { model: "custom-codex-model" } });
	});

	it("offers ultra to Codex only and saves the chosen effort", async () => {
		let body: unknown = null;
		server.use(
			http.put(`${apiUrl}/api/settings/triggers`, async ({ request }) => {
				body = await request.json();
				return HttpResponse.json(body as Record<string, unknown>);
			})
		);
		renderPage();
		const form = await screen.findByRole("form", { name: "Trigger" });

		fireEvent.mouseDown(within(form).getByRole("combobox", { name: "Claude effort" }));
		const claudeOptions = within(await screen.findByRole("listbox")).getAllByRole("option");
		expect(claudeOptions.map((option) => option.textContent)).toEqual(["none", "low", "medium", "high", "xhigh", "max"]);
		fireEvent.click(claudeOptions[1]);
		fireEvent.mouseDown(within(form).getByRole("combobox", { name: "Codex effort" }));
		fireEvent.click(await screen.findByRole("option", { name: "ultra" }));
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => body).toMatchObject({ claude: { effort: "low" }, codex: { effort: "ultra" } });
	});

	it("never shows the token and keeps it when the field stays empty", async () => {
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });

		expect((within(form).getByLabelText("Access token") as HTMLInputElement).value).toBe("");
		expect(within(form).getByText(/A token is set/)).toBeTruthy();
		expect(within(form).getByText(/ntfy returned HTTP 502/)).toBeTruthy();

		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => lastNotificationBody).toMatchObject({ topic: "llm_usage", token: null, credentialExpiryAlertDays: 7 });
	});

	it("asks for the token again when the ntfy server changes", async () => {
		lastNotificationBody = null;
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });

		fireEvent.change(within(form).getByLabelText("ntfy server"), { target: { value: "https://ntfy.example.org" } });
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		expect(within(form).getByText("The server changed: enter its token again, or remove the token.")).toBeTruthy();
		expect(lastNotificationBody).toBeNull();

		fireEvent.change(within(form).getByLabelText("Access token"), { target: { value: "tk_new_server" } });
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => lastNotificationBody).toMatchObject({ url: "https://ntfy.example.org", token: "tk_new_server" });
	});

	it("shows notification events as a provider matrix and saves each provider independently", async () => {
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });
		const table = within(form).getByRole("table", { name: "Notified events per provider" });

		expect(
			within(table)
				.getAllByRole("columnheader")
				.map((header) => header.textContent)
		).toEqual(["Event", "Claude", "Codex", "Copilot", "Gemini", "Local"]);
		const triggerFailed = within(table).getByRole("row", { name: /Automatic trigger failed/ });
		expect((within(triggerFailed).getByRole("switch", { name: "Automatic trigger failed — Claude" }) as HTMLInputElement).checked).toBe(true);
		expect((within(triggerFailed).getByRole("switch", { name: "Automatic trigger failed — Codex" }) as HTMLInputElement).checked).toBe(false);
		// Every switch is named after its event and its provider.
		expect(
			within(table)
				.getAllByRole("switch")
				.map((input) => input.getAttribute("aria-label"))
		).toContain("Back to normal — Codex");

		fireEvent.click(within(triggerFailed).getByRole("switch", { name: "Automatic trigger failed — Codex" }));
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => lastNotificationBody).toMatchObject({ events: { claude: { triggerFailed: true }, codex: { triggerFailed: true } } });
	});

	it("notifies weekly resets apart from the 5 h ones, on by default for older settings", async () => {
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });
		const table = within(form).getByRole("table", { name: "Notified events per provider" });
		const switchOf = (name: string) => within(table).getByRole("switch", { name }) as HTMLInputElement;

		expect(switchOf("Reset · 5 h window — Codex").checked).toBe(false);
		expect(switchOf("Reset · weekly or monthly — Codex").checked).toBe(true);
		expect(within(table).queryByRole("switch", { name: "Reset · 5 h window — Copilot" })).toBeNull();

		fireEvent.click(switchOf("Reset · weekly or monthly — Claude"));
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect
			.poll(() => lastNotificationBody)
			.toMatchObject({
				events: { claude: { reset: false, longReset: false }, codex: { reset: false, longReset: true }, copilot: { longReset: true }, gemini: { longReset: true } },
			});
	});

	it("notifies the end of the long runs of Claude and of the local models only, on by default for older settings", async () => {
		renderPage();
		const table = await screen.findByRole("table", { name: "Notified events per provider" });
		const switches = within(within(table).getByRole("row", { name: /^Session/ })).getAllByRole("switch") as HTMLInputElement[];

		expect(switches.map((control) => control.getAttribute("aria-label"))).toEqual(["Session · done or waiting — Claude", "Session · done or waiting — Local"]);
		expect(switches.every((control) => control.checked)).toBe(true);
		// A local model has no login, limit nor trigger to tell about.
		expect(within(table).getAllByRole("switch", { name: /— Local$/ })).toHaveLength(1);
	});

	it("does not offer to read, start nor set up a local model", async () => {
		renderPage();

		expect(within(await screen.findByRole("table", { name: "Reading intervals" })).queryByText("Local")).toBeNull();
	});

	it("shows the saved values when coming back to the page", async () => {
		polling = { claudeIntervalMinutes: 3, codexIntervalMinutes: 3 };
		const queryClient = testQueryClient();
		const page = renderPage(queryClient);
		const form = await screen.findByRole("form", { name: "Usage reading" });

		await selectInterval(form, 5);
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));
		expect(within(await within(form).findByRole("status")).getByText("Saved, applied immediately.")).toBeTruthy();

		await waitFor(() => expect((within(form).getByLabelText("Claude interval (minutes)") as HTMLInputElement).value).toBe("5 min"));
		await selectInterval(form, 10);
		expect((within(form).getByLabelText("Claude interval (minutes)") as HTMLInputElement).value).toBe("10 min");
		await waitFor(() => expect(within(form).queryByText("Saved, applied immediately.")).toBeNull());

		page.unmount();
		renderPage(queryClient);
		const again = await screen.findByRole("form", { name: "Usage reading" });
		expect((within(again).getByLabelText("Claude interval (minutes)") as HTMLInputElement).value).toBe("5 min");
	});

	it("follows the server values while the form is untouched", async () => {
		polling = { claudeIntervalMinutes: 3, codexIntervalMinutes: 3 };
		const queryClient = testQueryClient();
		renderPage(queryClient);
		const form = await screen.findByRole("form", { name: "Usage reading" });

		polling = { claudeIntervalMinutes: 12, codexIntervalMinutes: 3 };
		await queryClient.refetchQueries();

		await waitFor(() => expect((within(form).getByLabelText("Claude interval (minutes)") as HTMLInputElement).value).toBe("12 min"));
	});

	it("tells a server failure apart from a field error", async () => {
		server.use(http.put(`${apiUrl}/api/settings/polling`, () => HttpResponse.json({ title: "boom", status: 500 }, { status: 500 })));
		renderPage();
		const form = await screen.findByRole("form", { name: "Usage reading" });

		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		expect(await within(form).findByText("Server error (500): see the service logs.")).toBeTruthy();
	});

	it("removes the stored token on demand", async () => {
		lastNotificationBody = null;
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });

		fireEvent.click(within(form).getByRole("switch", { name: "Remove the token" }));
		expect((within(form).getByLabelText("Access token") as HTMLInputElement).disabled).toBe(true);
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));

		await expect.poll(() => lastNotificationBody).toMatchObject({ token: "" });
	});

	it("sends a test notification and tells how it went", async () => {
		let status = 204;
		server.use(http.post(`${apiUrl}/api/settings/notifications/test`, () => new HttpResponse(null, { status })));
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });

		fireEvent.click(within(form).getByRole("button", { name: "Send a test" }));
		expect(await within(form).findByText("Test notification sent.")).toBeTruthy();

		status = 502;
		fireEvent.click(within(form).getByRole("button", { name: "Send a test" }));
		expect(await within(form).findByText("The test send failed.")).toBeTruthy();
	});

	it("cannot send a test without a topic", async () => {
		server.use(http.get(`${apiUrl}/api/settings/notifications`, () => HttpResponse.json({ ...notificationSettings, topic: null })));
		renderPage();
		const form = await screen.findByRole("form", { name: "Notifications ntfy" });

		expect((within(form).getByRole("button", { name: "Send a test" }) as HTMLButtonElement).disabled).toBe(true);
	});

	it("shows an error with a retry when the settings cannot be loaded", async () => {
		server.use(http.get(`${apiUrl}/api/settings/triggers`, () => HttpResponse.json({ title: "boom" }, { status: 500 })));
		renderPage();

		expect(await screen.findByText("Could not load the settings.")).toBeTruthy();
		expect(screen.getByRole("heading", { level: 1, name: "Settings" })).toBeTruthy();
		expect(screen.getByRole("button", { name: "Retry" })).toBeTruthy();
	});

	it("keeps an edit made while the save is running", async () => {
		polling = { claudeIntervalMinutes: 3, codexIntervalMinutes: 3 };
		let release = () => {};
		server.use(
			http.put(`${apiUrl}/api/settings/polling`, async ({ request }) => {
				const body = (await request.json()) as typeof polling;
				await new Promise<void>((resolve) => (release = resolve));
				polling = body;
				return HttpResponse.json(body);
			})
		);
		renderPage();
		const form = await screen.findByRole("form", { name: "Usage reading" });
		const claude = () => within(form).getByLabelText("Claude interval (minutes)") as HTMLInputElement;

		await selectInterval(form, 5);
		fireEvent.click(within(form).getByRole("button", { name: "Save" }));
		await waitFor(() => expect(within(form).getByRole("button", { name: "Save" }).hasAttribute("disabled")).toBe(true));
		await selectInterval(form, 10);
		release();

		await waitFor(() => expect(polling.claudeIntervalMinutes).toBe(5));
		await waitFor(() => expect(within(form).getByRole("button", { name: "Save" }).hasAttribute("disabled")).toBe(false));
		expect(claude().value).toBe("10 min");
	});

	describe("new sessions", () => {
		const setup = { guide: "# Rules", claude: { model: null, effort: null }, codex: null, copilot: { model: "auto", effort: null }, gemini: null };
		const workstation = { machineId: "pc", machineName: "Laptop", current: setup, updatedAt: "2026-10-01T09:00:00Z", proposed: null as typeof setup | null };

		it("proposes the prompt, the AI, its model and its thinking, then waits for the workstation", async () => {
			let stored = workstation;
			server.use(
				http.get(`${apiUrl}/api/session-setups`, () => HttpResponse.json([stored])),
				http.put(`${apiUrl}/api/session-setups/pc`, async ({ request }) => {
					stored = { ...workstation, proposed: (await request.json()) as typeof setup };
					return HttpResponse.json(stored);
				})
			);
			renderPage();
			const form = await screen.findByRole("form", { name: "New sessions · Laptop" });
			expect(within(form).queryByRole("alert")).toBeNull();

			fireEvent.change(within(form).getByLabelText("Prompt"), { target: { value: "# New rules" } });
			fireEvent.change(within(form).getByLabelText("Model"), { target: { value: "claude-opus-5-6" } });
			fireEvent.mouseDown(within(form).getByRole("combobox", { name: "Thinking" }));
			fireEvent.click(await screen.findByRole("option", { name: "high" }));
			fireEvent.mouseDown(within(form).getByRole("combobox", { name: "AI" }));
			expect(screen.getByRole("option", { name: "Codex (not installed)" }).getAttribute("aria-disabled")).toBe("true");
			fireEvent.click(screen.getByRole("option", { name: "Copilot" }));
			fireEvent.mouseDown(within(form).getByRole("combobox", { name: "Thinking" }));
			fireEvent.click(await screen.findByRole("option", { name: "max" }));
			fireEvent.click(within(form).getByRole("button", { name: "Save" }));

			await within(form).findByText(/Waiting for your agreement on Laptop/);
			expect(stored.proposed).toEqual({ ...setup, guide: "# New rules", claude: { model: "claude-opus-5-6", effort: "high" }, copilot: { model: "auto", effort: "max" } });
			expect(within(form).getByText("Sent to the workstation.")).toBeTruthy();
		});

		it("shows the refused field, on the AI it is about", async () => {
			server.use(
				http.get(`${apiUrl}/api/session-setups`, () => HttpResponse.json([workstation])),
				http.put(`${apiUrl}/api/session-setups/pc`, () =>
					HttpResponse.json({ title: "invalid", status: 400, errors: { "copilot.model": ["Not a model name."] } }, { status: 400 })
				)
			);
			renderPage();
			const form = await screen.findByRole("form", { name: "New sessions · Laptop" });
			fireEvent.change(within(form).getByLabelText("Prompt"), { target: { value: "# New rules" } });
			fireEvent.click(within(form).getByRole("button", { name: "Save" }));

			expect(await within(form).findByText("Not a model name.")).toBeTruthy();
			expect(within(form).getByRole("combobox", { name: "AI" }).textContent).toBe("Copilot");
			expect((within(form).getByLabelText("Prompt") as HTMLTextAreaElement).value).toBe("# New rules");
		});
	});
});
