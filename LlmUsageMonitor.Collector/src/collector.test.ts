import fs from "node:fs";
import http from "node:http";
import type { AddressInfo } from "node:net";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, describe, expect, it } from "vite-plus/test";
import { LlmUsageCollector } from "./collector";
import type { JournalLine } from "./ollama";
import type { OpenSession } from "./sessions";

type Upload = {
	machineId: string;
	machineName: string;
	providers: string[];
	sessions: { id: string; name?: string; status: string; lastActivityAt?: string; models: { model: string; tokens: Record<string, number> }[] }[];
	buckets: { provider: string; model: string; hour: string; tokens: Record<string, number>; cost?: Record<string, number> }[];
};

let root: string;
let server: http.Server;
let baseUrl: string;
let uploads: { url?: string; authorization?: string; body: Upload }[];
let openSessions: OpenSession[] | undefined;
let journal: JournalLine[] | undefined;
let loadedModels: string[] | undefined;
let onUpload: ((url?: string) => void) | undefined;
let responseStatus: number;
let responseBody: string;

const now = Date.parse("2026-10-01T12:03:00.000Z");

const claudeLine = (id: string, timestamp: string) =>
	JSON.stringify({ type: "assistant", requestId: `req_${id}`, timestamp, message: { id, model: "claude-opus-5", usage: { input_tokens: 10, output_tokens: 5 } } });

/** A call of 1000 input tokens at $3 per million and 100 output tokens at $15: $0.0045. */
const copilotLine = (id: string, timestamp: string) =>
	JSON.stringify({
		type: "session.usage_record",
		timestamp,
		data: {
			usage: {
				model: "gemini-4-neon",
				inputTokens: 1000,
				outputTokens: 100,
				accounting: { usageId: id },
				copilotUsage: {
					tokenDetails: [
						{ tokenType: "input", tokenCount: 1000, batchSize: 1_000_000, costPerBatch: 3e11 },
						{ tokenType: "output", tokenCount: 100, batchSize: 1_000_000, costPerBatch: 15e11 },
					],
					totalNanoAiu: 45e7,
				},
			},
		},
	});

beforeEach(async () => {
	root = await fs.promises.mkdtemp(path.join(os.tmpdir(), "llm-usage-collector-"));
	await fs.promises.mkdir(path.join(root, "claude", "project-a"), { recursive: true });
	uploads = [];
	openSessions = undefined;
	journal = undefined;
	loadedModels = [];
	onUpload = undefined;
	responseStatus = 204;
	responseBody = "nope";
	server = http.createServer((request, response) => {
		let body = "";
		request.on("data", (chunk: Buffer) => (body += chunk.toString()));
		request.on("end", () => {
			uploads.push({ url: request.url, authorization: request.headers.authorization, body: JSON.parse(body) as Upload });
			onUpload?.(request.url);
			response.writeHead(responseStatus).end(responseStatus === 204 ? undefined : responseBody);
		});
	});
	await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
	baseUrl = `http://127.0.0.1:${(server.address() as AddressInfo).port}/`;
});

afterEach(async () => {
	await new Promise((resolve) => server.close(resolve));
	await fs.promises.rm(root, { recursive: true, force: true });
});

/** A position that the journal does not know is ignored, as by journalctl. */
async function* readJournal(cursor?: string) {
	yield* journal!.slice(journal!.findIndex((line) => line.cursor === cursor) + 1);
}

const collector = (holder = "cli") =>
	new LlmUsageCollector({
		holder,
		dataDir: path.join(root, "data"),
		sources: [
			{ kind: "claude", root: path.join(root, "claude") },
			{ kind: "copilot", root: path.join(root, "copilot") },
		],
		listSessions: async () => openSessions,
		findOllama: () => journal && { readJournal, listLoaded: async () => loadedModels },
		getSettings: () => ({ apiBaseUrl: baseUrl, machineName: "workstation" }),
		now: () => now,
	});

const writeLog = (lines: string[]) => fs.promises.appendFile(path.join(root, "claude", "project-a", "session.jsonl"), lines.map((line) => `${line}\n`).join(""));

describe("collector", () => {
	it("uploads the hours and keeps the one started less than 5 minutes ago for later", async () => {
		await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z"), claudeLine("m2", "2026-10-01T12:01:00.000Z")]);

		expect(await collector().sync()).toEqual({ outcome: "uploaded" });

		expect(uploads).toHaveLength(1);
		expect(uploads[0].authorization).toBeUndefined();
		expect(uploads[0].body.machineName).toBe("workstation");
		expect(uploads[0].body.buckets).toEqual([
			{ provider: "claude", model: "claude-opus-5", hour: "2026-10-01T10:00:00.000Z", tokens: { input: 10, cacheRead: 0, cacheWrite: 0, output: 5 } },
		]);
		expect(await collector().getStatus()).toMatchObject({ lastRunBy: "cli", lastError: null, trackedFiles: 1, pendingHours: 1, running: false });
	});

	it("shares the machine id and the state between the collectors of the workstation", async () => {
		await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
		await collector("cli").sync();
		await writeLog([claudeLine("m3", "2026-10-01T10:40:00.000Z")]);

		await collector("elytools").sync();

		expect(uploads[1].body.machineId).toBe(uploads[0].body.machineId);
		// Absolute total of the hour, read from where the CLI stopped.
		expect(uploads[1].body.buckets[0].tokens).toEqual({ input: 20, cacheRead: 0, cacheWrite: 0, output: 10 });
	});

	it("sends the setup of the sessions and returns the proposal, without applying it", async () => {
		const setup = { guide: "# Rules", claude: { model: null, effort: null }, codex: null, copilot: null, gemini: null };
		const proposed = { ...setup, guide: "# New rules" };
		responseStatus = 200;
		responseBody = JSON.stringify({ proposed });

		expect(await collector().exchangeSetup(setup, setup)).toEqual(proposed);
		expect(uploads).toMatchObject([{ url: "/api/session-setups", body: { machineName: "workstation", setup, answered: setup } }]);
	});

	describe("Claude Code sessions", () => {
		const running: OpenSession = { id: "session", status: "busy", openedAt: "2026-10-01T09:00:00.000Z" };
		const sync = async () => {
			uploads = [];
			await collector().sync();
			return uploads.filter((upload) => upload.url === "/api/sessions").map((upload) => upload.body.sessions);
		};
		const tokens = (responses: number) => [{ model: "claude-opus-5", tokens: { input: 10 * responses, cacheRead: 0, cacheWrite: 0, output: 5 * responses } }];

		it("sends the open session at each run with its tokens, sub-agents included", async () => {
			await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
			const agents = path.join(root, "claude", "project-a", "session", "subagents");
			await fs.promises.mkdir(agents, { recursive: true });
			await fs.promises.writeFile(path.join(agents, "agent-1.jsonl"), `${claudeLine("m2", "2026-10-01T10:20:00.000Z")}\n`);
			openSessions = [running];

			const expected = { provider: "claude", ...running, lastActivityAt: "2026-10-01T10:20:00.000Z", models: tokens(2) };
			expect(await sync()).toEqual([[expected]]);
			expect(await sync()).toEqual([[expected]]);
		});

		it("sends a closed session once, then an empty list", async () => {
			await writeLog([JSON.stringify({ type: "custom-title", customTitle: "Home server" }), claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
			openSessions = [];

			expect(await sync()).toEqual([
				[{ provider: "claude", id: "session", name: "Home server", status: "closed", lastActivityAt: "2026-10-01T10:10:00.000Z", models: tokens(1) }],
			]);
			expect(await sync()).toEqual([[]]);
		});

		it("sends again the session that changed during the upload", async () => {
			openSessions = [{ ...running, status: "idle" }];
			onUpload = (url) => {
				if (url === "/api/sessions") openSessions = [running];
			};

			expect((await sync()).map(([session]) => session.status)).toEqual(["idle", "busy"]);
		});

		it("stops sending a state that never settles", async () => {
			openSessions = [running];
			onUpload = () => (openSessions = [{ ...running, status: openSessions?.[0].status === "busy" ? "idle" : "busy" }]);

			expect(await sync()).toHaveLength(5);
		});

		it("says nothing when Claude Code cannot list its sessions, and sends the changes later", async () => {
			await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);

			expect(await sync()).toEqual([]);
			openSessions = [];
			expect((await sync())[0]).toHaveLength(1);
		});

		it("reads again the logs followed by a collector before 0.8, without counting their hours twice", async () => {
			await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
			await collector().sync();
			const stateFile = path.join(root, "data", "state.json");
			const state = JSON.parse(await fs.promises.readFile(stateFile, "utf-8"));
			for (const file of Object.values<{ claude?: object }>(state.files)) delete file.claude;
			delete state.dirtySessions;
			await fs.promises.writeFile(stateFile, JSON.stringify(state));
			openSessions = [];

			expect((await sync())[0][0].models).toEqual(tokens(1));
			expect(uploads[0].body.buckets).toEqual([]);
		});

		it("keeps a refused session for the next run", async () => {
			await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
			openSessions = [];
			await collector().sync();
			await writeLog([claudeLine("m2", "2026-10-01T10:20:00.000Z")]);
			responseStatus = 500;
			expect((await collector().sync()).outcome).toBe("failed");
			responseStatus = 204;

			expect((await sync())[0][0].models).toEqual(tokens(2));
		});
	});

	describe("local models", () => {
		const openedAt = "2026-10-01T10:00:00.000Z";
		const log = (time: string, ...messages: string[]) => messages.forEach((message) => journal!.push({ cursor: `s=${journal!.length}`, time: Date.parse(time), message }));
		const load = (time: string, model: string) => log(time, `level=INFO msg="template selection" model=registry.ollama.ai/library/${model} selected=renderer_parser`);
		const ask = (time: string, task: number) => log(time, `slot launch_slot_: id  0 | task ${task} | processing task, is_child = 0`);
		const answer = (time: string, task: number) =>
			log(
				time,
				`slot print_timing: id  0 | task ${task} | prompt eval time =     627.81 ms /    10 tokens (    2.93 ms per token,   340.87 tokens per second)`,
				`slot print_timing: id  0 | task ${task} |        eval time =    2918.66 ms /     5 tokens (    7.82 ms per token,   127.80 tokens per second)`,
				`slot      release: id  0 | task ${task} | stop processing: n_tokens = 14, truncated = 0`
			);
		const sync = async () => {
			uploads = [];
			await collector().sync();
			return uploads.filter((upload) => upload.url === "/api/sessions").map((upload) => upload.body);
		};
		const session = (fields: object, requests = 1) => ({
			provider: "local",
			id: `ollama:${openedAt}`,
			name: "gemma4:12b",
			openedAt,
			models: [{ model: "gemma4:12b", tokens: { input: 10 * requests, cacheRead: 0, cacheWrite: 0, output: 5 * requests } }],
			...fields,
		});

		beforeEach(() => {
			journal = [];
			load(openedAt, "gemma4:12b");
			ask("2026-10-01T10:10:00.000Z", 0);
			answer("2026-10-01T10:10:00.000Z", 0);
			loadedModels = ["gemma4:12b"];
		});

		it("sends the hours and the model in memory, working then idle", async () => {
			ask("2026-10-01T10:20:00.000Z", 9);
			expect(await sync()).toMatchObject([{ providers: ["local"], sessions: [session({ status: "busy", lastActivityAt: "2026-10-01T10:10:00.000Z" })] }]);
			expect(uploads[0].body.buckets).toEqual([
				{ provider: "local", model: "gemma4:12b", hour: "2026-10-01T10:00:00.000Z", tokens: { input: 10, cacheRead: 0, cacheWrite: 0, output: 5 } },
			]);

			answer("2026-10-01T10:21:00.000Z", 9);
			expect((await sync())[0].sessions).toEqual([session({ status: "idle", lastActivityAt: "2026-10-01T10:21:00.000Z" }, 2)]);
			expect(uploads[0].body.buckets[0].tokens).toEqual({ input: 20, cacheRead: 0, cacheWrite: 0, output: 10 });
		});

		it("closes once the model that left the memory", async () => {
			await sync();
			loadedModels = [];

			expect((await sync())[0].sessions).toEqual([session({ status: "closed", lastActivityAt: "2026-10-01T10:10:00.000Z" })]);
			expect(await sync()).toEqual([]);
		});

		it("closes the model of an Ollama that is no longer there", async () => {
			await sync();
			journal = undefined;

			expect((await sync())[0].sessions).toMatchObject([{ name: "gemma4:12b", status: "closed" }]);
			expect(await sync()).toEqual([]);
		});

		it("keeps the session open while Ollama does not answer", async () => {
			loadedModels = undefined;

			expect((await sync())[0].sessions).toMatchObject([{ status: "idle" }]);
		});

		it("closes the previous model when another one is loaded, and sends a refused closing again", async () => {
			await sync();
			load("2026-10-01T10:30:00.000Z", "gpt-oss:20b");
			loadedModels = ["gpt-oss:20b"];
			responseStatus = 500;
			await sync();
			responseStatus = 204;

			expect((await sync())[0].sessions).toMatchObject([
				{ name: "gemma4:12b", status: "closed" },
				{ name: "gpt-oss:20b", status: "idle" },
			]);
		});

		it("follows the sessions of Claude Code and the local models apart", async () => {
			openSessions = [{ id: "session", status: "busy", openedAt }];

			expect(await sync()).toMatchObject([
				{ providers: ["claude"], sessions: [{ provider: "claude", status: "busy" }] },
				{ providers: ["local"], sessions: [{ provider: "local", status: "idle" }] },
			]);
		});

		it("reads the whole journal again after a failure, without counting twice", async () => {
			await sync();
			const complete = journal!;
			journal = new Proxy(complete, {
				get: () => {
					throw new Error("journalctl failed (1)");
				},
			});
			expect(await sync()).toEqual([]);
			expect((await collector().getStatus()).lastError).toBeNull();
			journal = complete;

			expect((await sync())[0].sessions).toEqual([session({ status: "idle", lastActivityAt: "2026-10-01T10:10:00.000Z" })]);
			expect(uploads[0].body.buckets).toEqual([]);
		});

		it("says nothing on a workstation without Ollama", async () => {
			journal = undefined;

			expect(await sync()).toEqual([]);
			expect(JSON.parse(await fs.promises.readFile(path.join(root, "data", "state.json"), "utf-8"))).not.toHaveProperty("ollama");
		});
	});

	describe("Copilot costs", () => {
		const session = () => path.join(root, "copilot", "session-1", "events.jsonl");
		const stateFile = () => path.join(root, "data", "state.json");
		const readState = async () => JSON.parse(await fs.promises.readFile(stateFile(), "utf-8"));
		const appendCall = async (id: string) => {
			await fs.promises.mkdir(path.dirname(session()), { recursive: true });
			await fs.promises.appendFile(session(), `${copilotLine(id, "2026-10-01T10:10:00.000Z")}\n`);
		};

		/** What a collector before 0.6 leaves after reading the calls: their counts, without their bills. */
		const readAsOldCollector = async (ids: string[]) => {
			const state = await readState();
			const key = "copilot|gemini-4-neon|2026-10-01T10:00:00.000Z";
			for (const id of ids) state.usage.seen[`copilot:${id}`] = [Date.parse("2026-10-01T10:00:00.000Z"), "copilot", "gemini-4-neon", 1000, 0, 0, 100];
			const calls = Object.keys(state.usage.seen).length;
			state.usage.buckets[key] = { input: 1000 * calls, cacheRead: 0, cacheWrite: 0, output: 100 * calls };
			state.files[session()] = { ...state.files[session()], offset: (await fs.promises.stat(session())).size };
			await fs.promises.writeFile(stateFile(), JSON.stringify(state));
		};

		it("uploads what GitHub billed, only with the hours that have a bill", async () => {
			await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
			await appendCall("call_1");

			await collector().sync();

			const [claude, copilot] = uploads[0].body.buckets;
			expect(claude).not.toHaveProperty("cost");
			expect(copilot).toMatchObject({ provider: "copilot", model: "gemini-4-neon", tokens: { input: 1000, output: 100 } });
			expect(copilot.cost).toEqual({ input: 0.003, cacheRead: 0, cacheWrite: 0, output: 0.0015, cacheSavings: 0 });
		});

		it("reads the logs of an older collector again once, and sends their hours with the bill", async () => {
			await collector().sync();
			await appendCall("call_1");
			await readAsOldCollector(["call_1"]);
			uploads = [];

			await collector().sync();
			await collector().sync();

			expect(uploads[0].body.buckets).toHaveLength(1);
			expect(uploads[0].body.buckets[0].tokens).toEqual({ input: 1000, cacheRead: 0, cacheWrite: 0, output: 100 });
			expect(uploads[0].body.buckets[0].cost).toMatchObject({ input: 0.003, output: 0.0015 });
			expect(uploads[1].body.buckets).toEqual([]);
		});

		it("counts once an hour left pending by an older collector for longer than the retention", async () => {
			const old = (id: string) => copilotLine(id, "2026-07-01T10:10:00.000Z");
			await fs.promises.mkdir(path.dirname(session()), { recursive: true });
			await fs.promises.writeFile(session(), `${old("call_1")}\n`);
			const tokens = { input: 1000, cacheRead: 0, cacheWrite: 0, output: 100 };
			const [read, deleted] = ["copilot|gemini-4-neon|2026-07-01T10:00:00.000Z", "copilot|gemini-4-neon|2026-07-02T10:00:00.000Z"];
			await fs.promises.mkdir(path.dirname(stateFile()), { recursive: true });
			await fs.promises.writeFile(
				stateFile(),
				JSON.stringify({
					version: 1,
					files: { [session()]: { offset: (await fs.promises.stat(session())).size } },
					// The responses are pruned, the hours wait for their upload; the log of the second one is gone.
					usage: { buckets: { [read]: tokens, [deleted]: tokens }, dirty: { [read]: true, [deleted]: true }, seen: {} },
				})
			);

			await collector().sync();

			const [first, second] = uploads[0].body.buckets;
			expect(first).toMatchObject({ tokens, cost: { input: 0.003, output: 0.0015 } });
			expect(second.tokens).toEqual(tokens);
			expect(second).not.toHaveProperty("cost");
		});

		it("completes the bill of an hour that an older collector sharing the state went on reading", async () => {
			await appendCall("call_1");
			await collector().sync();
			await appendCall("call_2");
			await readAsOldCollector(["call_2"]);
			uploads = [];

			await collector().sync();

			expect(uploads[0].body.buckets[0].tokens).toMatchObject({ input: 2000, output: 200 });
			expect(uploads[0].body.buckets[0].cost).toMatchObject({ input: 0.006, output: 0.003 });
		});
	});

	it("skips the run while another collector holds the lock", async () => {
		const dataDir = path.join(root, "data");
		await fs.promises.mkdir(dataDir, { recursive: true });
		await fs.promises.writeFile(path.join(dataDir, "sync.lock"), JSON.stringify({ pid: process.pid, holder: "elytools", startedAt: new Date().toISOString() }));

		expect(await collector().sync()).toEqual({ outcome: "locked" });
		expect(uploads).toHaveLength(0);
	});

	it("keeps the hours pending and records the error when the monitor refuses the upload", async () => {
		await writeLog([claudeLine("m1", "2026-10-01T10:10:00.000Z")]);
		responseStatus = 403;

		const result = await collector().sync();

		expect(result.outcome).toBe("failed");
		expect(result.error).toContain("Upload refused (403)");
		const status = await collector().getStatus();
		expect(status.lastError).toContain("403");
		expect(status.pendingHours).toBe(1);
		expect(fs.existsSync(path.join(root, "data", "sync.lock"))).toBe(false);
	});
});
