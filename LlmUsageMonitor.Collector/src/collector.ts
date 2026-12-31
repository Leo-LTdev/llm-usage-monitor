import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { setImmediate } from "node:timers/promises";
import { readJson, readOrCreateMachineId, writeJsonAtomic } from "./files";
import { acquireLock } from "./lock";
import {
	addCounts,
	billedCost,
	type ClaudeFileState,
	closeLocalSession,
	type CodexFileState,
	emptyClaudeFileState,
	emptyCodexFileState,
	emptyOllamaState,
	emptyState,
	type LocalSession,
	type OllamaState,
	parseBucketKey,
	prune,
	readClaudeLine,
	readCodexLine,
	readCopilotLine,
	readOllamaLine,
	splitLines,
	takeForgottenCopilotHours,
	type UsageState,
} from "./parser";
import { findOllama, type Ollama } from "./ollama";
import { defaultDataDir, defaultLogSources } from "./paths";
import { listOpenClaudeSessions, type OpenSession } from "./sessions";
import type { SessionSetup } from "./setup";
import type { CollectorLogger, CollectorSettings, CollectorStatus, LlmTokenCounts, LogSource, PersistedStatus, SyncResult } from "./types";
import { secureFetch } from "./secure-fetch";

const CHUNK_SIZE = 8 * 1024 * 1024;
/** The monitor accepts at most 2000 buckets per upload. */
const MAX_BUCKETS = 2000;
/** The monitor accepts at most 500 sessions per upload, with names of 200 characters. */
const MAX_SESSIONS = 500;
const MAX_SESSION_NAME = 200;
/** A state that never settles waits for the next run. */
const MAX_SESSION_UPLOADS = 5;

/** Longer than the 30 days Claude Code keeps its sessions, so a copied session is still recognised. */
const RETENTION_DAYS = 60;
/** The current hour waits a few minutes, so a workstation clock slightly ahead never sends an hour the monitor sees as future. */
const CLOCK_MARGIN_MS = 5 * 60_000;

type FileState = {
	offset: number;
	/** Absent when a collector before 0.8 read the file: it is read again, the response ids keep the hours right. */
	claude?: ClaudeFileState;
	codex?: CodexFileState;
	/**
	 * Copilot files: how far their billing was read. A collector before 0.6 sharing this state moves <offset> only, and
	 * its lines are read again here; the response ids keep the counts right.
	 */
	billedOffset?: number;
};

type PersistedState = {
	version: 1;
	files: Record<string, FileState>;
	usage: UsageState;
	/** Claude Code sessions changed since the last successful upload. */
	dirtySessions?: Record<string, true>;
	/** Absent on a workstation without local models. */
	ollama?: OllamaState;
};

const emptyStatus = (): PersistedStatus => ({ lastRunAt: null, lastSuccessAt: null, lastError: null, lastRunBy: null, trackedFiles: 0, pendingHours: 0 });

const silentLogger: CollectorLogger = { debug() {}, info() {}, warn() {}, error() {} };

/** `<root>/<project>/<session>.jsonl`, or `<root>/<project>/<session>/subagents/<agent>.jsonl`. */
const sessionId = (root: string, file: string) =>
	path
		.relative(root, file)
		.split(path.sep)[1]
		?.replace(/\.jsonl$/, "") ?? "";

export type LlmUsageCollectorOptions = {
	/** Who runs this collector (`elytools`, `cli`): written in the lock and the status. */
	holder: string;
	getSettings: () => CollectorSettings | Promise<CollectorSettings>;
	/** @default defaultDataDir() */
	dataDir?: string;
	/** @default defaultLogSources() */
	sources?: LogSource[];
	/** @default listOpenClaudeSessions */
	listSessions?: () => Promise<OpenSession[] | undefined>;
	/** @default findOllama */
	findOllama?: () => Ollama | undefined;
	logger?: CollectorLogger;
	now?: () => number;
};

/**
 * Follows the Claude Code, Codex and Copilot session logs and the local models of this workstation, and uploads their hourly token
 * usage to LLM Usage Monitor, with the state of the Claude Code sessions and of the local models. The state lives in the data
 * folder, shared by every collector of the workstation and protected by a lock: each run reads it again, so Elytools and the CLI
 * can take turns.
 */
export class LlmUsageCollector {
	readonly dataDir: string;
	private readonly logger: CollectorLogger;
	private readonly now: () => number;
	private current?: Promise<SyncResult>;
	private readonly listeners = new Set<(status: CollectorStatus) => void>();

	constructor(private readonly options: LlmUsageCollectorOptions) {
		this.dataDir = options.dataDir ?? defaultDataDir();
		this.logger = options.logger ?? silentLogger;
		this.now = options.now ?? Date.now;
	}

	private get stateFile() {
		return path.join(this.dataDir, "state.json");
	}

	private get statusFile() {
		return path.join(this.dataDir, "status.json");
	}

	onStatusChange(listener: (status: CollectorStatus) => void): () => void {
		this.listeners.add(listener);
		return () => this.listeners.delete(listener);
	}

	/** Reads the new log lines and uploads the changed hours; a call during a run of this process waits for that run. */
	async sync(): Promise<SyncResult> {
		this.current ??= this.run().finally(() => {
			this.current = undefined;
			void this.notify();
		});
		return await this.current;
	}

	async getStatus(): Promise<CollectorStatus> {
		return {
			...emptyStatus(),
			...(await readJson<PersistedStatus>(this.statusFile).catch(() => undefined)),
			running: this.current !== undefined,
			machineId: await this.getMachineId(),
		};
	}

	getMachineId(): Promise<string> {
		return readOrCreateMachineId(this.dataDir);
	}

	/**
	 * Sends what the new AI sessions of the workstation start with and returns the change waiting for the user, never applied
	 * here. <answered>: the proposal the user has just accepted or declined.
	 */
	async exchangeSetup(setup: SessionSetup, answered?: SessionSetup): Promise<SessionSetup | null> {
		const response = await this.post("session-setups", { setup, answered });
		return ((await response.json()) as { proposed: SessionSetup | null }).proposed;
	}

	private async run(): Promise<SyncResult> {
		const release = await acquireLock(path.join(this.dataDir, "sync.lock"), this.options.holder, { now: this.now });
		if (!release) {
			this.logger.info("Another collector of this workstation is running a sync, skipped");
			return { outcome: "locked" };
		}

		const status = { ...emptyStatus(), ...(await readJson<PersistedStatus>(this.statusFile).catch(() => undefined)) };
		status.lastRunAt = new Date(this.now()).toISOString();
		status.lastRunBy = this.options.holder;
		void this.notify();

		let state: PersistedState | undefined;
		try {
			state = await this.loadState();
			await this.scan(state);
			await this.scanOllama(state);
			prune(state.usage, this.now(), RETENTION_DAYS);
			await this.saveState(state);
			await this.upload(state);
			await this.uploadSessions(state);
			await this.uploadLocalSessions(state);
			status.lastSuccessAt = new Date(this.now()).toISOString();
			status.lastError = null;
			return { outcome: "uploaded" };
		} catch (error) {
			status.lastError = (error as Error).message;
			this.logger.error("LLM usage sync failed", { error: status.lastError });
			return { outcome: "failed", error: status.lastError };
		} finally {
			if (state) {
				status.trackedFiles = Object.keys(state.files).length;
				status.pendingHours = Object.keys(state.usage.dirty).length;
			}
			await writeJsonAtomic(this.statusFile, status).catch((error: Error) => this.logger.warn("Cannot write the LLM usage status", { error: error.message }));
			await release();
		}
	}

	private async scan(state: PersistedState) {
		const seen = new Set<string>();
		const forgotten = state.usage.credits ? {} : takeForgottenCopilotHours(state.usage);
		state.usage.credits ??= {};
		for (const source of this.options.sources ?? defaultLogSources()) {
			for (const file of await this.listLogs(source.root)) {
				seen.add(file);
				const fileState = (state.files[file] ??= { offset: 0 });
				if (source.kind === "codex") fileState.codex ??= emptyCodexFileState();
				const read = (line: string) => {
					if (source.kind === "claude") readClaudeLine(state.usage, fileState.claude!, line);
					else if (source.kind === "codex") readCodexLine(state.usage, fileState.codex!, file, line);
					else readCopilotLine(state.usage, file, line);
				};
				try {
					if (source.kind === "claude" && (!fileState.claude || (await fs.promises.stat(file)).size < fileState.offset)) {
						fileState.claude = emptyClaudeFileState();
						fileState.offset = 0;
					}
					const start = fileState.offset;
					const billed = source.kind === "copilot";
					fileState.offset = await this.readFrom(file, billed ? (fileState.billedOffset ?? 0) : fileState.offset, read);
					if (billed) fileState.billedOffset = fileState.offset;
					if (source.kind === "claude" && fileState.offset !== start) (state.dirtySessions ??= {})[sessionId(source.root, file)] = true;
				} catch (error) {
					this.logger.warn("Cannot read session log", { file, error: (error as Error).message });
				}
			}
		}

		// The logs of these hours are gone: their counts are the only ones left.
		for (const [key, bucket] of Object.entries(forgotten)) state.usage.buckets[key] ??= bucket;

		// Files removed by the CLI cleanup are forgotten: their hours stay in the buckets until the retention.
		for (const file of Object.keys(state.files)) {
			if (!seen.has(file)) delete state.files[file];
		}
	}

	private async scanOllama(state: PersistedState) {
		const ollama = (this.options.findOllama ?? findOllama)();
		if (!ollama) {
			if (state.ollama) closeLocalSession(state.ollama);
			return;
		}
		state.ollama ??= emptyOllamaState();
		try {
			for await (const { cursor, time, message } of ollama.readJournal(state.ollama.cursor)) {
				readOllamaLine(state.usage, state.ollama, time, message);
				state.ollama.cursor = cursor;
			}
		} catch (error) {
			// The next run reads everything again: the ids of the requests and of the sessions keep the counts right.
			state.ollama = emptyOllamaState();
			this.logger.warn("Cannot read the Ollama journal", { error: (error as Error).message });
		}
		const { loaded } = state.ollama;
		if (loaded && (await ollama.listLoaded())?.includes(loaded.model) === false) closeLocalSession(state.ollama);
	}

	private async listLogs(root: string): Promise<string[]> {
		if (!fs.existsSync(root)) return [];
		const entries = await fs.promises.readdir(root, { recursive: true, withFileTypes: true });
		return entries.filter((entry) => entry.isFile() && entry.name.endsWith(".jsonl")).map((entry) => path.join(entry.parentPath, entry.name));
	}

	/** Reads the complete lines written after <offset> and returns the offset of the first unread byte. */
	private async readFrom(file: string, offset: number, onLine: (line: string) => void): Promise<number> {
		const handle = await fs.promises.open(file, "r");
		try {
			const { size } = await handle.stat();
			// A shorter file was rewritten: read it again, the response ids keep the counts right.
			let position = offset > size ? 0 : offset;
			let carry = Buffer.alloc(0);
			while (position + carry.length < size) {
				const buffer = Buffer.alloc(Math.min(CHUNK_SIZE, size - position - carry.length));
				const { bytesRead } = await handle.read(buffer, 0, buffer.length, position + carry.length);
				if (bytesRead === 0) break;
				const chunk = Buffer.concat([carry, buffer.subarray(0, bytesRead)]);
				const { lines, consumed } = splitLines(chunk);
				for (const line of lines) onLine(line);
				position += consumed;
				carry = chunk.subarray(consumed);
				// Large first imports: let the event loop breathe between chunks (the Elytools window, the IPC).
				await setImmediate();
			}
			return position;
		} finally {
			await handle.close();
		}
	}

	/** Sends the body with the identity of the workstation. */
	private async post(route: string, body: object): Promise<Response> {
		const { apiBaseUrl, machineName } = await this.options.getSettings();
		const baseUrl = apiBaseUrl.trim().replace(/\/$/, "");
		if (!baseUrl) throw new Error("LLM Usage Monitor URL is not configured");

		const response = await secureFetch(`${baseUrl}/api/${route}`, {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ machineId: await this.getMachineId(), machineName: machineName.trim() || os.hostname(), ...body }),
		});
		if (response.ok) return response;

		const text = await response.text();
		const hint = response.status === 401 || response.status === 403 ? " (this workstation must be signed in to Tailscale with the account of the monitor, without a tag)" : "";
		throw new Error(`Upload refused (${response.status})${hint}: ${text.slice(0, 250)}`);
	}

	/** Sends the sessions, and again when one changed meanwhile: systemd does not start the service for a change during its run. */
	private async uploadSessions(state: PersistedState) {
		const list = this.options.listSessions ?? listOpenClaudeSessions;
		let open = await list();
		for (let attempt = 0; open && attempt < MAX_SESSION_UPLOADS; attempt++) {
			await this.sendSessions(state, open);
			const current = await list();
			if (JSON.stringify(current) === JSON.stringify(open)) return;
			open = current;
		}
	}

	/** Sends the open sessions and the closed ones that changed: the monitor closes those it knew and that are missing. */
	private async sendSessions(state: PersistedState, open: OpenSession[]) {
		const logs = this.readSessions(state);
		const dirty = Object.keys(state.dirtySessions ?? {});
		const closed = dirty.filter((id) => logs.has(id) && !open.some((session) => session.id === id)).slice(0, MAX_SESSIONS - open.length);
		const describe = (id: string, session?: OpenSession) => {
			const log = logs.get(id);
			return {
				provider: "claude",
				id,
				name: (session?.name ?? log?.name)?.slice(0, MAX_SESSION_NAME),
				status: session?.status ?? "closed",
				waitingFor: session?.waitingFor,
				openedAt: session?.openedAt,
				lastActivityAt: log?.lastActivityAt,
				models: Object.entries(log?.models ?? {}).map(([model, tokens]) => ({ model, tokens })),
			};
		};
		const sent = [...open.map((session) => describe(session.id, session)), ...closed.map((id) => describe(id))];
		await this.post("sessions", { providers: ["claude"], sessions: sent });

		if (dirty.length === 0) return;
		const done = new Set(sent.map((session) => session.id));
		state.dirtySessions = Object.fromEntries(dirty.filter((id) => logs.has(id) && !done.has(id)).map((id) => [id, true as const]));
		await this.saveState(state);
	}

	/** Sends the local model in memory, and those that left it since the last upload. */
	private async uploadLocalSessions(state: PersistedState) {
		if (!state.ollama) return;
		const { loaded, requests, closed } = state.ollama;
		const describe = ({ model, tokens, ...session }: LocalSession, status: string) => ({ provider: "local", ...session, name: model, status, models: [{ model, tokens }] });
		const sessions = Object.values(closed)
			.slice(1 - MAX_SESSIONS)
			.map((session) => describe(session, "closed"));
		if (loaded) sessions.push(describe(loaded, Object.keys(requests).length > 0 ? "busy" : "idle"));
		if (sessions.length === 0) return;

		await this.post("sessions", { providers: ["local"], sessions });
		state.ollama.closed = {};
		await this.saveState(state);
	}

	/** What the followed files say of each Claude Code session, its sub-agents included. */
	private readSessions(state: PersistedState): Map<string, ClaudeFileState> {
		const sessions = new Map<string, ClaudeFileState>();
		const roots = (this.options.sources ?? defaultLogSources()).filter((source) => source.kind === "claude").map((source) => source.root + path.sep);
		for (const [file, { claude }] of Object.entries(state.files)) {
			const root = roots.find((candidate) => file.startsWith(candidate));
			const id = root && sessionId(root, file);
			if (!claude || !id) continue;
			const known = sessions.get(id) ?? emptyClaudeFileState();
			const models: Record<string, LlmTokenCounts> = { ...known.models };
			for (const [model, counts] of Object.entries(claude.models)) models[model] = addCounts(models[model], counts);
			const lastActivityAt = [known.lastActivityAt, claude.lastActivityAt]
				.filter((at) => at !== undefined)
				.sort()
				.at(-1);
			sessions.set(id, { name: known.name ?? claude.name, lastActivityAt, models });
		}
		return sessions;
	}

	private async upload(state: PersistedState) {
		const ready = this.now() - CLOCK_MARGIN_MS;
		const keys = Object.keys(state.usage.dirty).filter((key) => Date.parse(parseBucketKey(key).hour) <= ready);

		// An empty upload still records the workstation and its last contact.
		for (let index = 0; index === 0 || index < keys.length; index += MAX_BUCKETS) {
			const batch = keys.slice(index, index + MAX_BUCKETS);
			await this.post("token-usage", {
				buckets: batch.map((key) => ({
					...parseBucketKey(key),
					tokens: state.usage.buckets[key] ?? { input: 0, cacheRead: 0, cacheWrite: 0, output: 0 },
					cost: billedCost(state.usage, key),
				})),
			});

			for (const key of batch) delete state.usage.dirty[key];
			await this.saveState(state);
		}
	}

	private async loadState(): Promise<PersistedState> {
		try {
			const persisted = await readJson<PersistedState>(this.stateFile);
			if (persisted?.version === 1) return persisted;
		} catch (error) {
			this.logger.warn("Unreadable LLM usage state, starting over", { error: (error as Error).message });
		}
		return { version: 1, files: {}, usage: emptyState() };
	}

	private async saveState(state: PersistedState) {
		await writeJsonAtomic(this.stateFile, state);
	}

	private async notify() {
		if (this.listeners.size === 0) return;
		const status = await this.getStatus().catch(() => undefined);
		if (!status) return;
		for (const listener of this.listeners) listener(status);
	}
}
